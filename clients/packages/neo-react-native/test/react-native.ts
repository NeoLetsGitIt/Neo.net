// 테스트용 React Native 대역: 같은 이름의 컴포넌트를 DOM 요소로 그린다 (vitest.config.ts 의 alias).
import { createElement, type ReactNode } from "react";

type Props = Record<string, unknown> & { children?: ReactNode };

const a11y = (p: Props) => ({
  role: p.accessibilityRole === "alert" ? "alert" : (p.accessibilityRole as string | undefined),
  "aria-label": p.accessibilityLabel as string | undefined,
});

export const Platform = { OS: "ios" as string, select: <T>(o: Record<string, T>) => o.ios };
export const StyleSheet = {
  create: <T>(styles: T) => styles,
  hairlineWidth: 1,
};
export const View = (p: Props) => createElement("div", a11y(p), p.children);
export const Text = (p: Props) => createElement("span", a11y(p), p.children);
export const ActivityIndicator = () => createElement("progress");
export const TextInput = (p: Props) =>
  createElement("input", {
    "aria-label": p.accessibilityLabel as string | undefined,
    value: p.value as string | undefined,
    onChange: (e: { target: { value: string } }) =>
      (p.onChangeText as ((v: string) => void) | undefined)?.(e.target.value),
  });
export const Pressable = (p: Props) =>
  createElement(
    "button",
    {
      ...a11y(p),
      type: "button",
      role: undefined,
      disabled: p.disabled as boolean | undefined,
      onClick: p.onPress as (() => void) | undefined,
    },
    p.children,
  );
export type TextInputProps = Props;
