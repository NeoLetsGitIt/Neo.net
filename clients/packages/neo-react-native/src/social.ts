import * as Linking from "expo-linking";
import * as WebBrowser from "expo-web-browser";
import { useCallback } from "react";
import { useNeoSession } from "./session";
import { sessionFromRedirect } from "./session-core";

export type SocialLoginResult =
  | { status: "signed-in" }
  | { status: "cancelled" }
  | { status: "error"; error: string };

/**
 * 소셜 로그인 (Google, 카카오, 네이버 …). 시스템 브라우저로 서버의 /account/mobile-login/{provider} 를 열고,
 * 서버가 앱 주소(<scheme>://auth)로 돌려준 토큰으로 로그인한다.
 *
 * - 앱 주소는 서버 설정 Neo:Identity:MobileRedirectUris 에 있어야 한다.
 * - Expo Go 의 exp:// 주소는 미리 등록할 수 없으므로 개발 빌드(또는 스토어 빌드)가 필요하다.
 * <code>
 * const social = useSocialLogin();
 * const result = await social.signInWith("Google");
 * if (result.status === "error") errors.show(result.error);
 * </code>
 */
export function useSocialLogin(path = "auth") {
  const { apiUrl, signIn } = useNeoSession();

  const signInWith = useCallback(
    async (provider: string): Promise<SocialLoginResult> => {
      const redirectUri = Linking.createURL(path);
      const url = `${apiUrl}/account/mobile-login/${encodeURIComponent(provider)}?redirectUri=${encodeURIComponent(redirectUri)}`;
      const result = await WebBrowser.openAuthSessionAsync(url, redirectUri);
      if (result.type !== "success") return { status: "cancelled" };
      const parsed = sessionFromRedirect(result.url);
      if ("error" in parsed) return { status: "error", error: parsed.error };
      await signIn(parsed);
      return { status: "signed-in" };
    },
    [apiUrl, signIn, path],
  );

  return { signInWith };
}
