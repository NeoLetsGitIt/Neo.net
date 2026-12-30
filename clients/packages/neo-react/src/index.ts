/**
 * @neo/react — Neo.net 서버와 함께 쓰는 React 기반 코드 (Blazor 의 Neo.Blazor 에 해당).
 *
 * 이 진입점은 플랫폼 공통이다: React 웹(Vite)과 React Native(Expo) 양쪽에서 쓴다.
 * 웹 화면 컴포넌트(Field, Pager, Alert …)는 "@neo/react/web" 에 있다.
 */
export {
  type AiModelOption,
  type AiRun,
  type AiRunOptions,
  aiOptionLabel,
  aiSettingsQueryOptions,
  useAiRun,
} from "./ai";
export { neoCatalogs } from "./catalog";
export { type ServerErrors, type ServerErrorsOptions, useServerErrors } from "./errors";
export {
  type NeoI18n,
  NeoI18nProvider,
  type NeoI18nProviderProps,
  useNeoI18n,
  useNeoText,
} from "./i18n";
export { type PageInfo, pageWindow } from "./paging";
export { currentUserQueryOptions, queryKeyStartsWith, retryUnlessUnauthorized } from "./query";
export {
  useWebSocialLogin,
  type WebSocialLogin,
  type WebSocialLoginOptions,
} from "./web-social";
