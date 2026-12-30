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
  externalProviders: "api/account/external-providers",
  externalLoginLink: (provider: string) =>
    `api/account/external-login/${encodeURIComponent(provider)}/link`,
  /** 앱: 폰의 브라우저를 다녀와 받은 표로 연결한다 (POST, 로그인 필요) → 새 토큰. */
  externalLinkTicket: "api/account/external-login/link-ticket",
  mobileLogin: (provider: string) => `account/mobile-login/${encodeURIComponent(provider)}`,
  me: "api/account/me",
  /** 표시 이름 바꾸기 (PUT, 로그인 필요) → 바뀐 UserDto. */
  displayName: "api/account/me/display-name",
} as const;

/** 네이티브 ID 토큰 제공자 (서버 ExternalTokenProviders). */
export const ExternalTokenProviders = {
  apple: "Apple",
  google: "Google",
} as const;

export type ExternalTokenProvider =
  (typeof ExternalTokenProviders)[keyof typeof ExternalTokenProviders];

/** 서버에 키가 설정된 웹 소셜 로그인 제공자. */
export interface ExternalProviderDto {
  name: string;
  displayName: string;
}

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

/** 회원 제재 (C# Neo.Identity.Contracts.SanctionDto). endsAtUtc 가 없으면 영구. */
export interface SanctionDto {
  id: string;
  userId: string;
  reason: string;
  note?: string | null;
  startsAtUtc: string;
  endsAtUtc?: string | null;
  createdBy?: string | null;
  liftedAtUtc?: string | null;
  liftedBy?: string | null;
  liftReason?: string | null;
  isActive: boolean;
}

/** 제재 적용 요청 (관리자). durationMinutes · endsAtUtc 가 모두 없으면 영구 정지. */
export interface ApplySanctionRequest {
  reason: string;
  note?: string | null;
  durationMinutes?: number | null;
  endsAtUtc?: string | null;
}

/** 관리자용 제재 API 경로 (서버 MapNeoSanctionEndpoints — Admin 역할 필요). */
export const SanctionRoutes = {
  /** GET 기록 · POST 적용. */
  forUser: (userId: string) => `api/admin/users/${encodeURIComponent(userId)}/sanctions`,
  /** POST 해제 ({ reason? }). */
  lift: (sanctionId: string) => `api/admin/sanctions/${encodeURIComponent(sanctionId)}/lift`,
} as const;
