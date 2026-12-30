/**
 * 실시간 (SignalR) — "@neo/game-client/realtime". C# Neo.Client.Realtime 의 NeoRealtimeConnection 과 같은 규칙:
 * - 세션 토큰을 자동으로 쓴다 (연결 · 재연결 때마다 neo.auth.getAccessToken() — 만료가 가까우면 갱신된 토큰)
 * - 자동 재연결 (reconnectDelaysMs), 연결 상태 이벤트
 * - 서버가 "neo.kicked" 를 보내면 (다른 기기에서 로그인 — Neo:Realtime:DuplicateConnections=KickPrevious) 연결을 끊고 다시 잇지 않는다
 * - MessagePack: protocol 에 `new MessagePackHubProtocol()` (@microsoft/signalr-protocol-msgpack) 을 넣는다 (기본 JSON)
 * - Cocos 네이티브 등 협상(HTTP)을 쓰기 어려운 곳: { webSocketsOnly: true } — 협상 없이 WebSocket 만 (토큰은 ?access_token=)
 */

import type {
  HubConnection,
  HubConnectionBuilder,
  IHttpConnectionOptions,
  IHubProtocol,
  LogLevel,
} from "@microsoft/signalr";
import * as signalRModule from "@microsoft/signalr";
import type { NeoClient } from "./client";
import { ApiError, ApiErrorCodes, ApiResult } from "./errors";
import { clientText } from "./text";

/**
 * @microsoft/signalr 은 "main"(CJS) 과 "module"(ESM) 을 함께 낸다. 일부 도구(Cocos Creator 3.8 의 스크립트 빌드)는 CJS 판을 받고
 * 이름 있는 export(HubConnectionBuilder …)를 찾지 못해 빌드가 실패한다 → 이름 있는 import 대신 네임스페이스에서 꺼내고,
 * 그쪽에 없으면 default(= module.exports) 에서 꺼낸다. 키를 변수로 둬 번들러가 "default 없음" 경고를 내지 않게 한다.
 */
const signalR: typeof signalRModule = (() => {
  const ns = signalRModule as unknown as Record<string, unknown>;
  if (typeof ns.HubConnectionBuilder === "function") return signalRModule;
  const key = "default";
  return (ns[key] as typeof signalRModule | undefined) ?? signalRModule;
})();

export type RealtimeState = "disconnected" | "connecting" | "connected" | "reconnecting";

export const NeoRealtimeMethods = {
  /** 서버가 이전 연결에 보내는 "다른 기기에서 로그인" 알림. */
  kicked: "neo.kicked",
  /** 사용자가 접속했거나 나갔다 (서버 Neo:Realtime:PresenceEvents 를 켰을 때). */
  presenceChanged: "neo.presence",
} as const;

export interface KickedMessage {
  reason: string;
}

/** "neo.presence": online 이 true 면 처음 접속, false 면 마지막 연결이 끊겼다 (사람 단위). */
export interface PresenceChangedMessage {
  userId: string;
  online: boolean;
}

export interface NeoRealtimeOptions {
  /** 재연결 간격 (기본 0, 2, 5, 10, 30초 — 다 쓰면 멈추고 closed). */
  reconnectDelaysMs?: number[];
  /** 협상 없이 WebSocket 만 쓴다 (skipNegotiation + WebSockets). 서버가 WebSocket 을 받아야 한다. */
  webSocketsOnly?: boolean;
  /** 허브 프로토콜 (기본 JSON). MessagePack: new MessagePackHubProtocol(). */
  protocol?: IHubProtocol;
  /** 로그 수준 (기본 Warning). */
  logLevel?: LogLevel;
  /** HTTP 연결 옵션을 더 바꾼다 (WebSocket 생성자 · 헤더 등). */
  configureHttpConnection?: (options: IHttpConnectionOptions) => void;
  /** 빌더를 더 바꾼다. */
  configureBuilder?: (builder: HubConnectionBuilder) => void;
}

const defaultDelays = [0, 2_000, 5_000, 10_000, 30_000];

