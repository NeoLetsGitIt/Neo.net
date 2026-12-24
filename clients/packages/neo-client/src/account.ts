import { neoFetch, neoFetchAnonymous } from "./index";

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
  me: () => neoFetch<AccountUser>(accountRoutes.me),
  logout: () => post<void>(accountRoutes.logout, {}),
};
