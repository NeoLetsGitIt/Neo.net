import type { Plugin } from "vite";

export interface StaticTheme {
  name: string;
  scheme: "light" | "dark";
  colors: Record<string, string>;
  radius: Record<string, number>;
  edgeDepth: number;
  shadow: string;
  fonts: { display: string[]; displayWeight: number; text: string[] };
}

/** 테마 JSON 을 CSS 로 (서버의 /neo/theme.css 와 같은 변수). */
export function themeCss(
  theme: StaticTheme,
  fontFiles?: string[],
  fontUrl?: (file: string) => string,
): string;

/** CSS 의 `@neo-theme;` 를 테마 변수와 글꼴로 바꾸는 Vite 플러그인 (서버 없는 정적 웹용). */
export function neoStaticTheme(options: {
  /** 테마 JSON 경로 (Neo.Core/Theming/Themes/<이름>.json) */
  theme: string;
  /** 글꼴 폴더 (Neo.Web/Theming/Fonts) */
  fonts: string;
  /** 실을 글꼴 이름. 기본은 제목 글꼴 하나 */
  families?: string[];
}): Plugin;
