import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, test, vi } from "vitest";
import { savedValue, useCellDrag } from "./index";

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
});

function Row({ onDrop, onTap }: { onDrop(a: number, b: number): void; onTap(at: number): void }) {
  const drag = useCellDrag({ canDrag: (cell) => cell !== 2, onDrop });
  return (
    <div onPointerDown={drag.onPointerDown}>
      {[0, 1, 2].map((cell) => (
        <button key={cell} type="button" data-cell={cell} onClick={() => onTap(cell)}>
          <span data-drag>{`${cell}번`}</span>
        </button>
      ))}
      <output>{`${drag.from}→${drag.over}`}</output>
    </div>
  );
}

function setup() {
  const onDrop = vi.fn();
  const onTap = vi.fn();
  render(<Row onDrop={onDrop} onTap={onTap} />);
  const under = (name: string) => {
    document.elementFromPoint = () => screen.getByText(name);
  };
  return { onDrop, onTap, under };
}
const pointer = { pointerId: 1, button: 0 };

test("끌어서 다른 칸에 놓으면 알리고, 이어지는 클릭은 막는다", () => {
  const { onDrop, onTap, under } = setup();
  const item = screen.getByText("0번");
  under("1번");
  fireEvent.pointerDown(item, { ...pointer, clientX: 0, clientY: 0 });
  fireEvent.pointerMove(window, { ...pointer, clientX: 50, clientY: 0 });
  expect(screen.getByRole("status").textContent).toBe("0→1");
  fireEvent.pointerUp(window, pointer);
  fireEvent.click(item);
  expect(onDrop).toHaveBeenCalledExactlyOnceWith(0, 1);
  expect(onTap).not.toHaveBeenCalled();
  expect(screen.getByRole("status").textContent).toBe("null→null");
});

test("조금 흔들린 것은 누른 것이고, 끌 수 없는 칸은 끌리지 않는다", () => {
  const { onDrop, onTap, under } = setup();
  under("1번");
  fireEvent.pointerDown(screen.getByText("0번"), { ...pointer, clientX: 0, clientY: 0 });
  fireEvent.pointerMove(window, { ...pointer, clientX: 3, clientY: 2 });
  fireEvent.pointerUp(window, pointer);
  fireEvent.click(screen.getByText("0번"));
  expect(onTap).toHaveBeenCalledWith(0);
  fireEvent.pointerDown(screen.getByText("2번"), { ...pointer, clientX: 0, clientY: 0 });
  fireEvent.pointerMove(window, { ...pointer, clientX: 80, clientY: 0 });
  fireEvent.pointerUp(window, pointer);
  expect(onDrop).not.toHaveBeenCalled();
});

test("저장한 값이 깨졌거나 저장소가 막혀도 던지지 않는다", () => {
  const saved = savedValue("t", (raw) => (typeof raw === "number" ? raw : null));
  saved.save(3);
  expect(saved.load()).toBe(3);
  localStorage.setItem("t", "{깨짐");
  expect(saved.load()).toBeNull();
  localStorage.setItem("t", '"글자"');
  expect(saved.load()).toBeNull();
  vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
    throw new Error("가득 참");
  });
  expect(() => saved.save(4)).not.toThrow();
});
