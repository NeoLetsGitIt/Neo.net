import { isApiError, neoAccount } from "@neo/client";
import { type StoredSession, sessionFromToken } from "./session-core";

/** 만료 몇 ms 전부터 미리 갱신하는가. */
const REFRESH_BEFORE_EXPIRY = 60_000;

export interface SessionHolder {
  get(): StoredSession | null;
  /** 갱신된 세션으로 바꾼다 (로그인한 사용자는 그대로). */
  replace(next: StoredSession): Promise<void>;
  /** 서버가 갱신을 거부했다 — 다시 로그인해야 한다. */
  end(): Promise<void>;
}

/**
 * 액세스 토큰 갱신 — C# Neo.App 의 AuthSession 과 같은 규칙:
 * - 만료가 가까우면 요청 전에, 서버가 401 이면 요청 후에 갱신한다. 동시에 여러 요청이 와도 갱신은 한 번
 * - 서버가 거부하면 세션을 끝내고, 네트워크 · 서버 오류로 갱신하지 못하면 세션을 유지한다
 */
export class TokenRefresher {
  private refreshing: { basedOn: StoredSession; result: Promise<string | null> } | null = null;
  /** 마지막 갱신이 일시적인 이유(네트워크 등)로 실패했다 — 이때의 401 로 로그아웃하면 안 된다. */
  suspended = false;

  constructor(
    private readonly holder: SessionHolder,
    private readonly now: () => number = Date.now,
  ) {}

  /** 요청에 붙일 토큰. */
  async getToken(): Promise<string | null> {
    const session = this.holder.get();
    if (!session) return null;
    if (session.refreshToken && session.expiresAt - this.now() <= REFRESH_BEFORE_EXPIRY) {
      return (await this.refresh(session)) ?? this.holder.get()?.accessToken ?? null;
    }
    return session.accessToken;
  }

  /** 서버가 401 로 거부한 토큰을 대신할 새 토큰. 갱신할 수 없으면 null. */
  async renew(rejected: string): Promise<string | null> {
    const session = this.holder.get();
    if (!session) return null;
    if (session.accessToken !== rejected) return session.accessToken; // 그사이 갱신됐다
    return session.refreshToken ? this.refresh(session) : null;
  }

  private refresh(basedOn: StoredSession): Promise<string | null> {
    if (this.refreshing?.basedOn === basedOn) return this.refreshing.result;
    const result = this.run(basedOn).finally(() => {
      if (this.refreshing?.basedOn === basedOn) this.refreshing = null;
    });
    this.refreshing = { basedOn, result };
    return result;
  }

  private async run(basedOn: StoredSession): Promise<string | null> {
    try {
      const next = sessionFromToken(await neoAccount.refreshToken(basedOn.refreshToken ?? ""));
      if (this.holder.get() !== basedOn) {
        // 갱신하는 사이 로그아웃했다 — 새로 받은 토큰도 폐기한다
        if (next.refreshToken) void neoAccount.revokeToken(next.refreshToken).catch(() => {});
        return null;
      }
      this.suspended = false;
      await this.holder.replace(next);
      return next.accessToken;
    } catch (error) {
      const rejected = isRejected(error);
      if (this.holder.get() === basedOn) {
        this.suspended = !rejected;
        if (rejected) await this.holder.end();
      }
      return null;
    }
  }
}

// 네트워크 · 서버 오류 · 요청 과다 · 제재는 토큰이 무효가 된 것이 아니다
function isRejected(error: unknown): boolean {
  if (!isApiError(error)) return false;
  return error.status === 401 || (error.status === 403 && error.code !== "account.sanctioned");
}
