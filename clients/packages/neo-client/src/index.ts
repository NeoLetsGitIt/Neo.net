/**
 * Neo.net 서버와 통신하는 공통 fetch 계층 (웹·모바일 공용).
 *
 * - 오류 응답은 서버가 항상 RFC 7807 ProblemDetails 로 보낸다 → ApiError 로 던진다.
 * - 웹(같은 출처): 쿠키 로그인. credentials: "include" 로 쿠키를 함께 보낸다.
 * - 모바일: JWT. getToken 이 돌려준 토큰을 Authorization: Bearer 로 보낸다.
 *   서버의 Neo.Smart 스킴이 헤더를 보고 쿠키/JWT 중 하나를 고른다.
 * - Accept-Language 로 서버 메시지(검증 오류 등)를 원하는 언어로 받는다.
 */

/** 서버 ProblemDetails (Neo.Web.Errors.ProblemDetailsMapper). code 는 Error.Code (예: "hero.duplicate_name"). */
export interface ProblemDetails {
  type?: string | null;
  title?: string | null;
  status?: number | null;
  detail?: string | null;
  instance?: string | null;
  code?: string;
  traceId?: string;
  /** 필드별 검증 오류. 키는 C# 속성 이름 (예: "HeroName"). */
  errors?: Record<string, string[]>;
}

export class ApiError extends Error {
  readonly status: number;
  readonly problem: ProblemDetails;

  constructor(status: number, problem: ProblemDetails) {
    super(problem.detail || problem.title || `HTTP ${status}`);
    this.name = "ApiError";
    this.status = status;
    this.problem = problem;
  }

  /** 서버 오류 코드 (예: "account.two_factor_required"). 화면 분기에 쓴다. */
  get code(): string | undefined {
    return this.problem.code;
  }

  /**
   * 필드 이름 → 첫 번째 오류 문구. 키를 camelCase 로 맞춰 TS 모델(heroName)과 바로 비교할 수 있게 한다.
   * 서버 메시지는 이미 Accept-Language 에 맞게 번역되어 있다.
   */
  fieldErrors(): Record<string, string> {
    const result: Record<string, string> = {};
    for (const [key, messages] of Object.entries(this.problem.errors ?? {})) {
      const first = messages[0];
      if (first) result[camelCase(key)] = first;
    }
    return result;
  }
}

export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError;
}

/**
 * If-Match 헤더 값 — 조회한 행 버전(rowVersion, 응답의 ETag 와 같은 값)을 넘긴다. 그 사이 다른 곳에서 바뀌었으면 서버가 412 를 돌려준다.
 * 생성 함수 · 훅의 headers 인자로: `updateNote(id, data, { "If-Match": ifMatch(note.rowVersion) })`.
 */
export function ifMatch(rowVersion: number | string): string {
  return `"${rowVersion}"`;
}

/** 412: 수정 · 삭제하려는 행을 그 사이 다른 곳에서 바꿨다 (If-Match 불일치). */
export function isVersionMismatch(error: unknown): boolean {
  return isApiError(error) && error.status === 412;
}

/** 오류를 화면에 보여 줄 한 줄 문구로 바꾼다. */
export function errorMessage(error: unknown, fallback = "Request failed"): string {
  if (isApiError(error)) return error.message;
  if (error instanceof Error && error.message) return error.message;
  return fallback;
}

export interface NeoClientConfig {
  /** API 기준 주소. 웹(같은 출처)은 "" , 모바일은 "http://192.168.0.10:5190" 처럼 서버 주소. */
  baseUrl: string;
  /** 웹은 "include"(쿠키), 모바일은 "omit"(JWT 만). */
  credentials: RequestCredentials;
  /** JWT 를 돌려준다 (모바일). 없으면 Authorization 헤더를 붙이지 않는다. */
  getToken?: () => string | null | undefined | Promise<string | null | undefined>;
  /** 서버가 401 로 거부한 토큰을 대신할 새 토큰 (모바일). 돌려주면 요청을 한 번 다시 보낸다. 갱신할 수 없으면 null. */
  renewToken?: (rejectedToken: string) => Promise<string | null | undefined>;
  /** 서버 메시지 언어 (예: "ko", "en"). */
  getLanguage?: () => string | undefined;
  /** 401 을 받으면 호출된다 (로그인 화면으로 보내기 등). */
  onUnauthorized?: (error: ApiError) => void;
  /**
   * 요청을 보낼 fetch (기본 전역 fetch). @neo/game-client 의 세션(리프레시 토큰 · 자동 갱신 · 401 재시도)으로 보내려면
   * `configureNeoClient({ baseUrl: "", credentials: "omit", fetch: neo.fetch })` — 생성 훅(orval)도 그 세션을 쓴다.
   */
  fetch?: typeof fetch;
}

