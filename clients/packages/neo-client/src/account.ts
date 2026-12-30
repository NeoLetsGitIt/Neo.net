import { ApiError, neoFetch, neoFetchAnonymous } from "./index";

/**
 * Neo.Identity 회원 API (서버 MapNeoAccountEndpoints — 주소는 C# Neo.Identity.Contracts.AccountRoutes 와 같다).
 * 서비스마다 orval 로 만든 SDK 에도 같은 함수가 있지만, 로그인 화면 같은 프레임워크 화면(@neo/react, @neo/react-native)은
 * 특정 서비스 SDK 에 묶이지 않도록 이것을 쓴다.
 */
export const accountRoutes = {
  register: "/api/account/register",
  token: "/api/account/token",
  tokenRefresh: "/api/account/token/refresh",
  tokenRevoke: "/api/account/token/revoke",
  login: "/api/account/login",
  loginTwoFactor: "/api/account/login/2fa",
  loginRecovery: "/api/account/login/recovery",
  logout: "/api/account/logout",
  me: "/api/account/me",
  externalProviders: "/api/account/external-providers",
  logins: "/api/account/logins",
  externalLoginLink: (provider: string) =>
    `/api/account/external-login/${encodeURIComponent(provider)}/link`,
  externalLogin: (provider: string) => `/account/external-login/${encodeURIComponent(provider)}`,
} as const;

/** 서버 AccountErrors.TwoFactorRequiredCode — 비밀번호는 맞고 2단계 코드가 필요하다 (오류가 아니라 다음 단계). */
export const TWO_FACTOR_REQUIRED = "account.two_factor_required";

export interface LoginRequest {
  email: string;
  password: string;
  rememberMe?: boolean;
  twoFactorCode?: string | null;
  recoveryCode?: string | null;
}

export interface RegisterRequest {
  email: string;
  password: string;
  displayName?: string | null;
}

export interface TwoFactorCodeRequest {
  code: string;
  rememberMe?: boolean;
  rememberMachine?: boolean;
}

export interface AccountUser {
  id: string;
  email: string;
  displayName?: string | null;
  roles: readonly string[];
  emailConfirmed?: boolean;
}

export interface TokenResponse {
  accessToken: string;
  expiresAtUtc: string;
  user: AccountUser;
  /** 새 액세스 토큰을 받는 데 쓴다. 한 번 쓰면 바뀐다(회전). 서버가 발급하지 않으면 없다. */
  refreshToken?: string | null;
  refreshExpiresAtUtc?: string | null;
}

export interface ExternalProvider {
  name: string;
  displayName: string;
}

/** 계정에 연결된 로그인 수단. */
export interface AccountLogins {
  hasPassword: boolean;
  linked: readonly ExternalProvider[];
  available: readonly ExternalProvider[];
}

/** 웹 소셜 로그인을 시작할 주소 (같은 출처의 쿠키 로그인). 브라우저를 이 주소로 보낸다 — fetch 로 부르지 않는다. */
export function externalLoginUrl(
  provider: string,
  options: { returnUrl: string; errorUrl: string; rememberMe?: boolean },
): string {
  const query = new URLSearchParams({
    returnUrl: options.returnUrl,
    errorUrl: options.errorUrl,
    rememberMe: String(options.rememberMe ?? true),
  });
  return `${accountRoutes.externalLogin(provider)}?${query}`;
}

/** 소셜 로그인이 실패해 돌아온 주소의 조각(#error=…&error_description=…). 다른 조각이면 undefined. */
export function externalLoginError(hash: string): ApiError | undefined {
  const fragment = new URLSearchParams(hash.replace(/^#/, ""));
  const code = fragment.get("error");
  if (!code) return undefined;
  return new ApiError(401, { code, detail: fragment.get("error_description") ?? code });
}

const post = <T>(url: string, body: unknown) =>
  neoFetch<T>(url, { method: "POST", body: JSON.stringify(body) });

export const neoAccount = {
  /** 쿠키 로그인 (웹 SPA — 같은 출처라 이후 요청에 쿠키가 자동으로 붙는다). */
  cookieLogin: (request: LoginRequest) => post<void>(accountRoutes.login, request),
  cookieLoginTwoFactor: (request: TwoFactorCodeRequest) =>
    post<void>(accountRoutes.loginTwoFactor, request),
  cookieLoginRecovery: (request: TwoFactorCodeRequest) =>
    post<void>(accountRoutes.loginRecovery, request),
  /** JWT 발급 (앱). */
  issueToken: (request: LoginRequest) => post<TokenResponse>(accountRoutes.token, request),
  /** 리프레시 토큰 → 새 토큰 쌍. 앱은 보통 NeoSessionProvider 가 부른다. */
  refreshToken: (refreshToken: string) =>
    neoFetchAnonymous<TokenResponse>(accountRoutes.tokenRefresh, {
      method: "POST",
      body: JSON.stringify({ refreshToken }),
    }),
  /** 리프레시 토큰 폐기 (이 기기 로그아웃). */
  revokeToken: (refreshToken: string) =>
    neoFetchAnonymous<void>(accountRoutes.tokenRevoke, {
      method: "POST",
      body: JSON.stringify({ refreshToken }),
    }),
  register: (request: RegisterRequest) => post<AccountUser>(accountRoutes.register, request),
  externalProviders: () => neoFetch<ExternalProvider[]>(accountRoutes.externalProviders),
  /** 연결된 로그인 수단 (비밀번호 · 소셜). */
  logins: () => neoFetch<AccountLogins>(accountRoutes.logins),
  /** 소셜 계정 연결을 시작한다 → 브라우저를 보낼 주소. 끝나면 returnUrl 로 돌아온다 (실패하면 #error=…). */
  linkExternalLogin: (provider: string, returnUrl: string) =>
    post<{ url: string }>(accountRoutes.externalLoginLink(provider), { returnUrl }),
  /** 소셜 계정 연결을 끊는다. 마지막 로그인 수단이면 서버가 거절한다. */
  unlinkExternalLogin: (provider: string) =>
    neoFetch<void>(`${accountRoutes.logins}/${encodeURIComponent(provider)}`, { method: "DELETE" }),
  me: () => neoFetch<AccountUser>(accountRoutes.me),
  logout: () => post<void>(accountRoutes.logout, {}),
};
