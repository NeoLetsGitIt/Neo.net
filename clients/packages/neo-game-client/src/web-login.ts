import { type NeoAuthSession, newLoginState } from "./auth";
import type { ApiResult } from "./errors";

/** localStorage · sessionStorage 처럼 생긴 것. */
export interface LoginStateStorage {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

export interface WebLoginOptions {
  /** 로그인하러 떠난 동안 확인 값을 두는 이름 (sessionStorage). */
  stateKey: string;
  /** 돌아올 주소. 서버 설정 Neo:Identity:MobileRedirectUris 에 있어야 한다. */
  returnUrl: string;
  storage?: LoginStateStorage;
}

/**
 * 웹 화면의 소셜 로그인: 버튼에서 `start`, 화면이 열릴 때 `finish`.
 * 손님이면 하던 것을 지닌 채 회원이 되고, 이미 쓰던 소셜 계정이면 그 계정으로 바뀐다.
 */
export function createWebLogin(auth: NeoAuthSession, options: WebLoginOptions) {
  const { stateKey, returnUrl, storage = window.sessionStorage } = options;
  return {
    /** 제공자의 화면으로 떠난다. 실패하면 화면은 그대로이고 까닭이 온다. */
    async start(provider: string): Promise<ApiResult<string>> {
      const state = newLoginState();
      storage.setItem(stateKey, state);
      const result = await auth.startWebLogin(provider, returnUrl, state);
      if (result.isSuccess) window.location.assign(result.value);
      return result;
    },

    /** 로그인하고 돌아온 화면이면 마친다. 아니면 null. 토큰이 주소와 방문 기록에 남지 않게 지운다. */
    async finish() {
      const { hash, pathname, search } = window.location;
      if (!hash) return null;
      const result = await auth.finishWebLogin(hash, storage.getItem(stateKey));
      if (!result) return null;
      window.history.replaceState(null, "", pathname + search);
      storage.removeItem(stateKey);
      return result;
    },
  };
}
