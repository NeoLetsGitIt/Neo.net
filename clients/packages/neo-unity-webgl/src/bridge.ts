/**
 * Unity WebGL 실시간 브리지. WebGL 빌드에서는 C# SignalR 클라이언트가 동작하지 않으므로(스레드 · 소켓 없음)
 * 브라우저의 @microsoft/signalr 로 연결하고, 메시지 · 상태를 C#(NeoWebGLRealtimeConnection)에 넘긴다.
 *
 * 토큰은 C# 세션(NeoClient.Auth)이 갖는다 — 연결 · 재연결 때마다 onToken 으로 C# 에 묻고 provideToken 으로 받는다
 * (만료 전 갱신은 C# 쪽이 한다). 인자 · 반환값은 JSON 문자열로 주고받는다.
 *
 * NeoRealtime.jslib 가 globalThis.NeoRealtimeBridge 를 부른다. 번들: npm run build → dist/NeoRealtimeBridge.jspre
 */
import {
  HttpError,
  HttpTransportType,
  type HubConnection,
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
} from "@microsoft/signalr";

/** C# RealtimeState 와 같은 값. */
export const BridgeState = {
  disconnected: 0,
  connecting: 1,
  connected: 2,
  reconnecting: 3,
} as const;

export interface BridgeOptions {
  /** 재연결 대기(ms). 기본 0·2000·5000·10000·30000. */
  reconnectDelaysMs?: number[];
  /** 협상 없이 WebSocket 으로 바로. */
  skipNegotiation?: boolean;
  /** Accept-Language · X-Neo-Client-Version 등 (협상 요청에만 붙는다 — 브라우저 WebSocket 은 머리글을 못 단다). */
  headers?: Record<string, string>;
  logLevel?: LogLevel;
}

export interface BridgeCallbacks {
  /** 서버 메시지 — args 는 인자 배열의 JSON. */
  onMessage(handle: number, method: string, argsJson: string): void;
  onState(handle: number, state: number): void;
  /** 완전히 끊김 — error 는 원인 메시지 (정상 종료면 ""). */
  onClosed(handle: number, error: string): void;
  /** 토큰 요청 — C# 이 provideToken(requestId, token) 으로 답한다. */
  onToken(handle: number, requestId: number): void;
  /**
   * 비동기 작업 끝 (start · stop · invoke · send).
   * status: 0 성공, HTTP 상태(401 등), -1 그 밖의 실패. resultJson 은 invoke 결과 JSON (없으면 "").
   */
  onCompleted(requestId: number, status: number, resultJson: string, error: string): void;
}

interface Entry {
  connection: HubConnection;
  methods: Set<string>;
}

const DefaultDelays = [0, 2000, 5000, 10000, 30000];

export class NeoRealtimeBridge {
  private callbacks: BridgeCallbacks | null = null;
  private readonly connections = new Map<number, Entry>();
  private readonly tokenWaiters = new Map<number, (token: string | null) => void>();
  private nextHandle = 1;
  private nextTokenRequest = 1;

  setCallbacks(callbacks: BridgeCallbacks): void {
    this.callbacks = callbacks;
  }

  /** 연결을 만든다 (아직 붙지 않는다). 반환값이 이후 호출의 handle. */
  create(url: string, optionsJson: string): number {
    const options = (optionsJson ? JSON.parse(optionsJson) : {}) as BridgeOptions;
    const handle = this.nextHandle++;
    const connection = new HubConnectionBuilder()
      .withUrl(url, {
        accessTokenFactory: () => this.requestToken(handle),
        skipNegotiation: options.skipNegotiation ?? false,
        transport: options.skipNegotiation ? HttpTransportType.WebSockets : undefined,
        headers: options.headers,
        withCredentials: false,
      })
      .withAutomaticReconnect(options.reconnectDelaysMs ?? DefaultDelays)
      .configureLogging(options.logLevel ?? LogLevel.Warning)
      .build();
    connection.onreconnecting(() => this.cb().onState(handle, BridgeState.reconnecting));
    connection.onreconnected(() => this.cb().onState(handle, BridgeState.connected));
    connection.onclose((error) => {
      this.cb().onState(handle, BridgeState.disconnected);
      this.cb().onClosed(handle, error?.message ?? "");
    });
    this.connections.set(handle, { connection, methods: new Set() });
    return handle;
  }

