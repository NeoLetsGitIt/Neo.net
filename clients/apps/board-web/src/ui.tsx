import { type CSSProperties, type KeyboardEvent, type ReactNode, useEffect, useState } from "react";
import { animals, drawings, type Mood, paint } from "./art";
import { serverNow } from "./session";
import { t } from "./text";

/** 자리마다 다른 색 (말 · 주사위 · 이름표). */
export const seatColors = [
  "#f2495c",
  "#3d87f0",
  "#f0a000",
  "#2fa862",
  "#9a62e6",
  "#f57a28",
  "#1ea3a8",
  "#e34f91",
  "#8a9a26",
  "#6f7a96",
];
export const seatColor = (seat: number) => seatColors[seat % seatColors.length] as string;

/** art.ts 의 그림 하나. 다른 SVG 안에 넣을 때는 x · y 도 준다. */
export function Art(props: {
  id: string;
  color?: string;
  size?: number | string;
  x?: number;
  y?: number;
  className?: string;
  label?: string;
}) {
  const drawing = drawings[props.id];
  if (!drawing) return null;
  return (
    <svg
      viewBox={drawing.box}
      width={props.size}
      height={props.size}
      x={props.x}
      y={props.y}
      className={`art ${props.className ?? ""}`}
      aria-hidden={props.label ? undefined : true}
      role={props.label ? "img" : undefined}
      aria-label={props.label}
      // biome-ignore lint/security/noDangerouslySetInnerHtml: 앱 안에 적힌 그림이지 사용자가 넣은 글이 아니다
      dangerouslySetInnerHTML={{ __html: paint(drawing.body, props.color) }}
    />
  );
}

/** 자리마다 정해진 동물 얼굴. */
export function Avatar({ seat, mood = "idle" }: { seat: number; mood?: Mood }) {
  return (
    <span className="avatar" style={{ "--seat": seatColor(seat) } as CSSProperties}>
      <Art id={`${animals[seat % animals.length]}-${mood}`} />
    </span>
  );
}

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
            <Btn kind="plain" onClick={props.onClose} label={t("ui.close")}>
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
  if (left > 120) return null; // 넉넉한 시간은 재촉하지 않는다
  return <span className={`countdown ${left <= 5 ? "hurry" : ""}`}>{t("ui.seconds", left)}</span>;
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

export function Die({ value, color, size = 40 }: { value: number; color?: string; size?: number }) {
  return (
    <Art
      id={`die-${value}${color ? "" : "-white"}`}
      color={color}
      size={size}
      className="die"
      label={t("ui.dice", value)}
    />
  );
}