const config: NeoClientConfig = { baseUrl: "", credentials: "include" };

export function configureNeoClient(options: Partial<NeoClientConfig>): void {
  Object.assign(config, options);
}

export function getNeoClientConfig(): Readonly<NeoClientConfig> {
  return config;
}

/**
 * 공통 요청 함수. 생성된 API 함수(orval)의 mutator 로도 쓰인다.
 * 성공하면 본문(JSON)을, 본문이 없으면(204) undefined 를 돌려준다. 실패하면 ApiError 를 던진다.
 */
export function neoFetch<T>(url: string, init: RequestInit = {}): Promise<T> {
  return request<T>(url, init, false);
}

/** 토큰을 붙이지 않고 보낸다 — 토큰 갱신 · 폐기처럼 세션 자체를 다루는 요청용. 401 이어도 onUnauthorized 를 부르지 않는다. */
export function neoFetchAnonymous<T>(url: string, init: RequestInit = {}): Promise<T> {
  return request<T>(url, init, true);
}

async function request<T>(url: string, init: RequestInit, anonymous: boolean): Promise<T> {
  const headers = new Headers(init.headers);
  headers.set("Accept", "application/json");
  if (init.body !== undefined && init.body !== null && !headers.has("Content-Type")) {
    headers.set("Content-Type", "application/json");
  }
  const language = config.getLanguage?.();
  if (language) headers.set("Accept-Language", language);
  const token = anonymous ? null : await config.getToken?.();
  if (token) headers.set("Authorization", `Bearer ${token}`);

  const send = () =>
    (config.fetch ?? fetch)(joinUrl(config.baseUrl, url), {
      ...init,
      headers,
      credentials: config.credentials,
    });
  let response = await send();
  // 스트림 본문은 다시 읽을 수 없어 재전송하지 않는다
  const canResend = typeof ReadableStream === "undefined" || !(init.body instanceof ReadableStream);
  if (response.status === 401 && token && canResend) {
    const renewed = await config.renewToken?.(token);
    if (renewed) {
      headers.set("Authorization", `Bearer ${renewed}`);
      response = await send();
    }
  }

  if (!response.ok) {
    const error = new ApiError(response.status, await readProblem(response));
    if (response.status === 401 && !anonymous) config.onUnauthorized?.(error);
    throw error;
  }

  if (response.status === 204) return undefined as T;
  const text = await response.text();
  return (text ? JSON.parse(text) : undefined) as T;
}

async function readProblem(response: Response): Promise<ProblemDetails> {
  const text = await response.text().catch(() => "");
  if (text) {
    try {
      return JSON.parse(text) as ProblemDetails;
    } catch {
      return { status: response.status, title: response.statusText, detail: text };
    }
  }
  return { status: response.status, title: response.statusText || `HTTP ${response.status}` };
}

function joinUrl(baseUrl: string, url: string): string {
  if (/^https?:\/\//i.test(url) || !baseUrl) return url;
  return `${baseUrl.replace(/\/+$/, "")}/${url.replace(/^\/+/, "")}`;
}

function camelCase(key: string): string {
  // "HeroName" → "heroName", "Input.Email" → "input.email"
  return key
    .split(".")
    .map((part) => part.charAt(0).toLowerCase() + part.slice(1))
    .join(".");
}

export {
  type AccountLogins,
  type AccountUser,
  accountRoutes,
  type ExternalProvider,
  externalLoginError,
  externalLoginUrl,
  type LoginRequest,
  neoAccount,
  type RegisterRequest,
  type TokenResponse,
  TWO_FACTOR_REQUIRED,
  type TwoFactorCodeRequest,
} from "./account";
// 회원 API (로그인 화면 등 프레임워크 화면이 쓴다)
export {
  type AiModel,
  type AiSettings,
  aiRoutes,
  browserOnDeviceAi,
  type ExpoAiKitLike,
  expoOnDeviceAi,
  fitAiImage,
  getAiSettings,
  type OnDeviceAi,
  type OnDeviceRequest,
  parseAiJson,
} from "./ai";
