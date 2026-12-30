import { NeoAuthSession } from "./auth";
import { type AssetKind, NeoEconomy } from "./economy";
import {
  ApiError,
  type ApiErrorDetails,
  ApiException,
  type ApiFailure,
  ApiResult,
  NeoETag,
  type ProblemDetails,
} from "./errors";
import { NeoPresence } from "./presence";
import {
  type DeviceCredentialStore,
  defaultRandomBytes,
  MemoryDeviceCredentialStore,
  MemoryTokenStore,
  type RandomBytes,
  type TokenStore,
} from "./stores";
import { clientText } from "./text";
import {
  abortError,
  defaultTransport,
  isAbortError,
  type NeoTransport,
  TransportTimeoutError,
} from "./transport";

export const ClientVersionHeader = "X-Neo-Client-Version";
export const IdempotencyKeyHeader = "Idempotency-Key";

export interface NeoClientOptions {
  /** 서버 주소 (예: "https://api.example.com"). 경로는 이 주소 기준 상대 경로("api/heroes")로 부른다. */
  baseUrl: string;
  /** 요청 언어 (Accept-Language — "ko", "en"). 서버 오류 문구가 이 언어로 온다. */
  language?: string;
  /** 요청 하나의 시간 제한 (기본 30000ms). 넘으면 ApiError "timeout". */
  timeoutMs?: number;
  /** 클라이언트 버전 (X-Neo-Client-Version — 서버가 오래된 클라이언트를 구분). 예: "1.4.2 (Cocos Android)". */
  clientVersion?: string;
  /** 로그인 때 리프레시 토큰에 기록할 기기 이름 (선택). */
  deviceName?: string;
  /** 토큰 저장소 (기본 메모리 — 앱을 끄면 로그아웃). 웹 · Cocos 는 StorageTokenStore. */
  tokenStore?: TokenStore;
  /** 게스트 로그인의 기기 자격 증명 저장소 (기본 메모리). 토큰 저장소와 따로 — 로그아웃해도 남아야 한다. */
  deviceCredentialStore?: DeviceCredentialStore;
  /** 액세스 토큰 만료가 이만큼 남으면 요청 전에 미리 갱신한다 (기본 60000ms). */
  refreshBeforeExpiryMs?: number;
  /** HTTP 전송 계층 (기본: fetch, 없으면 XMLHttpRequest). 테스트 · 엔진 고유 HTTP. */
  transport?: NeoTransport;
  /** 난수 (게스트 비밀값). 기본 crypto.getRandomValues. */
  randomBytes?: RandomBytes;
  /** 현재 시각 밀리초 (토큰 만료 판단 — 테스트에서 바꾼다). */
  now?: () => number;
  /**
   * 429(요청 과다)를 받으면 Retry-After 만큼 기다렸다 다시 보내는 횟수 (기본 0 — 다시 보내지 않고 error.isRateLimited 로 돌려준다).
   * 기다릴 시간이 maxRateLimitDelayMs 보다 길면 다시 보내지 않는다. 본문까지 같은 요청을 다시 보내므로 idempotencyKey 를 붙인 호출이 안전하다.
   */
  rateLimitRetries?: number;
  /** 429 재시도 때 기다릴 최대 시간 (기본 10000ms). */
  maxRateLimitDelayMs?: number;
  /** 기다리기 (테스트에서 바꾼다). 기본 setTimeout. */
  delay?: (ms: number) => Promise<void>;
}

/** 요청별 옵션. */
export interface RequestOptions {
  /** If-Match 헤더 — 행 버전 숫자를 주면 `"42"` 로 만든다. 다르면 412. */
  ifMatch?: number | string;
  /** Idempotency-Key — 같은 키로 다시 보내도 한 번만 처리하는 API (결제 · 구매). NeoClient.newIdempotencyKey(). */
  idempotencyKey?: string;
  /** 토큰을 붙이지 않는다 (로그인 · 가입 등). */
  anonymous?: boolean;
  headers?: Record<string, string>;
  /** 같은 출처면 쿠키를 주고받는다 (기본은 쓰지 않음). */
  cookies?: boolean;
  /** 취소 — 취소하면 AbortError 를 던진다 (결과가 아니라 예외). */
  signal?: AbortSignal;
}

