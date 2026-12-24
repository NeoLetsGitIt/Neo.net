/** 앱이 기억하는 로그인 정보 — MAUI 앱의 AuthSession 과 같은 역할. */
export interface StoredSession {
  accessToken: string;
  /** 액세스 토큰의 만료 시각 (epoch ms). */
  expiresAt: number;
  /** 액세스 토큰을 갱신하는 데 쓴다. 없으면 만료 뒤 다시 로그인해야 한다. */
  refreshToken?: string;
  /** 리프레시 토큰의 만료 시각 (epoch ms). */
  refreshExpiresAt?: number;
  userId: string;
  email: string;
  /** 화면에 보여 줄 이름 (표시 이름이 없으면 이메일). */
  name: string;
}

/** 서버 POST /api/account/token 응답 (생성된 TokenResponse 와 같은 모양). */
export interface TokenResponseLike {
  accessToken: string;
  expiresAtUtc: string;
  refreshToken?: string | null;
  refreshExpiresAtUtc?: string | null;
  user: { id: string; email: string; displayName?: string | null };
}

export function sessionFromToken(token: TokenResponseLike): StoredSession {
  return {
    accessToken: token.accessToken,
    expiresAt: Date.parse(token.expiresAtUtc),
    ...refreshPart(
      token.refreshToken,
      token.refreshExpiresAtUtc ? Date.parse(token.refreshExpiresAtUtc) : undefined,
    ),
    userId: token.user.id,
    email: token.user.email,
    name: token.user.displayName ?? token.user.email,
  };
}

/**
 * 소셜 로그인 콜백 주소(<scheme>://auth#access_token=...&expires_at=...)의 조각을 읽는다.
 * 서버 /account/mobile-login 이 이 형식으로 앱에 토큰을 돌려준다.
 */
export function sessionFromRedirect(url: string): StoredSession | { error: string } {
  const fragment = new URLSearchParams(url.split("#")[1] ?? "");
  const error = fragment.get("error_description") ?? fragment.get("error");
  if (error) return { error };
  const accessToken = fragment.get("access_token");
  if (!accessToken) return { error: "missing access_token" };
  return {
    accessToken,
    expiresAt: Number(fragment.get("expires_at") ?? 0) * 1000,
    ...refreshPart(
      fragment.get("refresh_token"),
      Number(fragment.get("refresh_expires_at") ?? 0) * 1000 || undefined,
    ),
    userId: fragment.get("user_id") ?? "",
    email: fragment.get("email") ?? "",
    name: fragment.get("name") ?? fragment.get("email") ?? "",
  };
}

function refreshPart(token: string | null | undefined, expiresAt: number | undefined) {
  if (!token) return {};
  return expiresAt === undefined
    ? { refreshToken: token }
    : { refreshToken: token, refreshExpiresAt: expiresAt };
}

/** 저장소에서 읽은 문자열을 세션으로. 깨졌거나, 만료됐는데 갱신할 수도 없으면 null. */
export function parseStoredSession(raw: string | null, now = Date.now()): StoredSession | null {
  if (!raw) return null;
  try {
    const value = JSON.parse(raw) as Partial<StoredSession>;
    if (typeof value.accessToken !== "string" || typeof value.expiresAt !== "number") return null;
    const refresh =
      typeof value.refreshToken === "string" && (value.refreshExpiresAt ?? Infinity) > now
        ? refreshPart(value.refreshToken, value.refreshExpiresAt)
        : {};
    if (value.expiresAt <= now && !("refreshToken" in refresh)) return null;
    return {
      accessToken: value.accessToken,
      expiresAt: value.expiresAt,
      ...refresh,
      userId: value.userId ?? "",
      email: value.email ?? "",
      name: value.name ?? value.email ?? "",
    };
  } catch {
    return null;
  }
}
