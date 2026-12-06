import { useNeoI18n } from "@neo/react";
import { NeoLoginPage } from "@neo/react/web";
import { useNavigate } from "react-router";

/** 로그인 화면은 프레임워크(@neo/react/web 의 NeoLoginPage) — 앱은 로그인 뒤 갈 곳과 서버 오류 문구만 정한다. */
export function LoginPage() {
  const { t } = useNeoI18n();
  const navigate = useNavigate();
  return (
    <NeoLoginPage
      onSignedIn={() => navigate("/stock-items")}
      fallbackError={t("app.common.api_error")}
    />
  );
}
