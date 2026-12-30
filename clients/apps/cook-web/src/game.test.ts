import { expect, test } from "vitest";
import {
  arrange,
  boostPrices,
  buyBoost,
  buyRow,
  canMerge,
  chainNames,
  clear,
  columns,
  dishes,
  drop,
  foodOf,
  foundDishes,
  fulfil,
  type Game,
  giftAt,
  guests,
  hint,
  isDish,
  isMix,
  isTool,
  type Kind,
  keyOf,
  layoutOf,
  levelOf,
  levelReward,
  mixFor,
  newDishCoins,
  newGame,
  priceOf,
  pull,
  readFirstGame,
  readGame,
  ready,
  rewardOf,
  rowPrices,
  rowsOf,
  settle,
  skip,
  sorted,
  startRows,
  type Tool,
  toolNames,
  tools,
  topLevel,
} from "./game";
import { guestDrawings } from "./guests";
import { icons, movingIcons } from "./icons";
import { mixes } from "./mixes";

const cellCount = startRows * columns;

/** 앞에서부터 놓은 판. */
function board(...items: [Kind, number][]): Game {
  const cells: Game["cells"] = Array(cellCount).fill(null);
  items.forEach(([kind, level], i) => {
    cells[i] = { id: i + 1, kind, level };
  });
  return { ...newGame(), cells, orders: [], nextId: 1000 };
}
function dice(seed: number) {
  let n = seed;
  return () => {
    n = (n * 48271) % 2147483647;
    return n / 2147483647;
  };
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

test("섞이는 두 재료는 어느 쪽에서 끌어도 섞은 요리가 되고, 섞은 요리는 더 자라지 않는다", () => {
  const game = board(["wheat", 2], ["egg", 3]);
  expect(drop(game, 0, 1).made).toMatchObject({ kind: "pancake", level: 1 });
  expect(drop(game, 1, 0).made).toMatchObject({ kind: "pancake", level: 1 });
  const two = board(["pancake", 1], ["pancake", 1]);
  expect(drop(two, 0, 1).made).toBeUndefined();
  expect(hint(two)).toBeNull();
});

test("정리하면 도구, 갈래마다 단계 차례, 섞은 요리로 놓이고 합쳐지지는 않으며, 되돌릴 수 있다", () => {
  const messy = board(
    ["pancake", 1],
    ["egg", 2],
    ["wheat", 4],
    ["sack", 1],
    ["egg", 1],
    ["wheat", 1],
    ["fridge", 1],
    ["egg", 2],
    ["sack", 3],
  );
  const tidy = arrange(messy, sorted(messy));
  expect(tidy.cells.flatMap((c) => (c ? [keyOf(c.kind, c.level)] : []))).toEqual(
    "sack3 sack1 fridge1 wheat1 wheat4 egg1 egg2 egg2 pancake1".split(" "),
  );
  expect(tidy.cells.slice(9).every((c) => c === null)).toBe(true);
  expect(tidy.cells).toHaveLength(messy.cells.length);
  expect(arrange(tidy, sorted(tidy))).toEqual(tidy);
  expect(arrange(tidy, layoutOf(messy))).toEqual(messy);
});

test("자리를 받지 못한 것은 사라지지 않고, 없는 번호와 겹친 번호는 무시한다", () => {
  const game = board(["egg", 1], ["egg", 2], ["egg", 3]);
  const [a, b, c] = layoutOf(game) as [number, number, number];
  expect(layoutOf(arrange(game, [0, c, c, 999])).slice(0, 4)).toEqual([a, c, b, 0]);
});

test("끝까지 키운 것은 더 합쳐지지 않는다", () => {
  expect(drop(board(["wheat", 6], ["wheat", 6]), 0, 1).made).toBeUndefined();
  expect(drop(board(["sack", 3], ["sack", 3]), 0, 1).made).toBeUndefined();
  expect(hint(board(["wheat", 6], ["wheat", 6]))).toBeNull();
});

test("요리는 84가지이고, 섞는 짝은 겹치지 않으며 실제로 있는 재료다", () => {
  expect(dishes).toHaveLength(84);
  const pairs = Object.values(mixes).map(({ of }) => [...of].sort().join("+"));
  expect(new Set(pairs).size).toBe(pairs.length);
  for (const { of } of Object.values(mixes)) {
    const [a, b] = of.map(foodOf);
    expect(a?.kind).not.toBe(b?.kind);
    for (const food of [a, b]) {
      expect(chainNames).toContain(food?.kind);
      expect(food?.level).toBeLessThanOrEqual(topLevel);
    }
  }
});

test("모든 재료, 요리, 도구, 손님에 그림이 있고 남는 그림은 없다", () => {
  const names = [
    ...chainNames.flatMap((kind) => [1, 2, 3, 4, 5, 6].map((level) => keyOf(kind, level))),
    ...Object.keys(mixes).map((kind) => `${kind}1`),
    ...toolNames.flatMap((kind) => [1, 2, 3].map((level) => keyOf(kind, level))),
  ];
  const { coin, ...foods } = icons;
  expect(coin).toBeTruthy();
  expect(Object.keys(foods).sort()).toEqual(names.sort());
  expect(Object.keys(movingIcons).sort()).toEqual(dishes.map((d) => keyOf(d.kind, d.level)).sort());
  expect(guestDrawings).toHaveLength(guests.length);
});

test("새 요리는 처음 한 번만 선물을 준다", () => {
  const first = drop(board(["egg", 3], ["egg", 3], ["egg", 3], ["egg", 3]), 0, 1);
  expect(first).toMatchObject({ isNewDish: true, gift: giftAt[1] });
  expect(first.game.cells.some((c) => c?.kind === giftAt[1])).toBe(true);
  expect(first.game).toMatchObject({ coins: newDishCoins, xp: 8 });
  const again = drop(first.game, 2, 3);
  expect(again.game.coins).toBe(newDishCoins);
  expect(again.isNewDish).toBe(false);
  expect(again.gift).toBeUndefined();
});

test("판이 꽉 차면 꺼낼 수 없고, 못 놓은 선물은 자리가 날 때까지 기다린다", () => {
  const full = board(
    ["sack", 1],
    ...Array.from({ length: cellCount - 1 }, (): [Kind, number] => ["milk", 1]),
  );
  expect(pull(full, 0)).toBeNull();
  const waiting = settle({ ...full, gifts: ["fridge", "cooler"] });
  expect(waiting.gifts).toEqual(["fridge", "cooler"]);
  const one = settle(clear(waiting, 5));
  expect(one.cells[5]).toMatchObject({ kind: "fridge", level: 1 });
  expect(one.gifts).toEqual(["cooler"]);
});

test("도구는 단계가 높을수록 좋은 재료를 주고, 강화하면 가끔 두 개를 준다", () => {
  const random = dice(3);
  const pulls = (level: number, boost: number) =>
    Array.from({ length: 300 }, () => {
      const game = board(["fridge", level]);
      const out = pull({ ...game, boosts: { ...game.boosts, fridge: boost } }, 0, random);
      return out?.to.map((at) => out.game.cells[at]?.level) ?? [];
    });
  expect(new Set(pulls(1, 0).flat())).toEqual(new Set([1]));
  expect(new Set(pulls(2, 0).flat())).toEqual(new Set([1, 2]));
  expect(new Set(pulls(3, 0).flat())).toEqual(new Set([1, 2, 3]));
  expect(pulls(1, 0).every((got) => got.length === 1)).toBe(true);
  const twice = pulls(1, 3).filter((got) => got.length === 2).length;
  expect(twice).toBeGreaterThan(90);
  expect(twice).toBeLessThan(180);
});

test("요리는 팔아 코인이 되고 재료는 버리며, 도구는 치우지 않는다", () => {
  const game = board(["egg", 4], ["egg", 1], ["sack", 1]);
  const sold = clear(game, 0);
  expect(sold).toMatchObject({ served: { egg4: 1 }, coins: priceOf({ kind: "egg", level: 4 }) });
  expect(clear(game, 1)).toMatchObject({ served: {}, coins: 0, xp: 0 });
  expect(clear(game, 1).cells[1]).toBeNull();
  expect(clear(game, 2)).toBe(game);
});

test("주문한 요리가 다 있어야 낼 수 있고, 내면 코인을 받고 그 자리에 새 손님이 앉는다", () => {
  const order = { id: 7, guest: 1, wants: ["egg4", "egg4"] };
  const other = { id: 8, guest: 2, wants: ["wheat4"] };
  const one = { ...board(["egg", 4], ["sack", 1]), orders: [order, other] };
  expect(ready(one, order)).toBeNull();
  expect(fulfil(one, 7)).toBe(one);
  const two = { ...board(["egg", 4], ["sack", 1], ["egg", 4]), orders: [order, other] };
  expect(ready(two, order)).toEqual([0, 2]);
  const after = fulfil(two, 7, dice(5));
  expect(after.cells.filter(Boolean)).toHaveLength(1);
  expect(after.coins).toBe(rewardOf(order));
  expect(after.served).toEqual({ egg4: 2 });
  expect(after.orders).toHaveLength(2);
  expect(after.orders[1]).toBe(other);
  expect(after.orders[0]?.id).not.toBe(7);
  expect(rewardOf(order)).toBeGreaterThan(2 * priceOf({ kind: "egg", level: 4 }));
});

test("손님은 지금 가진 도구로 만들 수 있는 것만 시킨다", () => {
  let game = newGame(dice(1));
  for (let i = 0; i < 200; i++) game = skip(game, game.orders[0]?.id ?? 0, dice(i + 2));
  for (const key of game.orders.flatMap((o) => o.wants)) {
    expect(["wheat", "rice"]).toContain(foodOf(key).kind);
  }
});

test("코인으로 판을 넓히고 도구를 강화한다. 모자라거나 레벨이 낮으면 그대로다", () => {
  const poor = board(["sack", 1]);
  expect(buyRow(poor)).toBe(poor);
  expect(buyBoost(poor, "sack")).toBe(poor);
  const [row] = rowPrices;
  const rich = { ...poor, coins: 5000 };
  expect(buyRow(rich)).toBe(rich);
  let game: Game = { ...rich, xp: 100000 };
  game = buyRow(game);
  expect(rowsOf(game)).toBe(startRows + 1);
  expect(game.coins).toBe(5000 - (row?.coins ?? 0));
  game = buyRow(buyRow(game));
  expect(rowsOf(game)).toBe(startRows + rowPrices.length);
  for (let i = 0; i < 9; i++) game = buyBoost({ ...game, coins: 5000 }, "sack");
  expect(game.boosts.sack).toBe(boostPrices.length);
});

test("레벨이 오르면 코인을 더 받는다", () => {
  expect(levelOf(0)).toEqual({ level: 1, left: 0, need: 40 });
  expect(levelOf(40)).toEqual({ level: 2, left: 0, need: 80 });
  const sold = clear({ ...board(["egg", 4]), xp: 39 }, 0);
  expect(sold.coins).toBe(priceOf({ kind: "egg", level: 4 }) + levelReward(2));
});

test("저장한 판은 그대로 읽고, 이상한 것은 버린다", () => {
  const game = newGame();
  expect(readGame(JSON.parse(JSON.stringify(game)))).toEqual(game);
  expect(readGame(null)).toBeNull();
  expect(readGame({ ...game, cells: [] })).toBeNull();
  expect(readGame(board(["wheat", 9], ["sack", 1]))).toBeNull();
  expect(readGame(board(["pancake", 2], ["sack", 1]))).toBeNull();
  expect(readGame(board(["없는것" as Kind, 1], ["sack", 1]))).toBeNull();
  expect(readGame(board(["toString" as Kind, 1], ["sack", 1]))).toBeNull();
  expect(readGame(board(["wheat", 1]))).toBeNull();
  const odd = { ...game, coins: -5, orders: [{ id: 1, guest: 99, wants: ["x"] }], gifts: ["x"] };
  expect(readGame(odd)).toMatchObject({ coins: 0, gifts: [] });
  expect(readGame(odd)?.orders).toHaveLength(2);
});

test("카페가 생기기 전의 저장은 그대로 이어지고, 지나간 카페 도구를 한 번만 받는다", () => {
  const old = board(["sack", 3], ["cooler", 3], ["egg", 5]);
  const known = [...chainNames.slice(0, 8).flatMap((kind) => [4, 5, 6].map((l) => keyOf(kind, l)))];
  const { barista: _, blender: __, ...boosts } = { ...old.boosts, sack: 2 };
  const saved = { ...old, boosts, found: [...known, "pancake1", "waffle1", "burger1"], coins: 77 };
  const game = readGame(JSON.parse(JSON.stringify(saved)));
  expect(game).toMatchObject({ cells: old.cells, found: saved.found, coins: 77, boosts });
  expect(game?.boosts.barista).toBe(0);
  expect(game?.gifts).toEqual(["barista", "barista", "blender"]);
  const placed = settle(game as Game);
  expect(placed.gifts).toEqual([]);
  expect(readGame(JSON.parse(JSON.stringify(placed)))).toEqual(placed);
});

test("첫 판의 저장은 판과 요리책이 그대로 이어지고, 만든 만큼 코인과 얼음 상자를 받는다", () => {
  const cells = board(["sack", 3], ["egg", 5], ["milk", 2]).cells;
  const found = chainNames
    .slice(0, 6)
    .flatMap((kind) => [1, 2, 3, 4, 5, 6].map((level) => keyOf(kind, level)));
  const old = { cells, found, served: { egg4: 3 }, nextId: 1000 };
  const game = readFirstGame(JSON.parse(JSON.stringify(old)));
  expect(game).toMatchObject({ cells, found, served: { egg4: 3 }, coins: 360 });
  expect(game?.gifts).toEqual(["cooler", "cooler", "cooler"]);
  expect(game?.orders.length).toBeGreaterThanOrEqual(2);
  const start = { ...old, cells: board(["sack", 1]).cells, found: [], served: {} };
  expect(readFirstGame(start)).toMatchObject({ coins: 0, xp: 0, gifts: [] });
  expect(readFirstGame(null)).toBeNull();
});

/** 아직 못 본 요리에 드는 재료가 나오는 도구. */
function usefulTools(game: Game) {
  const chains = new Set(
    dishes
      .filter((d) => !game.found.includes(keyOf(d.kind, d.level)))
      .flatMap((d) => (isMix(d.kind) ? mixes[d.kind].of.map((key) => foodOf(key).kind) : [d.kind])),
  );
  return toolNames.filter((tool) => tools[tool].gives.some((chain) => chains.has(chain)));
}

/** 사람처럼 한다: 주문을 내고, 알려 주는 대로 합치고, 못 본 요리를 섞고, 사고, 막히면 치운다. */
function play(seed: number, most = 6000) {
  const random = dice(seed);
  let game = newGame(random);
  let pulls = 0;
  let thrown = 0;
  let orders = 0;
  while (foundDishes(game) < dishes.length && pulls < most) {
    const done = game.orders.find((o) => ready(game, o));
    if (done) {
      game = settle(fulfil(game, done.id, random));
      orders++;
      continue;
    }
    game = buyRow(game);
    for (const tool of toolNames) {
      if (game.cells.some((c) => c?.kind === tool)) game = buyBoost(game, tool);
    }
    const pair = newMix(game) ?? hint(game);
    if (pair) {
      game = settle(drop(game, ...pair).game);
      continue;
    }
    const every = game.cells.flatMap((c, i) => (c && isTool(c.kind) ? [i] : []));
    // 넷에 셋은 못 본 요리에 필요한 도구를 고른다
    const useful = usefulTools(game);
    const some = every.filter((i) => useful.includes(game.cells[i]?.kind as Tool));
    const at = some.length > 0 && random() < 0.75 ? some : every;
    const out = pull(game, at[Math.floor(random() * at.length)] ?? 0, random);
    if (out) {
      game = out.game;
      pulls++;
      continue;
    }
    const wanted = new Set(game.orders.flatMap((o) => o.wants));
    let spare = game.cells.findIndex((c) => c && isDish(c) && !wanted.has(keyOf(c.kind, c.level)));
    if (spare < 0) spare = game.cells.findIndex((c) => c && isDish(c));
    if (spare < 0) {
      spare = game.cells.findIndex((c) => c && !isTool(c.kind));
      thrown++;
    }
    game = settle(clear(game, spare));
  }
  return { game, pulls, thrown, orders };
}
function newMix(game: Game): [number, number] | null {
  for (const [a, x] of game.cells.entries()) {
    for (const [b, y] of game.cells.entries()) {
      const mix = a < b && mixFor(x, y);
      if (mix && !game.found.includes(`${mix}1`)) return [a, b];
    }
  }
  return null;
}

// 씨앗마다 따로: 한 테스트에 모으면 느린 CI 에서 제한 시간 5초를 넘는다
test.each([7, 21, 99, 1234, 5150])(
  "처음부터 해도 막히지 않고 요리 84가지를 다 채운다 (%i)",
  (seed) => {
    const { game, thrown, ...counts } = play(seed);
    expect(foundDishes(game)).toBe(dishes.length);
    // 도구는 종류마다 최고 단계 하나로 모인다
    const left = game.cells.flatMap((c) => (c && isTool(c.kind) ? [c] : []));
    expect(left.some((a) => left.some((b) => canMerge(a, b)))).toBe(false);
    expect(thrown).toBeLessThan(10);
    if (process.env.SHOW) {
      console.log({
        ...counts,
        thrown,
        coins: game.coins,
        level: levelOf(game.xp).level,
        rows: rowsOf(game),
        boosts: Object.values(game.boosts).join(),
      });
    }
  },
);
