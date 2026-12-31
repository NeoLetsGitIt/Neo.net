/**
 * 간단한 자동 플레이어 — 헤드리스 시나리오 · 화면의 자동 플레이(?bot=1)가 쓴다.
 * 회전 × 열을 모두 떨어뜨려 보고 (지운 줄 · 구멍 · 높이 · 울퉁불퉁함) 점수가 가장 좋은 곳의 동작을 돌려준다.
 */
import { DropEngine, type DropPoints, Height, Width } from "./DropRules";

/** 지금 조각을 놓을 동작들 (회전 C… → 이동 L/R… → H). */
export function planMove(engine: DropEngine): string {
  let best = "H";
  let bestScore = Number.NEGATIVE_INFINITY;
  for (let rotation = 0; rotation < 4; rotation++) {
    for (let target = -2; target < Width; target++) {
      const actions = moveTo(engine, rotation, target);
      if (actions === null) continue;
      const trial = clone(engine);
      for (const a of actions) trial.apply(a);
      const value = evaluate(engine, trial);
      if (value > bestScore) {
        bestScore = value;
        best = actions;
      }
    }
  }
  return best;
}

/** 봇으로 조각 n 개를 놓는 입력 기록 (게임이 끝나면 거기서 멈춘다). */
export function playPieces(
  seed: number,
  pieces: number,
  points: DropPoints,
): { engine: DropEngine; actions: string } {
  const engine = new DropEngine(seed, points);
  let actions = "";
  while (!engine.over && engine.pieces < pieces) {
    const move = planMove(engine);
    for (const a of move) engine.apply(a);
    actions += move;
  }
  return { engine, actions };
}

function moveTo(engine: DropEngine, rotation: number, target: number): string | null {
  const trial = clone(engine);
  let actions = "";
  for (let i = 0; i < rotation; i++) {
    trial.apply("C");
    actions += "C";
  }
  if (trial.rotation !== rotation) return null;
  for (let guard = 0; guard < Width && trial.x !== target; guard++) {
    const step = trial.x < target ? "R" : "L";
    const before = trial.x;
    trial.apply(step);
    actions += step;
    if (trial.x === before) return null; // 막혔다
  }
  return trial.x === target ? `${actions}H` : null;
}

function evaluate(before: DropEngine, after: DropEngine): number {
  if (after.over) return -1e9;
  let holes = 0;
  let aggregate = 0;
  let bumpiness = 0;
  let previous = -1;
  for (let x = 0; x < Width; x++) {
    let top = Height;
    for (let y = 0; y < Height; y++) {
      if (after.cell(x, y) !== 0) {
        top = y;
        break;
      }
    }
    const height = Height - top;
    for (let y = top + 1; y < Height; y++) if (after.cell(x, y) === 0) holes++;
    aggregate += height;
    if (previous >= 0) bumpiness += Math.abs(height - previous);
    previous = height;
  }
  return (after.lines - before.lines) * 8 - holes * 5 - aggregate * 0.5 - bumpiness * 0.4;
}

function clone(engine: DropEngine): DropEngine {
  const copy = Object.create(DropEngine.prototype) as DropEngine;
  Object.assign(copy, engine);
  (copy as { board: Uint8Array }).board = engine.board.slice();
  return copy;
}