type Method = "GET" | "POST" | "PUT" | "PATCH" | "DELETE";

/**
 * Neo.net 서버 클라이언트 (Cocos Creator · 웹 게임 · Node 봇). 한 서버에 하나를 만들어 앱 전체가 함께 쓴다.
 * - 결과는 예외 대신 ApiResult — 서버 ProblemDetails · 네트워크 오류 · 시간 초과가 모두 ApiError (취소만 예외)
 * - 로그인하면(auth) Bearer 토큰을 붙이고, 만료가 가까우면 미리, 401 이면 한 번 리프레시 후 다시 보낸다 (동시 요청도 갱신은 한 번)
 * - Accept-Language · X-Neo-Client-Version · If-Match · Idempotency-Key 헤더
 *
 * @example
 * const neo = new NeoClient({ baseUrl: "https://api.example.com", language: "ko", tokenStore: new StorageTokenStore() });
 * await neo.auth.login(email, password);
 * const heroes = await neo.get<HeroPage>("api/heroes?page=1");
 * if (heroes.isFailure) showError(heroes.error.message);
 */
export class NeoClient {
  readonly auth: NeoAuthSession;
  /** 재화 · 아이템 (서버 MapNeoEconomyEndpoints). */
  readonly economy: NeoEconomy;
  /** 접속자 목록 · 수 (서버 MapNeoPresenceEndpoints). */
  readonly presence: NeoPresence;
  readonly options: Readonly<
    Required<Pick<NeoClientOptions, "timeoutMs" | "refreshBeforeExpiryMs">>
  > &
    NeoClientOptions;
  private readonly transport: NeoTransport;
  readonly baseUrl: string;
  /** 요청 언어 (바꾸면 다음 요청부터). */
  language: string | undefined;
  readonly now: () => number;
  readonly randomBytes: RandomBytes;
  private readonly updateRequiredHandlers = new Set<(error: ApiError) => void>();
  private readonly sanctionedHandlers = new Set<(error: ApiError) => void>();

  constructor(options: NeoClientOptions) {
    if (!options?.baseUrl || !/^https?:\/\//i.test(options.baseUrl)) {
      throw new Error(
        'NeoClientOptions.baseUrl 에 서버의 절대 주소를 지정하세요 (예: "https://api.example.com").',
      );
    }
    this.options = { timeoutMs: 30_000, refreshBeforeExpiryMs: 60_000, ...options };
    this.baseUrl = options.baseUrl.replace(/\/+$/, "");
    this.language = options.language;
    this.transport = options.transport ?? defaultTransport();
    this.now = options.now ?? Date.now;
    this.randomBytes = options.randomBytes ?? defaultRandomBytes;
    this.auth = new NeoAuthSession(
      this,
      options.tokenStore ?? new MemoryTokenStore(),
      options.deviceCredentialStore ?? new MemoryDeviceCredentialStore(),
    );
    this.economy = new NeoEconomy(this);
    this.presence = new NeoPresence(this);
  }

  /** 서버가 이 클라이언트 버전을 더 받지 않는다 (426) — 업데이트 안내. 응답마다 불린다. 해제 함수를 돌려준다. */
  onUpdateRequired(handler: (error: ApiError) => void): () => void {
    this.updateRequiredHandlers.add(handler);
    return () => this.updateRequiredHandlers.delete(handler);
  }

  /** 계정이 제재 중이다 (403 account.sanctioned — 로그인 · 갱신 · API 어디서든). 해제 함수를 돌려준다. */
  onSanctioned(handler: (error: ApiError) => void): () => void {
    this.sanctionedHandlers.add(handler);
    return () => this.sanctionedHandlers.delete(handler);
  }

