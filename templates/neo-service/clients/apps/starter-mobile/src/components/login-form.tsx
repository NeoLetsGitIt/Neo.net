import { useServerErrors } from "@neo/react";
import {
  Button,
  colors,
  ErrorText,
  Field,
  sessionFromToken,
  useNeoSession,
} from "@neo/react-native";
import { useIssueToken, useRegister } from "@neo/starter-api";
import { useState } from "react";
import { ScrollView, StyleSheet, Text } from "react-native";
import { useI18n } from "@/lib/i18n";

/** 서버 AccountErrors.TwoFactorRequiredCode */
const TWO_FACTOR_REQUIRED = "account.two_factor_required";

/**
 * 비밀번호 로그인(JWT 발급) + 2단계 코드.
 * 소셜 로그인이 필요하면 heroes-mobile 의 login-form 처럼 /account/mobile-login 을 시스템 브라우저로 연다
 * (서버 Neo:Identity:MobileRedirectUris 에 starter-expo://auth 가 있어야 하고, Expo Go 가 아닌 개발 빌드가 필요하다).
 */
export function LoginForm() {
  const { t } = useI18n();
  const { signIn } = useNeoSession();
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [code, setCode] = useState("");
  const [needsCode, setNeedsCode] = useState(false);
  // 2단계 코드 요구는 오류가 아니라 다음 단계다 — 코드 입력란을 연다.
  const errors = useServerErrors({
    fallback: t("app.common.api_error"),
    intercept: (e) => {
      if (e.code !== TWO_FACTOR_REQUIRED) return false;
      setNeedsCode(true);
      return true;
    },
  });
  const token = useIssueToken({
    mutation: { ...errors.handlers, onSuccess: (r) => signIn(sessionFromToken(r)) },
  });
  const register = useRegister({
    mutation: {
      onSuccess: () => token.mutate({ data: { email, password, rememberMe: true } }),
      ...errors.handlers,
    },
  });
  const pending = token.isPending || register.isPending;

  return (
    <ScrollView contentContainerStyle={styles.container} keyboardShouldPersistTaps="handled">
      <Text style={styles.title}>{t("app.login.title")}</Text>
      <Text style={styles.subtitle}>
        {needsCode ? t("app.login.two_factor_hint") : t("app.login.subtitle")}
      </Text>

      <Field
        label={t("app.login.email")}
        value={email}
        onChangeText={setEmail}
        autoCapitalize="none"
        keyboardType="email-address"
        autoComplete="email"
        error={errors.field("email")}
        editable={!needsCode}
      />
      <Field
        label={t("app.login.password")}
        value={password}
        onChangeText={setPassword}
        secureTextEntry
        autoComplete="password"
        error={errors.field("password")}
        editable={!needsCode}
      />
      {needsCode && (
        <Field
          label={t("app.login.two_factor")}
          value={code}
          onChangeText={setCode}
          keyboardType="number-pad"
          autoComplete="one-time-code"
        />
      )}
      <ErrorText>{errors.message}</ErrorText>

      <Button
        title={t("app.login.submit")}
        disabled={pending}
        onPress={() => {
          token.mutate({
            data: { email, password, rememberMe: true, twoFactorCode: needsCode ? code : null },
          });
        }}
      />
      {!needsCode && (
        <Button
          title={t("app.login.register")}
          variant="secondary"
          disabled={pending}
          onPress={() => {
            register.mutate({ data: { email, password, displayName: null } });
          }}
        />
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: { padding: 24, gap: 14, backgroundColor: colors.background, flexGrow: 1 },
  title: { fontSize: 26, fontWeight: "700", color: colors.text },
  subtitle: { fontSize: 14, color: colors.muted, marginBottom: 8 },
});
