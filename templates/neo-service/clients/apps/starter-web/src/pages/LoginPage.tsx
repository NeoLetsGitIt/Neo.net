import { useNeoI18n, useServerErrors, useWebSocialLogin } from "@neo/react";
import { SocialLoginButtons } from "@neo/react/social";
import { Alert, Field, TextInput } from "@neo/react/web";
import { useCookieLogin, useCookieLoginTwoFactor, useRegister } from "@neo/starter-api";
import { Button } from "@neo/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useNavigate } from "react-router";

/** 서버 AccountErrors.TwoFactorRequiredCode — 비밀번호는 맞고 2단계 코드가 필요하다. */
const TWO_FACTOR_REQUIRED = "account.two_factor_required";

/** 쿠키 로그인: 서버가 인증 쿠키를 심고, 이후 요청은 같은 출처라 쿠키가 자동으로 붙는다. */
export function LoginPage() {
  const { t } = useNeoI18n();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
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

  // 소셜 로그인: 서버에 키(Neo:Identity:External)가 있는 제공자만 나온다. 페이지를 떠났다가 로그인된 채 첫 화면으로 돌아온다.
  const social = useWebSocialLogin({ onError: errors.capture });

  const signedIn = async () => {
    await queryClient.resetQueries();
    navigate("/");   // 첫 화면 (App.tsx 의 index 경로)
  };

  const login = useCookieLogin({ mutation: { ...errors.handlers, onSuccess: signedIn } });
  const twoFactor = useCookieLoginTwoFactor({ mutation: { ...errors.handlers, onSuccess: signedIn } });
  const register = useRegister({
    mutation: {
      ...errors.handlers,
      onSuccess: () => login.mutate({ data: { email, password, rememberMe: true } }),
    },
  });
  const pending = login.isPending || twoFactor.isPending || register.isPending;

  return (
    <section className="mx-auto max-w-sm space-y-6">
      <div>
        <h1 className="text-2xl font-bold">{t("app.login.title")}</h1>
        <p className="mt-1 text-sm text-muted">
          {needsCode ? t("app.login.two_factor_hint") : t("app.login.subtitle")}
        </p>
      </div>
      <form
        className="space-y-3"
        onSubmit={(e) => {
          e.preventDefault();
          if (needsCode) twoFactor.mutate({ data: { code, rememberMe: true, rememberMachine: false } });
          else login.mutate({ data: { email, password, rememberMe: true } });
        }}
      >
        {needsCode ? (
          <Field label={t("app.login.two_factor")} error={errors.field("code")}>
            <TextInput
              autoComplete="one-time-code"
              inputMode="numeric"
              value={code}
              onChange={(e) => setCode(e.target.value)}
            />
          </Field>
        ) : (
          <>
            <Field label={t("app.login.email")} error={errors.field("email")}>
              <TextInput
                type="email"
                autoComplete="email"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
              />
            </Field>
            <Field label={t("app.login.password")} error={errors.field("password")}>
              <TextInput
                type="password"
                autoComplete="current-password"
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
            </Field>
          </>
        )}
        <Alert message={errors.message} />
        <Button type="submit" disabled={pending} className="w-full">
          {t("app.login.submit")}
        </Button>
        {!needsCode && (
          <Button
            variant="secondary"
            disabled={pending}
            className="w-full"
            onClick={() => register.mutate({ data: { email, password, displayName: null } })}
          >
            {t("app.login.register")}
          </Button>
        )}
      </form>
      {!needsCode && social.providers.length > 0 && (
        <div className="space-y-3">
          <p className="text-center text-sm text-muted">{t("neo.login.or")}</p>
          <SocialLoginButtons
            providers={social.providers}
            onSelect={social.signInWith}
            disabled={pending || social.leaving}
          />
        </div>
      )}
    </section>
  );
}
