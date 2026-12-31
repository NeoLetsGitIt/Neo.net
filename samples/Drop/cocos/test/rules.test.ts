// 규칙 · 봇 테스트 (엔진 없이). replays.json 은 C# 테스트(tests/Samples/Neo.Drop.Tests)도 같은 결과를 기대한다 — 두 구현이 같은지 확인.
import { readFileSync, writeFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { playPieces } from "../assets/scripts/game/DropBot";
import {
  DropEngine,
  type DropPoints,
  Height,
  shapeCells,
  Width,
} from "../assets/scripts/game/DropRules";

const { points } = JSON.parse(
  readFileSync(new URL("../../Neo.Drop.Server/rules.json", import.meta.url), "utf8").replace(
    /\/\/.*$/gm,
    "",
  ),
) as { points: DropPoints };

interface ReplayCase {
  name: string;
  seed: number;
  actions: string;
  score: number;
  lines: number;
  pieces: number;
  over: boolean;
  invalidAt: number | null;
}

const fixturePath = fileURLToPath(new URL("../../fixtures/replays.json", import.meta.url));

/** 이 동작을 게임이 끝날 때까지 되풀이한 기록. */
function untilOver(seed: number, pattern: string): string {
  const engine = new DropEngine(seed, points);
  let actions = "";
  for (let i = 0; !engine.over; i = (i + 1) % pattern.length) {
    engine.apply(pattern[i]!);
    actions += pattern[i];
  }
  return actions;
}

function buildCases(): ReplayCase[] {
  const cases: { name: string; seed: number; actions: string }[] = [
    { name: "bot 60 pieces", seed: 12345, actions: playPieces(12345, 60, points).actions },
    {
      name: "bot 150 pieces",
      seed: 987654321,
      actions: playPieces(987654321, 150, points).actions,
    },
    {
      name: "bot 400 pieces (seed 0 → 기본 시드)",
      seed: 0,
      actions: playPieces(0, 400, points).actions,
    },
    { name: "hard drops until over", seed: 42, actions: untilOver(42, "H") },
    {
      name: "gravity + moves + rotations until over",
      seed: 7,
      actions: untilOver(7, "LLCDDDRRRCDD"),
    },
    { name: "action after game over is invalid", seed: 42, actions: `${untilOver(42, "H")}L` },
    { name: "unknown action", seed: 5, actions: "LRX" },
  ];
  return cases.map((c) => {
    const replay = DropEngine.replay(c.seed, c.actions, points);
    return { ...c, ...replay };
  });
}

describe("Neo Drop rules", () => {
  it("rotations keep cell count and stay normalized", () => {
    for (let kind = 0; kind < 6; kind++) {
      for (let r = 0; r < 4; r++) {
        const cells = shapeCells(kind, r);
        expect(Math.min(...cells.map((c) => c[0]))).toBe(0);
        expect(Math.min(...cells.map((c) => c[1]))).toBe(0);
      }
      // 네 번 돌리면 처음 모양
      expect(shapeCells(kind, 0).length).toBe(shapeCells(kind, 3).length);
    }
  });

  it("bot clears lines and scores", () => {
    const { engine } = playPieces(12345, 120, points);
    expect(engine.pieces).toBe(120);
    expect(engine.lines).toBeGreaterThan(10);
    expect(engine.score).toBeGreaterThan(1000);
  });

  it("hard drop scores per row and game ends when spawn is blocked", () => {
    const engine = new DropEngine(42, points);
    const distance = engine.dropDistance();
    engine.apply("H");
    expect(engine.score).toBe(points.perDroppedCell * distance);
    for (let i = 0; i < 100 && !engine.over; i++) engine.apply("H");
    expect(engine.over).toBe(true);
    expect(engine.apply("L")).toBe(false);
  });

  it("board stays within bounds", () => {
    expect(Width * Height).toBe(new DropEngine(1, points).board.length);
  });

  it("replays.json matches this engine (C# uses the same file)", () => {
    const cases = buildCases();
    if (process.env.NEO_DROP_WRITE_FIXTURES === "1")
      writeFileSync(fixturePath, `${JSON.stringify(cases, null, 2)}\n`);
    const saved = JSON.parse(readFileSync(fixturePath, "utf8")) as ReplayCase[];
    expect(
      saved.map(({ name, seed, actions, score, lines, pieces, over, invalidAt }) => ({
        name,
        seed,
        actions,
        score,
        lines,
        pieces,
        over,
        invalidAt,
      })),
    ).toEqual(cases);
    expect(cases[3]!.over).toBe(true);
    expect(cases[5]!.invalidAt).toBe(cases[3]!.actions.length);
    expect(cases[6]!.invalidAt).toBe(2);
  });
});