  /** 32자 hex 키 (Idempotency-Key). */
  static newIdempotencyKey(): string {
    return Array.from(defaultRandomBytes(16), (b) => b.toString(16).padStart(2, "0")).join("");
  }

  /** 경로 → 절대 주소 (실시간 허브 주소에도 쓴다). */
  url(path: string): string {
    return /^https?:\/\//i.test(path) ? path : `${this.baseUrl}/${path.replace(/^\/+/, "")}`;
  }

  get<T>(path: string, options?: RequestOptions): Promise<ApiResult<T>> {
    return this.send<T>("GET", path, undefined, options);
  }

  post<T = void>(path: string, body?: unknown, options?: RequestOptions): Promise<ApiResult<T>> {
    return this.send<T>("POST", path, body, options);
  }

  put<T = void>(path: string, body?: unknown, options?: RequestOptions): Promise<ApiResult<T>> {
    return this.send<T>("PUT", path, body, options);
  }

  patch<T = void>(path: string, body?: unknown, options?: RequestOptions): Promise<ApiResult<T>> {
    return this.send<T>("PATCH", path, body, options);
  }

  delete<T = void>(path: string, options?: RequestOptions): Promise<ApiResult<T>> {
    return this.send<T>("DELETE", path, undefined, options);
  }

  /** 요청을 보낸다. 본문은 JSON 으로, 응답 JSON 은 T 로 (검사하지 않는다 — 생성 형식과 서버가 같다고 본다). 본문 없는 성공은 value undefined. */
  async send<T>(
    method: Method | string,
    path: string,
    body?: unknown,
    options?: RequestOptions,
  ): Promise<ApiResult<T>> {
    const response = await this.exchange(
      method,
      path,
      body === undefined ? undefined : JSON.stringify(body),
      options,
    );
    if ("error" in response) return response.error;
    const { status, header, body: text } = response;
    if (status < 200 || status >= 300)
      return ApiResult.failure(this.readError(status, text, header("Retry-After")));

    const etag = header("ETag") ?? undefined;
    if (!text) return ApiResult.success(undefined as T, status, etag);
    try {
      return ApiResult.success(JSON.parse(text) as T, status, etag);
    } catch (error) {
      return ApiResult.failure(
        new ApiError(
          "invalid_response",
          `${clientText.invalidResponse(this.language)} ${String(error)}`,
          status,
        ),
      );
    }
  }

  /**
   * orval 등 "실패하면 던지는" 생성 코드용 — 성공하면 값, 실패하면 ApiException. 세션 · 갱신 · 오류 문구는 send 와 같다.
   * createNeoMutator(neo) 가 이것을 쓴다.
   */
  async fetchOrThrow<T>(
    method: Method | string,
    path: string,
    body?: unknown,
    options?: RequestOptions,
  ): Promise<T> {
    const result = await this.send<T>(method, path, body, options);
    if (result.isFailure) throw new ApiException(result.error);
    return result.value;
  }

