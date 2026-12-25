import { type CSSProperties, type KeyboardEvent, type ReactNode, useEffect, useState } from "react";
import { serverNow } from "./session";

/** 자리마다 다른 색 (말 · 주사위 · 이름표). */
export const seatColors = [
  "#d64545",
  "#2f7ed8",
  "#e0a100",
  "#2e9e5b",
  "#8e55c9",
  "#e06b1f",
  "#159a9c",
  "#c2417c",
  "#6b7a2f",
  "#5b6472",
];
export const seatColor = (seat: number) => seatColors[seat % seatColors.length] as string;

export function Btn(props: {
  onClick?: () => void;
  children: ReactNode;
  kind?: "main" | "plain" | "danger";
  disabled?: boolean;
  submit?: boolean;
  className?: string;
  label?: string;
}) {
  return (
    <button
      type={props.submit ? "submit" : "button"}
      className={`btn ${props.kind ?? "main"} ${props.className ?? ""}`}
      disabled={props.disabled}
      onClick={props.onClick}
      aria-label={props.label}
    >
      {props.children}
    </button>
  );
}

/** 버튼이 아닌 요소(SVG 조각 등)를 누를 수 있게: 마우스 · 터치 · 키보드. */
export function press(onPress: (() => void) | null | undefined, label?: string) {
  if (!onPress) return {};
  return {
    role: "button",
    tabIndex: 0,
    "aria-label": label,
    onClick: onPress,
    onKeyDown: (e: KeyboardEvent) => {
      if (e.key !== "Enter" && e.key !== " ") return;
      e.preventDefault();
      e.stopPropagation();
      onPress();
    },
    style: { cursor: "pointer" } as CSSProperties,
  };
}

export function Modal(props: { title: string; onClose?: () => void; children: ReactNode }) {
  return (
    <div className="backdrop">
      <div className="modal" role="dialog" aria-modal="true" aria-label={props.title}>
        <header>
          <h2>{props.title}</h2>
          {props.onClose && (
            <Btn kind="plain" onClick={props.onClose} label="닫기">
              ✕
            </Btn>
          )}
        </header>
        {props.children}
      </div>
    </div>
  );
}

/** 남은 시간 (초). */
export function Countdown({ deadline }: { deadline: number | null }) {
  const [, tick] = useState(0);
  useEffect(() => {
    if (!deadline) return;
    const timer = setInterval(() => tick((n) => n + 1), 250);
    return () => clearInterval(timer);
  }, [deadline]);
  if (!deadline) return null;
  const left = Math.max(0, Math.ceil((deadline - serverNow()) / 1000));
  return <span className={`countdown ${left <= 5 ? "hurry" : ""}`}>{left}초</span>;
}

/** 화면 주사율로 다시 그린다 — 실시간 게임의 움직임. */
export function useFrame(active: boolean): number {
  const [now, setNow] = useState(serverNow);
  useEffect(() => {
    if (!active) return;
    let id = 0;
    const loop = () => {
      setNow(serverNow());
      id = requestAnimationFrame(loop);
    };
    id = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(id);
  }, [active]);
  return now;
}

/** 폰 · 태블릿에는 스페이스바 안내를 하지 않는다. */
export const hasKeyboard = !window.matchMedia("(pointer: coarse)").matches;

/** 스페이스바로 하는 행동 (입력칸 · 버튼에 초점이 있을 때는 빼고). */
export function useSpace(action: () => void, enabled: boolean) {
  useEffect(() => {
    if (!enabled) return;
    const onKey = (e: globalThis.KeyboardEvent) => {
      if (e.code !== "Space" || e.repeat) return;
      if (e.target instanceof HTMLInputElement) return;
      e.preventDefault();
      action();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [action, enabled]);
}

const pips: Record<number, [number, number][]> = {
  1: [[50, 50]],
  2: [
    [28, 28],
    [72, 72],
  ],
  3: [
    [26, 26],
    [50, 50],
    [74, 74],
  ],
  4: [
    [28, 28],
    [72, 28],
    [28, 72],
    [72, 72],
  ],
  5: [
    [27, 27],
    [73, 27],
    [50, 50],
    [27, 73],
    [73, 73],
  ],
  6: [
    [28, 24],
    [72, 24],
    [28, 50],
    [72, 50],
    [28, 76],
    [72, 76],
  ],
};

export function Die({
  value,
  color = "#fff",
  size = 40,
}: {
  value: number;
  color?: string;
  size?: number;
}) {
  return (
    <svg
      className="die"
      viewBox="0 0 100 100"
      width={size}
      height={size}
      role="img"
      aria-label={`주사위 ${value}`}
    >
      <rect
        x="4"
        y="4"
        width="92"
        height="92"
        rx="20"
        fill={color}
        stroke="#0003"
        strokeWidth="4"
      />
      {(pips[value] ?? []).map(([x, y]) => (
        <circle
          key={`${x}-${y}`}
          cx={x}
          cy={y}
          r="9.5"
          fill={color === "#fff" ? "#1f2a2e" : "#fff"}
        />
      ))}
    </svg>
  );
}
