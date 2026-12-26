import Constants from "expo-constants";
import { defaultTheme, type NeoTheme, themes } from "./themes.g";

export type { NeoTheme };

/**
 * 앱 테마. 앱의 설정 파일 app.json 에서 고른다 (웹 · 서버의 Neo:Theme:Name 과 같은 이름):
 *   "expo": { "extra": { "neoTheme": "gallery" } }
 * 값(themes.g.ts)은 웹과 같은 테마 파일(Neo.Core/Theming/Themes/*.json)에서 만든다. 앱을 새로 만들거나 업데이트를 내보내면 바뀐다.
 */
export function resolveTheme(name: unknown): NeoTheme {
  const found = themes.find((t) => t.name === name);
  if (!found && name) console.warn(`테마 '${name}' 이 없어 ${defaultTheme} 를 씁니다.`);
  return found ?? (themes.find((t) => t.name === defaultTheme) as NeoTheme);
}

export const theme = resolveTheme(Constants.expoConfig?.extra?.neoTheme);

export const colors = theme.colors;

/** 입력 · 상자 모서리 */
export const radius = theme.radius;

/** 버튼 모서리 */
export const buttonRadius = theme.buttonRadius;

/** 상태 막대 글자색 (<StatusBar style={statusBarStyle} />) */
export const statusBarStyle: "light" | "dark" = theme.dark ? "light" : "dark";

/** 위쪽 제목 막대와 화면 바탕 (<Stack screenOptions={screenOptions} />) */
export const screenOptions = {
  headerStyle: { backgroundColor: colors.surface },
  headerTintColor: colors.text,
  contentStyle: { backgroundColor: colors.background },
};
