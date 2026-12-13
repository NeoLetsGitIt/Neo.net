/** 회원 API 계약 (C# Neo.Identity.Contracts 와 같은 이름 · 주소). */

export const AccountRoutes = {
  register: "api/account/register",
  token: "api/account/token",
  tokenRefresh: "api/account/token/refresh",
  tokenRevoke: "api/account/token/revoke",
  guest: "api/account/guest",
  guestUpgrade: "api/account/guest/upgrade",
  externalToken: "api/account/external-token",
  externalTokenLink: "api/account/external-token/link",
  me: "api/account/me",
} as const;

/** 네이티브 ID 토큰 제공자 (서버 ExternalTokenProviders). */
export const ExternalTokenProviders = {
  apple: "Apple",
  google: "Google",
} as const;

export type ExternalTokenProvider =
  (typeof ExternalTokenProviders)[keyof typeof ExternalTokenProviders];

export interface UserDto {
  id: string;
  email: string;
  displayName?: string | null;
  roles: readonly string[];
  emailConfirmed?: boolean;
  /** 이메일 없는 게스트(기기) 계정. */
  isGuest?: boolean;
}

export interface TokenResponse {
  accessToken: string;
  /** ISO 시각 (UTC). */
  expiresAtUtc: string;
  user: UserDto;
  refreshToken?: string | null;
  refreshExpiresAtUtc?: string | null;
}

export interface RegisterRequest {
  email: string;
  password: string;
  displayName?: string | null;
}
