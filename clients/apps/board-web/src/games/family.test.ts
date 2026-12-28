import { describe, expect, it } from "vitest";
import { type Cell, snap, turned } from "./blocks";
import { readCars } from "./cars";

describe("모퉁이 블록", () => {
  const hook: Cell[] = [
    [0, 0],
    [1, 0],
    [0, 1],
  ];
  const board = Array<number>(25).fill(0);

  it("돌리고 뒤집어도 왼쪽 위에 붙는다", () => {
    expect(turned(hook, 1, false)).toEqual([
      [1, 0],
      [1, 1],
      [0, 0],
    ]);
    expect(turned(hook, 0, true)).toEqual([
      [1, 0],
      [0, 0],
      [1, 1],
    ]);
  });

  it("누른 칸을 덮는 놓을 수 있는 자리를 찾는다", () => {
    const table = { size: 5, board, corners: [24], seat: 0 };
    expect(snap(table, turned(hook, 2, false), 24)).toEqual({ cells: [24, 23, 19], ok: true });
    expect(snap(table, hook, 24).ok).toBe(false);
  });

  it("내 조각과 변이 닿으면 안 된다", () => {
    const near = [...board];
    near[0] = 1;
    const table = { size: 5, board: near, corners: [6], seat: 0 };
    expect(snap(table, [[0, 0]], 6).ok).toBe(true);
    expect(snap(table, [[0, 0]], 1).ok).toBe(false);
  });
});

describe("주차장 탈출", () => {
  it("차마다 밀 수 있는 칸 수를 읽는다", () => {
    const cars = readCars("B..C..B..C..AA.C..D..EEED.....D..FF.");
    expect(cars.length).toBe(6);
    expect(cars[0]).toEqual({ at: 12, length: 2, across: true, back: 0, ahead: 1 });
    expect(cars[5]).toEqual({ at: 33, length: 2, across: true, back: 2, ahead: 1 });
  });
});
