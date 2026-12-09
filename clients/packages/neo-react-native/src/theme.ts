/**
 * 웹(@neo/ui tokens.css)과 같은 색·모서리 값. React Native 는 CSS 를 읽지 않으므로 값만 맞춘다.
 * theme.test.ts 가 tokens.css 와 같은지 확인한다.
 */
export const colors = {
  primary: "#4f46e5",
  primaryHover: "#6366f1",
  danger: "#dc2626",
  success: "#16a34a",
  warning: "#d97706",
  text: "#18181b",
  muted: "#71717a",
  border: "#d4d4d8",
  surface: "#ffffff",
  background: "#fafafa",
} as const;

/** --neo-radius (0.5rem) */
export const radius = 8;
