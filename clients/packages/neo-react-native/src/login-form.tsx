import { neoAccount, TWO_FACTOR_REQUIRED } from "@neo/client";
import { useNeoI18n, useServerErrors } from "@neo/react";
import { useMutation, useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { ScrollView, StyleSheet, Text, View } from "react-native";
import { Button, ErrorText, Field } from "./components";
import { useNeoSession } from "./session";
import { sessionFromToken } from "./session-core";
import { useSocialLogin } from "./social";
import { colors } from "./theme";

export interface NeoLoginFormProps {
  /** 제목 위에 작게 보일 앱 이름 (예: t("app.brand")). */
  brand?: string;
  /** 서버에 닿지 못했을 때 보일 문구 (기본: neo.ui.request_failed). */
  fallbackError?: string;
  /** 소셜 로그인 버튼을 보일지 (기본 true — 서버에 설정된 제공자가 있을 때만 나타난다). */
  socialLogin?: boolean;
}

/**
 * 앱 로그인 화면: 비밀번호 로그인(JWT 발급) + 2단계 코드 + 가입 후 로그인 + 소셜 로그인. MAUI 앱의 LoginViewModel 과 같은 흐름이다.
 * 소셜 로그인은 시스템 브라우저로 서버의 /account/mobile-login 을 열고, 서버가 앱 주소(<scheme>://auth)로 토큰을 돌려준다.
 * 그 앱 주소는 서버 설정 Neo:Identity:MobileRedirectUris 에 있어야 한다 (Expo Go 는 불가, 개발 빌드 필요). 문구 키는 neo.login.*.
 */
export function NeoLoginForm({ brand, fallbackError, socialLogin = true }: NeoLoginFormProps) {
  const { t } = useNeoI18n();
  const { signIn } = useNeoSession();
  const social = useSocialLogin();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [needsCode, setNeedsCode] = useState(false);
  const providers = useQuery({
    queryKey: ["/api/account/external-providers"],
    queryFn: neoAccount.externalProviders,
    enabled: socialLogin,
  });
  // 2단계 코드 요구는 오류가 아니라 다음 단계다 — 코드 입력란을 연다.
  const errors = useServerErrors({
    fallback: fallbackError,
    intercept: (e) => {
      if (e.code !== TWO_FACTOR_REQUIRED) return false;
      setNeedsCode(true);
      return true;
    },
  });
  const token = useMutation({
    mutationFn: neoAccount.issueToken,
    ...errors.handlers,
    onSuccess: (r) => signIn(sessionFromToken(r)),
  });
  const register = useMutation({
    mutationFn: neoAccount.register,
    ...errors.handlers,
    onSuccess: () => token.mutate({ email, password, rememberMe: true }),
  });
  const pending = token.isPending || register.isPending;

  const login = () => {
    token.mutate({ email, password, rememberMe: true, twoFactorCode: needsCode ? code : null });
  };

  const signInWith = async (provider: string) => {
    const result = await social.signInWith(provider);
    if (result.status === "cancelled") errors.show(t("neo.login.social_cancelled"));
    if (result.status === "error") errors.show(result.error);
  };

  return (
    <ScrollView contentContainerStyle={styles.container} keyboardShouldPersistTaps="handled">
      {brand ? <Text style={styles.brand}>{brand}</Text> : null}
      <Text style={styles.title}>{t("neo.login.title")}</Text>
      <Text style={styles.subtitle}>
        {needsCode ? t("neo.login.two_factor_hint") : t("neo.login.subtitle")}
      </Text>

      <Field
        label={t("neo.login.email")}
        value={email}
        onChangeText={setEmail}
        autoCapitalize="none"
        keyboardType="email-address"
        autoComplete="email"
        error={errors.field("email")}
        editable={!needsCode}
      />
      <Field
        label={t("neo.login.password")}
        value={password}
        onChangeText={setPassword}
        secureTextEntry
        autoComplete="password"
        error={errors.field("password")}
        editable={!needsCode}
      />
      {needsCode && (
        <Field
          label={t("neo.login.two_factor")}
          value={code}
          onChangeText={setCode}
          keyboardType="number-pad"
          autoComplete="one-time-code"
        />
      )}
      <ErrorText>{errors.message}</ErrorText>

      <Button title={t("neo.login.submit")} onPress={login} disabled={pending} />
      {!needsCode && (
        <Button
          title={t("neo.login.register")}
          variant="secondary"
          disabled={pending}
          onPress={() => register.mutate({ email, password, displayName: null })}
        />
      )}

      {socialLogin && !needsCode && (providers.data?.length ?? 0) > 0 && (
        <View style={styles.social}>
          <Text style={styles.or}>{t("neo.login.or")}</Text>
          {providers.data?.map((p) => (
            <Button
              key={p.name}
              title={t("neo.login.continue_with", p.displayName)}
              variant="secondary"
              onPress={() => void signInWith(p.name)}
            />
          ))}
        </View>
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: { padding: 24, gap: 14, backgroundColor: colors.background, flexGrow: 1 },
  brand: { fontSize: 13, fontWeight: "600", color: colors.primary },
  title: { fontSize: 26, fontWeight: "700", color: colors.text },
  subtitle: { fontSize: 14, color: colors.muted, marginBottom: 8 },
  social: { gap: 10, marginTop: 8 },
  or: { textAlign: "center", color: colors.muted },
});
