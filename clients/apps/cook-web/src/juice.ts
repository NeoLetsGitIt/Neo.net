/** 손맛: 판 밖을 가로질러 나는 그림과 진동. 움직임을 줄인 기기에서는 아무것도 하지 않는다. */
import { sounds } from "./sound";

const calm = matchMedia("(prefers-reduced-motion: reduce)");

const middle = (element: Element) => {
  const { left, top, width, height } = element.getBoundingClientRect();
  return { x: left + width / 2, y: top + height / 2, size: Math.min(width, height) };
};

/** `make` 가 만든 것 `count` 개를 `from` 에서 `to` 로 날린다. */
export function fly(from: Element | null, to: Element | null, make: () => HTMLElement, count = 1) {
  if (calm.matches || !from || !to) return;
  const a = middle(from);
  const b = middle(to);
  for (let i = 0; i < count; i++) {
    const element = make();
    element.classList.add("flying");
    document.body.append(element);
    const spread = count > 1 ? 34 : 0;
    const x = a.x + (Math.random() - 0.5) * spread * 2;
    const y = a.y + (Math.random() - 0.5) * spread;
    const at = (px: number, py: number, scale: number) =>
      `translate(${px}px, ${py}px) translate(-50%, -50%) scale(${scale})`;
    element.animate(
      [
        { transform: at(a.x, a.y, 0.6) },
        { transform: at(x, y - 24, 1.15), offset: 0.3 },
        { transform: at(b.x, b.y, 0.6) },
      ],
      { duration: 520, delay: i * 45, easing: "ease-in-out", fill: "both" },
    ).onfinish = () => element.remove();
  }
}

export function coin() {
  const element = document.createElement("i");
  element.className = "coin";
  return element;
}

/** 소리를 끈 사람에게는 진동도 하지 않는다. */
export function buzz(pattern: number | number[]) {
  if (!sounds.isMuted() && navigator.userActivation?.hasBeenActive) navigator.vibrate?.(pattern);
}
