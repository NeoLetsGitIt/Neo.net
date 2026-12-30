import { type PointerEvent as ReactPointerEvent, useEffect, useRef, useState } from "react";

export interface CellDragOptions {
  /** 그 칸에 끌 것이 있는가. */
  canDrag(cell: number): boolean;
  onDrop(from: number, to: number): void;
}

export interface CellDrag {
  /** 끌고 있는 칸과, 지금 그 위에 있는 다른 칸. */
  from: number | null;
  over: number | null;
  /** 판에 단다. 칸은 `data-cell={번호}`, 그 안에서 손가락을 따라갈 것은 `data-drag`. */
  onPointerDown(event: ReactPointerEvent): void;
}

/** 이만큼 움직이기 전에는 누른 것으로 본다 (px). */
const slop = 7;

/**
 * 칸에서 칸으로 끌어 놓기 (마우스 · 손가락 공용). 조금만 움직였으면 끌기가 아니라 보통 클릭이다 —
 * 칸을 button 으로 만들고 onClick 을 달면 키보드로도 된다. 끌고 난 뒤의 클릭은 막는다.
 * 칸에는 CSS `touch-action: none` 이 있어야 폰에서 화면이 함께 밀리지 않는다.
 */
export function useCellDrag(options: CellDragOptions): CellDrag {
  const latest = useRef(options);
  latest.current = options;
  const [at, setAt] = useState<{ from: number; over: number | null } | null>(null);
  const stop = useRef<(() => void) | null>(null);
  useEffect(() => () => stop.current?.(), []);

  function onPointerDown(event: ReactPointerEvent) {
    if (stop.current || event.button !== 0) return;
    const start = cellAt(event.target as Element);
    if (!start || !latest.current.canDrag(start.cell)) return;
    const { pointerId, clientX, clientY } = event;
    const item = start.element.querySelector<HTMLElement>("[data-drag]");
    let dragging = false;
    let over: number | null = null;

    const move = (e: PointerEvent) => {
      if (e.pointerId !== pointerId) return;
      const x = e.clientX - clientX;
      const y = e.clientY - clientY;
      if (!dragging && Math.hypot(x, y) < slop) return;
      if (item) {
        item.style.translate = `${x}px ${y}px`;
        item.style.pointerEvents = "none";
      }
      const hit = cellAt(document.elementFromPoint(e.clientX, e.clientY))?.cell ?? null;
      const next = hit === start.cell ? null : hit;
      if (!dragging || next !== over) setAt({ from: start.cell, over: next });
      dragging = true;
      over = next;
    };
    const end = () => {
      removeEventListener("pointermove", move);
      removeEventListener("pointerup", up);
      removeEventListener("pointercancel", cancel);
      if (item) {
        item.style.translate = "";
        item.style.pointerEvents = "";
      }
      stop.current = null;
      setAt(null);
    };
    const up = (e: PointerEvent) => {
      if (e.pointerId !== pointerId) return;
      end();
      if (!dragging) return;
      const block = (click: Event) => {
        click.stopPropagation();
        click.preventDefault();
      };
      addEventListener("click", block, { capture: true, once: true });
      setTimeout(() => removeEventListener("click", block, { capture: true }));
      if (over !== null) latest.current.onDrop(start.cell, over);
    };
    const cancel = (e: PointerEvent) => {
      if (e.pointerId === pointerId) end();
    };
    addEventListener("pointermove", move);
    addEventListener("pointerup", up);
    addEventListener("pointercancel", cancel);
    stop.current = end;
  }

  return { from: at?.from ?? null, over: at?.over ?? null, onPointerDown };
}

function cellAt(target: Element | null) {
  const element = target?.closest<HTMLElement>("[data-cell]");
  return element ? { element, cell: Number(element.dataset.cell) } : null;
}
