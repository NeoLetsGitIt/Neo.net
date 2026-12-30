import { neoAccount, TWO_FACTOR_REQUIRED } from "@neo/client";
import { Button } from "@neo/ui";
import { useMutation, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useServerErrors } from "../errors";
import { useNeoI18n } from "../i18n";
import { SocialLoginButtons } from "../social-buttons";
import { useWebSocialLogin } from "../web-social";
import { Alert } from "./alert";
import { Field, TextInput } from "./field";

export interface NeoLoginPageProps {
  /** 로그인되면 부른다 (보통 목록 화면으로 이동). 캐시된 쿼리는 이미 초기화된 뒤다. */
  onSignedIn: () => void;
  /** 서버에 닿지 못했을 때 보일 문구 (기본: neo.ui.request_failed). */
  fallbackError?: string;
  /** 소셜 로그인 뒤 돌아올 주소 (기본: 이 화면의 한 단계 위 — /app/login 이면 /app/). 페이지가 새로 열리므로 onSignedIn 은 부르지 않는다. */
  socialReturnUrl?: string;
}

type Step = "login" | "register" | "two-factor" | "recovery";

/**
 * 웹 로그인 화면: 쿠키 로그인 → (2단계 인증 계정이면) 인증 앱 코드 또는 복구 코드, 가입 후 로그인, 소셜 로그인(서버에 키가 있는 제공자만).
 * Blazor 의 /account/login (Neo.Identity.Blazor) 과 같은 서버 API 를 쓴다. 문구 키는 neo.login.*.
 *
 *   <Route path="login" element={<NeoLoginPage onSignedIn={() => navigate("/heroes")} />} />
 */
export function NeoLoginPage({ onSignedIn, fallbackError, socialReturnUrl }: NeoLoginPageProps) {
  const { t } = useNeoI18n();
  const queryClient = useQueryClient();
  const [step, setStep] = useState<Step>("login");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [code, setCode] = useState("");
  // 필드 오류는 입력 아래에만, 없으면(비밀번호 틀림 등) 위에 한 줄로. 2단계 코드 요구는 오류가 아니라 다음 단계다.
  const errors = useServerErrors({
    fallback: fallbackError,
    intercept: (e) => {
      if (e.code !== TWO_FACTOR_REQUIRED) return false;
      setStep("two-factor");
      return true;
    },
  });

  const social = useWebSocialLogin({ onError: errors.capture, returnUrl: socialReturnUrl });

  const signedIn = async () => {
    await queryClient.resetQueries();
    onSignedIn();
  };

  // 쿠키 로그인: 서버가 인증 쿠키를 심고, 이후 요청은 같은 출처라 쿠키가 자동으로 붙는다.
  const handlers = { ...errors.handlers, onSuccess: signedIn };
  const login = useMutation({ mutationFn: neoAccount.cookieLogin, ...handlers });
  const twoFactor = useMutation({ mutationFn: neoAccount.cookieLoginTwoFactor, ...handlers });
  const recovery = useMutation({ mutationFn: neoAccount.cookieLoginRecovery, ...handlers });
  const register = useMutation({
    mutationFn: neoAccount.register,
    ...errors.handlers,
    onSuccess: () => login.mutate({ email, password, rememberMe: true }),
  });
  const pending =
    login.isPending || twoFactor.isPending || recovery.isPending || register.isPending;

  const submit = () => {
    if (step === "login") login.mutate({ email, password, rememberMe: true });
    if (step === "register") register.mutate({ email, password, displayName: displayName || null });
    if (step === "two-factor") twoFactor.mutate({ code, rememberMe: true, rememberMachine: false });
    if (step === "recovery") recovery.mutate({ code, rememberMe: true, rememberMachine: false });
  };

  const secondFactor = step === "two-factor" || step === "recovery";

  return (
    <section className="mx-auto max-w-sm space-y-6">
      <div>
        <h1 className="text-2xl font-bold">
          {t(step === "register" ? "neo.login.register" : "neo.login.title")}
        </h1>
        <p className="mt-1 text-sm text-muted">
          {secondFactor ? t("neo.login.two_factor_hint") : t("neo.login.subtitle")}
        </p>
      </div>
      <form
        className="space-y-3"
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        {!secondFactor && (
          <>
            <Field label={t("neo.login.email")} error={errors.field("email")}>
              <TextInput
                type="email"
                autoComplete="email"
                value={email}
                onChange={(e) => setEmail(e.target.value)}
              />
            </Field>
            <Field label={t("neo.login.password")} error={errors.field("password")}>
              <TextInput
                type="password"
                autoComplete={step === "register" ? "new-password" : "current-password"}
                value={password}
                onChange={(e) => setPassword(e.target.value)}
              />
            </Field>
            {step === "register" && (
              <Field label={t("neo.login.display_name")} error={errors.field("displayName")}>
                <TextInput value={displayName} onChange={(e) => setDisplayName(e.target.value)} />
              </Field>
            )}
          </>
        )}
        {secondFactor && (
          <Field
            label={step === "recovery" ? t("neo.login.recovery_code") : t("neo.login.two_factor")}
            error={errors.field("code")}
          >
            <TextInput
              autoComplete="one-time-code"
              inputMode={step === "recovery" ? "text" : "numeric"}
              value={code}
              onChange={(e) => setCode(e.target.value)}
            />
          </Field>
        )}
        <Alert message={errors.message} />
        <Button type="submit" disabled={pending} className="w-full">
          {step === "register" ? t("neo.login.register_submit") : t("neo.login.submit")}
        </Button>
      </form>

      {!secondFactor && social.providers.length > 0 && (
        <div className="space-y-3">
          <p className="text-center text-sm text-muted">{t("neo.login.or")}</p>
          <SocialLoginButtons
            providers={social.providers}
            onSelect={social.signInWith}
            disabled={pending || social.leaving}
          />
        </div>
      )}

      {step === "two-factor" && (
        <button
          type="button"
          className="text-sm text-primary hover:underline"
          onClick={() => setStep("recovery")}
        >
          {t("neo.login.recovery_code")}
        </button>
      )}
      {!secondFactor && (
        <button
          type="button"
          className="text-sm text-primary hover:underline"
          onClick={() => {
            setStep(step === "login" ? "register" : "login");
            errors.clear();
          }}
        >
          {step === "login" ? t("neo.login.switch_to_register") : t("neo.login.switch_to_login")}
        </button>
      )}
    </section>
  );
}