/**
 * @example
 * const hub = new NeoRealtimeConnection(neo, "/hubs/heroes");
 * hub.on<HeroRegisteredMessage>("heroes.registered", (m) => show(m));
 * hub.onKicked(() => showMessage("다른 기기에서 로그인했습니다."));
 * const started = await hub.start();   // ApiResult (401 · network_error)
 */
export class NeoRealtimeConnection {
  private readonly connection: HubConnection;
  private currentState: RealtimeState = "disconnected";
  private kicked = false;
  private readonly stateHandlers = new Set<(state: RealtimeState) => void>();
  private readonly closedHandlers = new Set<(error?: Error) => void>();
  private readonly kickedHandlers = new Set<(reason: string) => void>();

  constructor(
    private readonly client: NeoClient,
    hubPath: string,
    options: NeoRealtimeOptions = {},
  ) {
    const headers: Record<string, string> = {};
    if (client.language) headers["Accept-Language"] = client.language;
    if (client.options.clientVersion)
      headers["X-Neo-Client-Version"] = client.options.clientVersion;

    const http: IHttpConnectionOptions = {
      // 연결 · 재연결마다 부른다 — 갱신된 토큰이 들어간다. 세션이 없으면 빈 값(서버 401)
      accessTokenFactory: async () => (await client.auth.getAccessToken()) ?? "",
      headers,
      ...(options.webSocketsOnly && {
        skipNegotiation: true,
        transport: signalR.HttpTransportType.WebSockets,
      }),
    };
    options.configureHttpConnection?.(http);

    const builder = new signalR.HubConnectionBuilder()
      .withUrl(withClientVersion(client.url(hubPath), client.options.clientVersion), http)
      .withAutomaticReconnect(options.reconnectDelaysMs ?? defaultDelays)
      .configureLogging(options.logLevel ?? signalR.LogLevel.Warning);
    if (options.protocol) builder.withHubProtocol(options.protocol);
    options.configureBuilder?.(builder);
    this.connection = builder.build();

    this.connection.onreconnecting(() => this.setState("reconnecting"));
    this.connection.onreconnected(() => this.setState("connected"));
    this.connection.onclose((error) => {
      this.setState("disconnected");
      for (const handler of Array.from(this.closedHandlers)) handler(error);
    });
    this.connection.on(NeoRealtimeMethods.kicked, (message?: KickedMessage) =>
      this.onKickedMessage(message),
    );
  }

  get state(): RealtimeState {
    return this.currentState;
  }

  get connectionId(): string | null {
    return this.connection.connectionId;
  }

  /** "neo.kicked" 로 끊겼는가 (다시 start 하면 false). */
  get wasKicked(): boolean {
    return this.kicked;
  }

  /** 안쪽 SignalR 연결 (스트리밍 등 여기서 감싸지 않은 기능). */
  get hubConnection(): HubConnection {
    return this.connection;
  }

  onStateChanged(handler: (state: RealtimeState) => void): () => void {
    this.stateHandlers.add(handler);
    return () => this.stateHandlers.delete(handler);
  }

  /** 연결이 끝났다 (재연결을 다 실패했거나 stop). */
  onClosed(handler: (error?: Error) => void): () => void {
    this.closedHandlers.add(handler);
    return () => this.closedHandlers.delete(handler);
  }

  /** 다른 기기에서 로그인해 서버가 이 연결을 끊었다 (reason 예: "duplicate"). 자동 재연결하지 않는다. */
  onKicked(handler: (reason: string) => void): () => void {
    this.kickedHandlers.add(handler);
    return () => this.kickedHandlers.delete(handler);
  }

  /** 다른 사용자가 접속했거나 나갔다 (서버 Neo:Realtime:PresenceEvents). 해제 함수를 돌려준다. */
  onPresenceChanged(handler: (message: PresenceChangedMessage) => void): () => void {
    return this.on<PresenceChangedMessage>(NeoRealtimeMethods.presenceChanged, handler);
  }

