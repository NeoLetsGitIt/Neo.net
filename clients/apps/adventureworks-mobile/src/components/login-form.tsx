import { NeoLoginForm } from "@neo/react-native";
import { useI18n } from "@/lib/i18n";

/** 로그인 화면은 프레임워크(@neo/react-native 의 NeoLoginForm) — 앱은 이름과 서버 오류 문구만 정한다. */
export function LoginForm() {
  const { t } = useI18n();
  return <NeoLoginForm brand={t("app.brand")} fallbackError={t("app.common.api_error")} />;
}
