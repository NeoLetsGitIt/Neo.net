import { describe, expect, it } from "vitest";
import { anchor, tiles } from "./castleTiles";
import { arrange } from "./rummy";

describe("타일 그림 자료", () => {
  it("모든 특징에 서로 떨어진 말 자리가 있다", () => {
    for (const [id, t] of Object.entries(tiles)) {
      const count = t.cities.length + t.roads.length + t.fields.length + (t.monastery ? 1 : 0);
      const points = Array.from({ length: count }, (_, f) => anchor(id, f, 0));
      points.forEach(([x, y], i) => {
        for (const [a, b] of points.slice(i + 1))
          expect(Math.hypot(a - x, b - y), `${id} ${i}`).toBeGreaterThan(15);
      });
    }
  });

  it("돌리면 자리도 시계 방향으로 돈다", () => {
    expect(anchor("E", 0, 0)).toEqual([50, 12]);
    expect(anchor("E", 0, 1)).toEqual([88, 50]);
    expect(anchor("E", 0, 2)).toEqual([50, 88]);
  });
});

describe("숫자 타일 세트 (서버 규칙과 같은 경우들)", () => {
  const tile = (color: number, number: number, copy = 0) => color * 26 + copy * 13 + number - 1;

  it("그룹 · 런 · 조커", () => {
    expect(arrange([tile(0, 7), tile(1, 7), tile(2, 7)])?.value).toBe(21);
    expect(arrange([tile(0, 7), tile(0, 7, 1), tile(2, 7)])).toBeNull();
    expect(arrange([tile(0, 6), 104, tile(0, 4)])).toEqual({
      tiles: [tile(0, 4), 104, tile(0, 6)],
      value: 15,
    });
    expect(arrange([tile(0, 12), tile(0, 13), 105])?.value).toBe(36);
    expect(arrange([tile(0, 12), tile(0, 13), tile(0, 1)])).toBeNull();
  });
});
