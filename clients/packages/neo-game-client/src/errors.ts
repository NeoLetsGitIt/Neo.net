/**
 * 호출 결과 — 예외 대신 성공/실패를 돌려준다 (C# Neo.Client 의 ApiResult · ApiError 와 같은 개념).
 * 서버 ProblemDetails(code · detail · errors · traceId)는 ApiError 로, 응답이 없으면(네트워크 오류 · 시간 초과) status 0 으로 온다.
 * 호출자가 AbortSignal 로 취소한 경우만 예외(AbortError)를 던진다.
 */

/** 클라이언트가 만드는 오류 코드 (응답이 없을 때) 와 자주 분기하는 서버 코드. */
export const ApiErrorCodes = {
  networkError: "network_error",
  timeout: "timeout",
  /** 응답 본문을 해석하지 못했다 (서버 버전 불일치 등). */
  invalidResponse: "invalid_response",
  /** 로그인이 필요한 호출인데 세션이 없다 (요청을 보내지 않음). */
  notSignedIn: "not_signed_in",
  /** 리프레시 토큰이 거부됐다. */
  refreshInvalid: "account.refresh_invalid",
  twoFactorRequired: "account.two_factor_required",
  emailNotConfirmed: "account.email_not_confirmed",
  /** 이 기기의 게스트 계정은 이미 승격됐다 — 이메일 또는 연결한 계정으로 로그인한다. */
  guestUpgraded: "account.guest_upgraded",
  /** 서버가 게스트 로그인을 끈 상태. */
  guestDisabled: "account.guest_disabled",
  /** ID 토큰 검증 실패 (서명 · aud · 만료 · nonce). */
  externalTokenInvalid: "account.external_token_invalid",
} as const;

/** 서버 ProblemDetails (Neo.Web.Errors.ProblemDetailsMapper). */
export interface ProblemDetails {
  type?: string | null;
  title?: string | null;
  status?: number | null;
  detail?: string | null;
  code?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
}

/** 실패한 호출. message 는 서버가 요청 언어(Accept-Language)로 만든 문구. */
export class ApiError {
  constructor(
    /** 오류 코드 (예: "validation", "account.invalid_credentials", "version_mismatch", "network_error"). */
    readonly code: string,
    /** 사용자에게 보여 줄 문구. */
    readonly message: string,
    /** HTTP 상태 코드. 응답을 받지 못했으면 0. */
    readonly status: number,
    /** 필드별 검증 오류. 키는 서버 DTO 속성 이름 (예: "Email"). */
    readonly fieldErrors: Readonly<Record<string, readonly string[]>> = {},
    readonly traceId?: string,
  ) {}

  /** 응답을 받지 못했다 (네트워크 오류 · 시간 초과). */
  get isNetworkError(): boolean {
    return this.status === 0;
  }

  get isUnauthorized(): boolean {
    return this.status === 401;
  }

  /** 다른 곳에서 먼저 바꿨다 (412 — If-Match 행 버전 불일치). 다시 읽고 시도한다. */
  get isVersionMismatch(): boolean {
    return this.status === 412;
  }

  /** 필드의 첫 오류 문구 (대소문자 무시 — "title" 도 "Title" 도 찾는다). 없으면 undefined. */
  field(name: string): string | undefined {
    const lower = name.toLowerCase();
    for (const [key, messages] of Object.entries(this.fieldErrors)) {
      if (key.toLowerCase() === lower && messages.length > 0) return messages[0];
    }
    return undefined;
  }

  toString(): string {
    return this.status === 0
      ? `${this.code}: ${this.message}`
      : `${this.status} ${this.code}: ${this.message}`;
  }
}

/** 성공한 호출. */
export interface ApiSuccess<T> {
  readonly isSuccess: true;
  readonly isFailure: false;
  readonly value: T;
  readonly error: undefined;
  /** HTTP 상태 코드. */
  readonly status: number;
  /** 응답의 ETag (행 버전 — 다음 PUT · DELETE 의 If-Match 로 돌려준다). */
  readonly etag: string | undefined;
  /** ETag 를 행 버전 숫자로 ("42" → 42). */
  readonly version: number | undefined;
}

/** 실패한 호출. */
export interface ApiFailure {
  readonly isSuccess: false;
  readonly isFailure: true;
  readonly value: undefined;
  readonly error: ApiError;
  readonly status: number;
  readonly etag: undefined;
  readonly version: undefined;
}

/** `if (r.isSuccess) r.value …  else r.error.message` 로 좁힌다. */
export type ApiResult<T = void> = ApiSuccess<T> | ApiFailure;

export const ApiResult = {
  success<T>(value: T, status = 200, etag?: string): ApiSuccess<T> {
    return {
      isSuccess: true,
      isFailure: false,
      value,
      error: undefined,
      status,
      etag,
      version: NeoETag.parse(etag),
    };
  },
  failure(error: ApiError): ApiFailure {
    return {
      isSuccess: false,
      isFailure: true,
      value: undefined,
      error,
      status: error.status,
      etag: undefined,
      version: undefined,
    };
  },
};

/** ETag · If-Match 값 (서버 NeoResults.ETag 와 같은 형식: `"42"`). */
export const NeoETag = {
  /** 행 버전 → If-Match 헤더 값. */
  ifMatch(version: number | string): string {
    return `"${version}"`;
  },
  /** `"42"` · `W/"42"` → 42. 숫자가 아니면 undefined. */
  parse(etag: string | null | undefined): number | undefined {
    let value = etag?.trim();
    if (!value) return undefined;
    if (value.startsWith("W/")) value = value.slice(2);
    const match = /^"(\d+)"$/.exec(value);
    return match ? Number(match[1]) : undefined;
  },
};

/** 결과를 예외로 바꾼다 — orval 같은 "실패하면 던지는" 코드와 잇는다 (createNeoMutator). */
export class ApiException extends Error {
  constructor(readonly error: ApiError) {
    super(error.message);
    this.name = "ApiException";
  }

  get status(): number {
    return this.error.status;
  }

  get code(): string {
    return this.error.code;
  }
}

export function isApiException(error: unknown): error is ApiException {
  return error instanceof ApiException;
}
