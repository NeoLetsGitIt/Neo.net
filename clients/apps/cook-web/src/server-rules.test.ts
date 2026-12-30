/**
 * 대전은 서버(samples/Board/Neo.Board.Games/CookDuel.cs)가 판정한다. 재료 · 섞는 법은 여기서 만든 cook.json 을 서버가 읽고,
 * 꺼내 놓기 · 합치기가 두 언어에서 같은지는 cook-moves.json 을 C# 테스트가 다시 두어 확인한다.
 * 규칙을 바꿨으면 `npx vitest run -u` 로 두 파일을 새로 만든다.
 */
import { expect, test } from "vitest";
import {
  arrange,
  type Chain,
  chainNames,
  columns,
  dishes,
  drop,
  type Game,
  guests,
  type Item,
  isTool,
  keyOf,
  layoutOf,
  newGame,
  pull,
  sorted,
  startRows,
  toolNames,
  tools,
  topLevel,
  worth,
} from "./game";
import { type MixId, mixes } from "./mixes";

const repo = "../../../..";
const json = (value: unknown) => `${JSON.stringify(value, null, 1)}\n`;

test("서버가 읽는 재료와 섞는 법이 화면의 규칙과 같다", async () => {
  const rules = {
    columns,
    rows: startRows,
    guests: guests.length,
    topLevel,
    tools: Object.fromEntries(toolNames.map((name) => [name, tools[name].gives])),
    mixes: Object.fromEntries((Object.keys(mixes) as MixId[]).map((id) => [id, mixes[id].of])),
    dishes: Object.fromEntries(dishes.map((d) => [keyOf(d.kind, d.level), worth(d)])),
  };
  await expect(json(rules)).toMatchFileSnapshot(`${repo}/samples/Board/Neo.Board.Games/cook.json`);
});

test("서버가 다시 둘 판을 남긴다", async () => {
  let seed = 7;
  const random = () => {
    seed = (seed * 48271) % 2147483647;
    return seed / 2147483647;
  };
  const pick = (n: number) => Math.floor(random() * n);
  // 요리책을 이미 다 채운 판 — 대전에는 선물이 없다
  const found = [
    ...dishes.map((d) => keyOf(d.kind, d.level)),
    ...chainNames.flatMap((c: Chain) => [1, 2, 3].map((level) => keyOf(c, level))),
  ];
  const cells: Game["cells"] = Array(columns * startRows).fill(null);
  toolNames.forEach((kind, i) => {
    cells[i * 8 + 3] = { id: i + 1, kind, level: 1 };
  });
  let game: Game = { ...newGame(random), cells, found, nextId: 100 };
  const board = () => game.cells.map((c) => (c ? keyOf(c.kind, c.level) : "")).join(",");
  const start = board();
  const steps: {
    at?: number;
    give?: number;
    from?: number;
    to?: number;
    /** 칸마다 전에 있던 칸 (없으면 -1). */
    layout?: number[];
    board: string;
  }[] = [];
  while (steps.length < 200) {
    if (steps.length % 25 === 24) {
      // 정리한다. 번갈아 하나를 빠뜨려, 자리를 받지 못한 것도 같은 칸에 놓이는지 본다
      const before = layoutOf(game);
      const layout = sorted(game);
      if (steps.length % 50 === 24) layout[2] = 0;
      game = arrange(game, layout);
      steps.push({ layout: layout.map((id) => (id ? before.indexOf(id) : -1)), board: board() });
      continue;
    }
    const filled = game.cells.flatMap((c, i) => (c ? [i] : []));
    const from = filled[pick(filled.length)] as number;
    const item = game.cells[from] as Item;
    if (isTool(item.kind) && filled.length < 44) {
      const { length } = tools[item.kind].gives;
      const give = pick(length);
      const out = pull(game, from, () => (give + 0.5) / length);
      if (!out) continue;
      game = out.game;
      steps.push({ at: from, give, board: board() });
      continue;
    }
    // 절반은 합쳐지거나 섞이는 짝을 골라 놓는다
    const pairs = filled.filter((to) => to !== from && drop(game, from, to).made);
    const to = pairs.length > 0 && random() < 0.7 ? pairs[pick(pairs.length)] : pick(49);
    if (to === undefined || to === from) continue;
    game = drop(game, from, to).game;
    if (filled.length >= 44) {
      // 판이 막히지 않게 하나를 치운다 (이 걸음 전부터 있던 것 가운데)
      const at = game.cells.findIndex((c) => c && !isTool(c.kind));
      const cleared = [...game.cells];
      cleared[at] = null;
      steps.push({ from, to, board: board() });
      game = { ...game, cells: cleared };
      steps.push({ at, board: board() });
      continue;
    }
    steps.push({ from, to, board: board() });
  }
  expect(game.gifts).toEqual([]);
  // 한 걸음이 한 줄
  const lines = steps.map((step) => JSON.stringify(step)).join(",\n");
  await expect(`{"start":${JSON.stringify(start)},"steps":[\n${lines}\n]}\n`).toMatchFileSnapshot(
    `${repo}/tests/Samples/Neo.Board.Tests/cook-moves.json`,
  );
});