  /** 서버 → 클라이언트 메시지. 해제 함수를 돌려준다. */
  on<T>(method: string, handler: (message: T) => void): () => void {
    // 값을 돌려주면 SignalR 이 "서버가 결과를 기다리지 않는다" 오류를 남기므로 버린다
    const callback = (message: T) => {
      handler(message);
    };
    this.connection.on(method, callback);
    return () => this.connection.off(method, callback);
  }

  /** 연결한다. 로그인하지 않았으면 보내지 않고 not_signed_in, 거부 401 · 403 · 404, 그 밖은 network_error. */
  async start(): Promise<ApiResult> {
    if (!(await this.client.auth.getAccessToken())) {
      return ApiResult.failure(
        new ApiError(ApiErrorCodes.notSignedIn, clientText.notSignedIn(this.client.language), 401),
      );
    }
    if (this.connection.state !== signalR.HubConnectionState.Disconnected)
      return ApiResult.success(undefined, 200);
    this.kicked = false;
    this.setState("connecting");
    try {
      await this.connection.start();
      this.setState("connected");
      return ApiResult.success(undefined, 200);
    } catch (error) {
      this.setState("disconnected");
      return ApiResult.failure(this.toError(error));
    }
  }

  async stop(): Promise<void> {
    await this.connection.stop();
    this.setState("disconnected");
  }

  /** 서버 메서드를 부르고 결과를 기다린다 (실패하면 던진다 — HubException). */
  invoke<T>(method: string, ...args: unknown[]): Promise<T> {
    return this.connection.invoke<T>(method, ...args);
  }

  /**
   * 서버 시계와 이 기기 시계의 차이 (밀리초) — `Date.now() + 차이` 가 서버 시각이다.
   * `method` 는 서버 시각(유닉스 밀리초)을 돌려주는 허브 메서드. 몇 번 물어 가장 빨리 온 답을 쓴다.
   */
  async measureClock(method: string, tries = 4): Promise<number> {
    let best = Number.POSITIVE_INFINITY;
    let offset = 0;
    for (let i = 0; i < tries; i++) {
      const sent = Date.now();
      const now = await this.invoke<number>(method);
      const round = Date.now() - sent;
      if (round >= best) continue;
      best = round;
      offset = now + round / 2 - Date.now();
    }
    return offset;
  }

  /** 결과를 기다리지 않고 보낸다. */
  send(method: string, ...args: unknown[]): Promise<void> {
    return this.connection.send(method, ...args);
  }

  private onKickedMessage(message?: KickedMessage) {
    this.kicked = true;
    const reason = message?.reason || "duplicate";
    // 수신 콜백 안에서 stop 을 기다리지 않는다. 멈추면 자동 재연결도 하지 않는다
    void this.connection
      .stop()
      .catch(() => undefined)
      .then(() => {
        for (const handler of Array.from(this.kickedHandlers)) handler(reason);
      });
  }

  private setState(state: RealtimeState) {
    if (this.currentState === state) return;
    this.currentState = state;
    for (const handler of Array.from(this.stateHandlers)) handler(state);
  }

  private toError(error: unknown): ApiError {
    const message = error instanceof Error ? error.message : String(error);
    const status =
      error instanceof signalR.HttpError
        ? error.statusCode
        : /\b(401|403|404)\b/.exec(message)?.[1];
    switch (Number(status)) {
      case 401:
        return new ApiError("unauthorized", clientText.notSignedIn(this.client.language), 401);
      case 403:
        return new ApiError("forbidden", message, 403);
      case 404:
        return new ApiError("not_found", message, 404);
      default:
        return new ApiError(ApiErrorCodes.networkError, message, 0);
    }
  }
}

/** 버전을 쿼리로도 붙인다 — 브라우저 WebSocket 은 헤더를 못 단다 (서버 Neo:Web:ClientVersion:QueryParameter). */
function withClientVersion(url: string, version: string | undefined): string {
  if (!version) return url;
  return `${url}${url.includes("?") ? "&" : "?"}neo_client_version=${encodeURIComponent(version)}`;
}
