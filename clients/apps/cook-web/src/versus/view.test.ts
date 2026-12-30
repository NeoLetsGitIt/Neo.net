import { expect, test } from "vitest";
import { drop, keyOf } from "../game";
import { clock, type DuelView, madeId, predict } from "./view";

const cells: DuelView["cells"] = Array(49).fill(null);
cells[0] = { id: 1, kind: "wheat", level: 1 };
cells[1] = { id: 2, kind: "wheat", level: 1 };
const view: DuelView = {
  cells,
  rival: [],
  made: 3,
  acked: 4,
  lastPull: 0,
  scores: [0, 0],
  goal: 5,
  orders: [],
  startsAt: 0,
  loseAt: [0, 0],
  lastSeat: -1,
  lastOrder: null,
  ending: null,
};

test("서버의 답이 오기 전에 합친 것을 서버와 같은 번호로 먼저 그리고, 처리된 것은 다시 하지 않는다", () => {
  const merge = { n: 5, apply: (game: ReturnType<typeof predict>) => drop(game, 0, 1).game };
  const game = predict(view, [merge]);
  expect(game.cells[0]).toBeNull();
  expect(game.cells[1]).toEqual({ id: madeId + 3, kind: "wheat", level: 2 });

  const done = { ...view, acked: 5, made: 4, cells: game.cells };
  expect(predict(done, [merge]).cells).toEqual(game.cells);
});

test("대전에서는 새 요리를 만들어도 선물이나 코인이 없다", () => {
  const dish: DuelView["cells"] = Array(49).fill(null);
  dish[0] = { id: 1, kind: "wheat", level: 3 };
  dish[1] = { id: 2, kind: "wheat", level: 3 };
  const { game, isNewDish } = drop(predict({ ...view, cells: dish }, []), 0, 1);
  expect(isNewDish).toBe(false);
  expect(game.cells.map((c) => c && keyOf(c.kind, c.level)).filter(Boolean)).toEqual(["wheat4"]);
  expect([game.coins, game.gifts.length]).toEqual([0, 0]);
});

test("남은 시간은 분과 초로", () => {
  expect([clock(600_000), clock(59_001), clock(-5)]).toEqual(["10:00", "1:00", "0:00"]);
});