  /**
   * fetch 와 같은 모양의 함수 — 이 클라이언트의 세션(토큰 · 갱신 · 401 재시도) · 언어 · 버전 헤더로 보낸다.
   * @neo/client 의 orval SDK(React 훅)를 같은 세션으로 부를 때: `configureNeoClient({ baseUrl: "", fetch: neo.fetch })`.
   * 응답이 없으면 fetch 처럼 TypeError 를 던진다. 경로는 baseUrl 기준 (절대 주소도 된다). 전역 Response 가 있는 런타임에서만 쓴다.
   */
  readonly fetch = async (
    input: string | URL | Request,
    init: RequestInit = {},
  ): Promise<Response> => {
    const request = typeof input === "string" || input instanceof URL ? undefined : input;
    const url = request ? request.url : String(input);
    const method = init.method ?? request?.method ?? "GET";
    const headers: Record<string, string> = {};
    new Headers(init.headers ?? request?.headers).forEach((value, name) => {
      if (name !== "content-type" && name !== "accept") headers[name] = value;
    });
    const body =
      init.body ??
      (request && method !== "GET" && method !== "HEAD" ? await request.text() : undefined);
    if (body !== undefined && body !== null && typeof body !== "string") {
      throw new TypeError("NeoClient.fetch 는 문자열(JSON) 본문만 보냅니다.");
    }
    const response = await this.exchange(method, url, body ?? undefined, {
      headers,
      signal: init.signal ?? request?.signal ?? undefined,
    });
    if ("error" in response) throw new TypeError(response.error.error.message);
    const responseHeaders = new Headers({
      "Content-Type": response.header("Content-Type") ?? "application/json",
    });
    const etag = response.header("ETag");
    if (etag) responseHeaders.set("ETag", etag);
    return new Response(response.status === 204 || response.status === 304 ? null : response.body, {
      status: response.status,
      headers: responseHeaders,
    });
  };

  /** 토큰을 붙여 보내고, 401 이면 한 번 갱신해 다시 보낸다. */
  private async exchange(
    method: string,
    path: string,
    body: string | undefined,
    options: RequestOptions | undefined,
  ) {
    let token = options?.anonymous ? null : await this.auth.getAccessToken();
    let response = await this.sendOnce(method, path, body, options, token);
    if (!("error" in response) && response.status === 401 && token) {
      const renewed = await this.auth.renewAfterUnauthorized(token);
      if (renewed) {
        token = renewed;
        response = await this.sendOnce(method, path, body, options, renewed);
      }
    }

    // 429: Retry-After 만큼 기다렸다 다시 (켰을 때만)
    const retries = this.options.rateLimitRetries ?? 0;
    for (let attempt = 0; attempt < retries; attempt++) {
      if ("error" in response || response.status !== 429) break;
      const wait = retryAfterMs(response.header("Retry-After"), this.now()) ?? 1000;
      if (wait > (this.options.maxRateLimitDelayMs ?? 10_000)) break;
      await (this.options.delay ?? sleep)(wait);
      if (options?.signal?.aborted) throw abortError();
      response = await this.sendOnce(method, path, body, options, token);
    }
    return response;
  }

  private async sendOnce(
    method: string,
    path: string,
    body: string | undefined,
    options: RequestOptions | undefined,
    token: string | null,
  ): Promise<
    | { status: number; header: (name: string) => string | null; body: string }
    | { error: ApiFailure }
  > {
    const headers: Record<string, string> = { Accept: "application/json" };
    if (body !== undefined) headers["Content-Type"] = "application/json; charset=utf-8";
    if (this.language) headers["Accept-Language"] = this.language;
    if (this.options.clientVersion) headers[ClientVersionHeader] = this.options.clientVersion;
    if (token) headers.Authorization = `Bearer ${token}`;
    if (options?.ifMatch !== undefined) {
      headers["If-Match"] =
        typeof options.ifMatch === "number" ? NeoETag.ifMatch(options.ifMatch) : options.ifMatch;
    }
    if (options?.idempotencyKey) headers[IdempotencyKeyHeader] = options.idempotencyKey;
    for (const [name, value] of Object.entries(options?.headers ?? {})) {
      // 같은 헤더를 대소문자만 다르게 두 번 보내지 않는다 (호출자 값이 이긴다)
      for (const key of Object.keys(headers))
        if (key.toLowerCase() === name.toLowerCase()) delete headers[key];
      headers[name] = value;
    }

    try {
      return await this.transport({
        method,
        url: this.url(path),
        headers,
        body,
        timeoutMs: this.options.timeoutMs,
        cookies: options?.cookies,
        signal: options?.signal,
      });
    } catch (error) {
      if (isAbortError(error) && options?.signal?.aborted) throw error;
      if (error instanceof TransportTimeoutError) {
        return {
          error: ApiResult.failure(new ApiError("timeout", clientText.timeout(this.language), 0)),
        };
      }
      return {
        error: ApiResult.failure(
          new ApiError(
            "network_error",
            clientText.networkError(this.language),
            0,
            {},
            error instanceof Error ? error.message : String(error),
          ),
        ),
      };
    }
  }

