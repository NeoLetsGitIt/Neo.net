import {
  type ApiError,
  type ExternalProvider,
  externalLoginError,
  externalLoginUrl,
  neoAccount,
} from "@neo/client";
import { useQuery } from "@tanstack/react-query";
import { useEffect, useRef, useState } from "react";

export interface WebSocialLoginOptions {
  /** 돌아왔을 때의 실패 (취소 · 이미 가입된 이메일 · 2단계 코드 필요 …). useServerErrors 의 capture 를 그대로 넘긴다. */
  onError: (error: ApiError) => void;
  /** 로그인한 뒤 갈 주소 (같은 사이트의 경로). 기본은 지금 주소의 한 단계 위 — /app/login 이면 /app/. */
  returnUrl?: string;
  /** false 면 제공자를 묻지 않는다 (폰 앱 안의 화면 등). */
  enabled?: boolean;
}

export interface WebSocialLogin {
  /** 서버에 키가 설정된 제공자. 없으면 빈 배열 — 버튼을 보이지 않는다. */
  providers: readonly ExternalProvider[];
  /** 제공자의 로그인 화면으로 떠난다. 처음이면 가입, 아니면 로그인된 채 returnUrl 로 돌아온다. */
  signInWith: (provider: string) => void;
  /** 로그인한 계정에 소셜 계정을 연결하러 떠난다. 지금 화면으로 돌아온다. */
  link: (provider: string) => Promise<void>;
  /** 떠나는 중. */
  leaving: boolean;
}

/**
 * 웹 화면의 소셜 로그인 (쿠키 로그인, 같은 출처). 버튼은 "@neo/react/social" 의 SocialLoginButtons.
 * <code>
 * const errors = useServerErrors();
 * const social = useWebSocialLogin({ onError: errors.capture });
 * <SocialLoginButtons providers={social.providers} onSelect={social.signInWith} />
 * </code>
 * React Native(Expo) 는 @neo/react-native 의 useSocialLogin 을 쓴다.
 */
export function useWebSocialLogin(options: WebSocialLoginOptions): WebSocialLogin {
  const { returnUrl, enabled = true } = options;
  const [leaving, setLeaving] = useState(false);
  const onError = useRef(options.onError);
  onError.current = options.onError;

  const providers = useQuery({
    queryKey: ["/api/account/external-providers"],
    queryFn: neoAccount.externalProviders,
    staleTime: Number.POSITIVE_INFINITY,
    enabled,
  });

  useEffect(() => {
    const error = externalLoginError(window.location.hash);
    if (error) {
      // 새로 고침하면 또 보이지 않게 주소에서 지운다
      const { pathname, search } = window.location;
      window.history.replaceState(window.history.state, "", pathname + search);
      onError.current(error);
    }
    // 제공자 화면에서 "뒤로" 로 돌아오면 떠나기 전 화면이 그대로 살아난다 — 버튼을 다시 켠다
    const back = () => setLeaving(false);
    window.addEventListener("pageshow", back);
    return () => window.removeEventListener("pageshow", back);
  }, []);

  return {
    providers: providers.data ?? [],
    leaving,
    signInWith: (provider) => {
      setLeaving(true);
      window.location.assign(
        externalLoginUrl(provider, {
          returnUrl: returnUrl ?? new URL(".", window.location.href).pathname,
          errorUrl: window.location.pathname,
        }),
      );
    },
    link: async (provider) => {
      setLeaving(true);
      try {
        const { url } = await neoAccount.linkExternalLogin(provider, window.location.pathname);
        window.location.assign(url);
      } catch (error) {
        setLeaving(false);
        throw error;
      }
    },
  };
}
