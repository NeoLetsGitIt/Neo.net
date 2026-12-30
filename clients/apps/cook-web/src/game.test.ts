import { expect, test } from "vitest";
import {
  cellCount,
  clear,
  dishes,
  drop,
  foundDishes,
  type Game,
  gifts,
  hint,
  isDish,
  isTool,
  type Kind,
  newGame,
  pull,
  readGame,
} from "./game";

/** 앞에서부터 놓은 판. */
function board(...items: [Kind, number][]): Game {
  const cells: Game["cells"] = Array(cellCount).fill(null);
  items.forEach(([kind, level], i) => {
    cells[i] = { id: i + 1, kind, level };
  });
  return { cells, found: [], served: {}, nextId: items.length + 1 };
}

test("같은 것끼리만 합쳐져 다음 단계가 되고, 다르면 자리를 바꾼다", () => {
  const same = drop(board(["wheat", 1], ["wheat", 1]), 0, 1);
  expect(same.made).toMatchObject({ kind: "wheat", level: 2 });
  expect(same.game.cells[0]).toBeNull();
  const other = drop(board(["wheat", 1], ["rice", 1]), 0, 1);
  expect(other.made).toBeUndefined();
  expect(other.game.cells.slice(0, 2).map((c) => c?.kind)).toEqual(["rice", "wheat"]);
  expect(drop(board(["wheat", 1]), 0, 5).game.cells[5]?.kind).toBe("wheat");
});

test("끝까지 키운 것은 더 합쳐지지 않는다", () => {
  expect(drop(board(["wheat", 6], ["wheat", 6]), 0, 1).made).toBeUndefined();
  expect(drop(board(["sack", 3], ["sack", 3]), 0, 1).made).toBeUndefined();
  expect(hint(board(["wheat", 6], ["wheat", 6]))).toBeNull();
});

test("새 요리는 처음 한 번만 선물을 준다", () => {
  const first = drop(board(["egg", 3], ["egg", 3], ["egg", 3], ["egg", 3]), 0, 1);
  expect(first.isNewDish).toBe(true);
  expect(first.game.cells[first.giftAt ?? -1]).toMatchObject({ kind: gifts[0], level: 1 });
  const again = drop(first.game, 2, 3);
  expect(again.isNewDish).toBe(false);
  expect(again.giftAt).toBeUndefined();
});

test("판이 꽉 차면 꺼낼 수 없지만, 꽉 찬 판에서 새 요리를 만들어도 선물은 놓인다", () => {
  const full = board(
    ["sack", 1],
    ["egg", 3],
    ["egg", 3],
    ...Array.from({ length: cellCount - 3 }, (): [Kind, number] => ["milk", 1]),
  );
  expect(pull(full, 0)).toBeNull();
  const made = drop(full, 1, 2);
  expect(made.giftAt).toBe(1);
  expect(made.game.cells.every(Boolean)).toBe(true);
});

test("도구는 단계가 높을수록 좋은 재료도 준다", () => {
  const levels = (tool: number) =>
    new Set(
      Array.from({ length: 100 }, (_, i) => {
        let call = 0;
        const out = pull(board(["fridge", tool]), 0, () => (call++ ? i / 100 : 0));
        return out?.game.cells[out.to]?.level;
      }),
    );
  expect(levels(1)).toEqual(new Set([1]));
  expect(levels(2)).toEqual(new Set([1, 2]));
  expect(levels(3)).toEqual(new Set([1, 2, 3]));
});

test("요리는 세고 재료는 버리며, 도구는 치우지 않는다", () => {
  const game = board(["egg", 4], ["egg", 1], ["sack", 1]);
  expect(clear(game, 0).served).toEqual({ egg4: 1 });
  expect(clear(game, 1)).toMatchObject({ served: {} });
  expect(clear(game, 1).cells[1]).toBeNull();
  expect(clear(game, 2)).toBe(game);
});

test("저장한 판은 그대로 읽고, 이상한 것은 버린다", () => {
  const game = newGame();
  expect(readGame(JSON.parse(JSON.stringify(game)))).toEqual(game);
  expect(readGame(null)).toBeNull();
  expect(readGame({ ...game, cells: [] })).toBeNull();
  expect(readGame(board(["wheat", 9], ["sack", 1]))).toBeNull();
  expect(readGame(board(["없는것" as Kind, 1], ["sack", 1]))).toBeNull();
  expect(readGame(board(["wheat", 1]))).toBeNull();
});

test("알려 주는 대로 합치고, 막히면 치우기만 해도 요리책을 다 채운다", () => {
  let seed = 7;
  const random = () => {
    seed = (seed * 48271) % 2147483647;
    return seed / 2147483647;
  };
  let game = newGame();
  let pulls = 0;
  let thrown = 0;
  while (foundDishes(game) < dishes.length && pulls < 5000) {
    const pair = hint(game);
    if (pair) {
      game = drop(game, ...pair).game;
      continue;
    }
    const at = game.cells.flatMap((c, i) => (c && isTool(c.kind) ? [i] : []));
    const out = pull(game, at[Math.floor(random() * at.length)] ?? 0, random);
    if (out) {
      game = out.game;
      pulls++;
    } else {
      const spare = game.cells.findIndex((c) => c && (isDish(c) || !isTool(c.kind)));
      if (!isDish(game.cells[spare] as never)) thrown++;
      game = clear(game, spare);
    }
  }
  expect(foundDishes(game)).toBe(dishes.length);
  expect(game.cells.filter((c) => c && isTool(c.kind)).map((c) => c?.level)).toEqual([3, 3, 3]);
  expect(thrown).toBe(0);
  expect(pulls).toBeLessThan(700);
});