  private readError(status: number, text: string, retryAfter?: string | null): ApiError {
    let problem: ProblemDetails | undefined;
    if (text.trimStart().startsWith("{")) {
      try {
        problem = JSON.parse(text) as ProblemDetails;
      } catch {
        // ProblemDetails 가 아니다 (프록시 오류 페이지 등)
      }
    }
    const code =
      problem?.code ??
      (
        {
          401: "unauthorized",
          403: "forbidden",
          404: "not_found",
          409: "conflict",
          412: "version_mismatch",
        } as Record<number, string>
      )[status] ??
      `http_${status}`;
    const message = problem?.detail || problem?.title || clientText.failure(this.language, status);
    const wait =
      retryAfterMs(retryAfter ?? null, this.now()) ??
      (typeof problem?.retryAfterSeconds === "number"
        ? problem.retryAfterSeconds * 1000
        : undefined);
    const details: ApiErrorDetails = {
      ...(wait !== undefined && { retryAfterMs: wait }),
      ...(problem?.minimumVersion && { minimumVersion: problem.minimumVersion }),
      ...(problem?.updateUrl && { updateUrl: problem.updateUrl }),
      ...(problem?.sanctionReason && { sanctionReason: problem.sanctionReason }),
      ...(problem?.sanctionEndsAtUtc && { sanctionEndsAtUtc: problem.sanctionEndsAtUtc }),
      ...(problem?.assetKind &&
        problem.assetCode &&
        typeof problem.required === "number" &&
        typeof problem.available === "number" && {
          shortfall: {
            kind: problem.assetKind as AssetKind,
            code: problem.assetCode,
            required: problem.required,
            available: problem.available,
          },
        }),
      ...extensionsOf(problem),
    };
    const error = new ApiError(
      code,
      message,
      status,
      problem?.errors ?? {},
      problem?.traceId,
      details,
    );
    if (error.isUpdateRequired)
      for (const handler of [...this.updateRequiredHandlers]) handler(error);
    if (error.isSanctioned) for (const handler of [...this.sanctionedHandlers]) handler(error);
    return error;
  }
}

/** Retry-After (초 또는 HTTP 날짜) → ms. 없거나 읽지 못하면 undefined. */
export function retryAfterMs(value: string | null, nowMs: number): number | undefined {
  if (!value) return undefined;
  const trimmed = value.trim();
  if (/^\d+$/.test(trimmed)) return Number(trimmed) * 1000;
  const date = Date.parse(trimmed);
  return Number.isNaN(date) ? undefined : Math.max(0, date - nowMs);
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

/** ProblemDetails 의 표준 · SDK 가 따로 읽는 멤버를 뺀 나머지 (게임 API 의 확장 값). */
const knownProblemMembers = new Set([
  "type",
  "title",
  "status",
  "detail",
  "instance",
  "code",
  "traceId",
  "errors",
  "retryAfterSeconds",
  "minimumVersion",
  "updateUrl",
  "sanctionReason",
  "sanctionEndsAtUtc",
  "assetKind",
  "assetCode",
  "required",
  "available",
]);

function extensionsOf(problem: ProblemDetails | undefined): {
  extensions?: Record<string, unknown>;
} {
  if (!problem) return {};
  const extra = Object.entries(problem).filter(([key]) => !knownProblemMembers.has(key));
  return extra.length > 0 ? { extensions: Object.fromEntries(extra) } : {};
}