  /** 메서드 구독 — 같은 메서드는 한 번만 (C# 쪽이 처리기 목록을 갖는다). */
  on(handle: number, method: string): void {
    const entry = this.connections.get(handle);
    if (!entry || entry.methods.has(method)) return;
    entry.methods.add(method);
    // 값을 돌려주지 않는다 — 돌려주면 SignalR 이 클라이언트 결과로 여겨 오류를 남긴다
    entry.connection.on(method, (...args: unknown[]) => {
      this.cb().onMessage(handle, method, JSON.stringify(args));
    });
  }

  off(handle: number, method: string): void {
    const entry = this.connections.get(handle);
    if (!entry?.methods.delete(method)) return;
    entry.connection.off(method);
  }

  start(handle: number, requestId: number): void {
    const entry = this.connections.get(handle);
    if (!entry) {
      this.complete(requestId, -1, "", "unknown connection");
      return;
    }
    this.cb().onState(handle, BridgeState.connecting);
    this.track(
      requestId,
      entry.connection.start().then(() => {
        this.cb().onState(handle, BridgeState.connected);
        return "";
      }),
      () => this.cb().onState(handle, BridgeState.disconnected),
    );
  }

  stop(handle: number, requestId: number): void {
    const entry = this.connections.get(handle);
    if (!entry) {
      this.complete(requestId, 0, "", "");
      return;
    }
    this.track(
      requestId,
      entry.connection.stop().then(() => ""),
    );
  }

  invoke(handle: number, requestId: number, method: string, argsJson: string): void {
    const entry = this.connections.get(handle);
    if (!entry) {
      this.complete(requestId, -1, "", "unknown connection");
      return;
    }
    const args = (argsJson ? JSON.parse(argsJson) : []) as unknown[];
    this.track(
      requestId,
      entry.connection
        .invoke(method, ...args)
        .then((result: unknown) => (result === undefined ? "" : JSON.stringify(result))),
    );
  }

  send(handle: number, requestId: number, method: string, argsJson: string): void {
    const entry = this.connections.get(handle);
    if (!entry) {
      this.complete(requestId, -1, "", "unknown connection");
      return;
    }
    const args = (argsJson ? JSON.parse(argsJson) : []) as unknown[];
    this.track(
      requestId,
      entry.connection.send(method, ...args).then(() => ""),
    );
  }

  /** onToken 에 대한 C# 의 답. 토큰이 없으면 null/"" — 연결이 401 로 실패한다. */
  provideToken(requestId: number, token: string | null): void {
    const resolve = this.tokenWaiters.get(requestId);
    if (!resolve) return;
    this.tokenWaiters.delete(requestId);
    resolve(token || null);
  }

  connectionId(handle: number): string {
    return this.connections.get(handle)?.connection.connectionId ?? "";
  }

  state(handle: number): number {
    switch (this.connections.get(handle)?.connection.state) {
      case HubConnectionState.Connected:
        return BridgeState.connected;
      case HubConnectionState.Connecting:
        return BridgeState.connecting;
      case HubConnectionState.Reconnecting:
        return BridgeState.reconnecting;
      default:
        return BridgeState.disconnected;
    }
  }

  dispose(handle: number): void {
    const entry = this.connections.get(handle);
    if (!entry) return;
    this.connections.delete(handle);
    void entry.connection.stop().catch(() => undefined);
  }

  private requestToken(handle: number): Promise<string> {
    const requestId = this.nextTokenRequest++;
    return new Promise<string>((resolve) => {
      // signalr 형식은 string 이지만 빈 값이면 Authorization 을 붙이지 않는다
      this.tokenWaiters.set(requestId, (token) => resolve(token ?? ""));
      this.cb().onToken(handle, requestId);
    });
  }

  private track(requestId: number, work: Promise<string>, onError?: () => void): void {
    work.then(
      (result) => this.complete(requestId, 0, result, ""),
      (error: unknown) => {
        onError?.();
        // 협상 실패는 HttpError 가 아니라 메시지("... Status code '401'")로만 상태를 알려 준다
        const message = error instanceof Error ? error.message : String(error);
        const status =
          error instanceof HttpError
            ? error.statusCode
            : Number(/Status code '(\d{3})'/.exec(message)?.[1] ?? -1);
        this.complete(
          requestId,
          status,
          "",
          error instanceof Error ? error.message : String(error),
        );
      },
    );
  }

  private complete(requestId: number, status: number, resultJson: string, error: string): void {
    this.cb().onCompleted(requestId, status, resultJson, error);
  }

  private cb(): BridgeCallbacks {
    if (!this.callbacks) throw new Error("NeoRealtimeBridge.setCallbacks 를 먼저 부르세요.");
    return this.callbacks;
  }
}
