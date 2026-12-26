import type { Catalogs } from "@neo/i18n";

/** 화면 패키지(@neo/react, @neo/react-native)가 쓰는 프레임워크 문구의 키 접두사. */
export const neoCatalogPrefixes = ["neo.ui.", "neo.login.", "neo.dialog."] as const;

/**
 * @neo/react·@neo/react-native 컴포넌트가 쓰는 프레임워크 문구 — C# Neo.Core/Localization/neo.{ko,en}.json 의
 * neo.ui.* (공통 UI), neo.login.* (로그인 화면), neo.dialog.* (대화상자) 와 같다 (catalog.test.ts 가 두 쪽이 같은지 확인한다).
 * MAUI 앱도 같은 키를 쓴다. NeoI18nProvider 가 앱 카탈로그 밑에 자동으로 깐다. 앱 카탈로그에 같은 키를 넣으면 앱 문구가 이긴다.
 */
export const neoCatalogs: Catalogs = {
  ko: {
    "neo.ui.close": "닫기",
    "neo.ui.previous": "이전",
    "neo.ui.next": "다음",
    "neo.ui.loading": "불러오는 중...",
    "neo.ui.request_failed": "서버에 연결할 수 없습니다. 잠시 후 다시 시도해 주세요.",
    "neo.ui.version_reloaded":
      "다른 곳에서 먼저 바뀌었습니다. 최신 내용을 불러왔으니 다시 시도해 주세요.",
    "neo.ui.language": "언어",
    "neo.ui.ai_model": "AI 모델",
    "neo.ui.ai_device": "기기 안에서 먼저 (무료)",
    "neo.ui.ai_default": "{0} (기본)",
    "neo.ui.ai_once": "{0} (이번 한 번만)",
    "neo.login.title": "로그인",
    "neo.login.subtitle": "웹과 같은 계정으로 로그인하세요.",
    "neo.login.email": "이메일",
    "neo.login.password": "비밀번호",
    "neo.login.submit": "로그인",
    "neo.login.register": "회원 가입 후 로그인",
    "neo.login.two_factor": "인증 코드 (6자리)",
    "neo.login.two_factor_hint": "2단계 인증이 켜진 계정입니다. 인증 앱의 코드를 입력하세요.",
    "neo.login.or": "또는",
    "neo.login.continue_with": "{0} 로 계속하기",
    "neo.login.social_cancelled": "로그인이 취소되었습니다.",
    "neo.dialog.ok": "확인",
    "neo.dialog.cancel": "취소",
    "neo.dialog.notice": "알림",
    "neo.login.signin": "로그인",
    "neo.login.display_name": "표시 이름 (선택)",
    "neo.login.switch_to_register": "계정이 없나요? 회원 가입",
    "neo.login.switch_to_login": "이미 계정이 있나요? 로그인",
    "neo.login.register_submit": "가입하고 로그인",
    "neo.login.recovery_code": "복구 코드로 로그인",
  },
  en: {
    "neo.ui.close": "Close",
    "neo.ui.previous": "Previous",
    "neo.ui.next": "Next",
    "neo.ui.loading": "Loading...",
    "neo.ui.request_failed": "Cannot reach the server. Please try again later.",
    "neo.ui.version_reloaded":
      "Someone else changed this first. The latest data has been loaded; please try again.",
    "neo.ui.language": "Language",
    "neo.ui.ai_model": "AI model",
    "neo.ui.ai_device": "On this device first (free)",
    "neo.ui.ai_default": "{0} (default)",
    "neo.ui.ai_once": "{0} (this time only)",
    "neo.login.title": "Sign in",
    "neo.login.subtitle": "Use the same account as the website.",
    "neo.login.email": "Email",
    "neo.login.password": "Password",
    "neo.login.submit": "Sign in",
    "neo.login.register": "Sign up and sign in",
    "neo.login.two_factor": "Verification code (6 digits)",
    "neo.login.two_factor_hint":
      "Two-factor authentication is on. Enter the code from your authenticator app.",
    "neo.login.or": "or",
    "neo.login.continue_with": "Continue with {0}",
    "neo.login.social_cancelled": "Sign-in was cancelled.",
    "neo.dialog.ok": "OK",
    "neo.dialog.cancel": "Cancel",
    "neo.dialog.notice": "Notice",
    "neo.login.signin": "Sign in",
    "neo.login.display_name": "Display name (optional)",
    "neo.login.switch_to_register": "No account? Sign up",
    "neo.login.switch_to_login": "Have an account? Sign in",
    "neo.login.register_submit": "Sign up and sign in",
    "neo.login.recovery_code": "Use a recovery code",
  },
};
