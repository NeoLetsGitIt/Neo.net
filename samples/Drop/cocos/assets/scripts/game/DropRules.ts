/**
 * Neo Drop 규칙 — 서버(samples/Drop/Neo.Drop.Server/DropRules.cs)와 같은 규칙 · 같은 난수.
 * 서버는 입력 기록을 이 규칙으로 처음부터 다시 두어 점수를 계산한다. 두 구현이 같은지는 samples/Drop/fixtures/replays.json 으로 양쪽 테스트가 확인한다.
 * 엔진(cc)에 의존하지 않는다 — Node 테스트 · 봇에서도 쓴다.
 *
 * 판: 가로 9칸 · 세로 16칸, 위가 0행. 조각 6가지(3칸 2개 · 4칸 4개).
 * 동작: L(왼쪽) · R(오른쪽) · C(시계 방향 회전) · D(한 칸 내림, 못 내려가면 고정) · H(바로 떨어뜨려 고정).
 * 점수(값은 서버의 rules.json, 새 판과 함께 온다): 바로 떨어뜨린 칸마다, 그리고 한 번에 지운 줄 수마다 × 단계.
 */
export const Width = 9;
export const Height = 16;
export const RulesVersion = 1;

export type Cell = readonly [x: number, y: number];
export type DropAction = "L" | "R" | "C" | "D" | "H";

export const Shapes: readonly { name: string; cells: readonly Cell[] }[] = [
  {
    name: "Bar",
    cells: [
      [0, 0],
      [1, 0],
      [2, 0],
    ],
  },
  {
    name: "Bend",
    cells: [
      [0, 0],
      [0, 1],
      [1, 1],
    ],
  },
  {
    name: "Block",
    cells: [
      [0, 0],
      [1, 0],
      [0, 1],
      [1, 1],
    ],
  },
  {
    name: "Fork",
    cells: [
      [0, 0],
      [1, 0],
      [2, 0],
      [1, 1],
    ],
  },
  {
    name: "Step",
    cells: [
      [1, 0],
      [2, 0],
      [0, 1],
      [1, 1],
    ],
  },
  {
    name: "Hook",
    cells: [
      [0, 0],
      [0, 1],
      [0, 2],
      [1, 2],
    ],
  },
];

const Kicks = [0, -1, 1];

/** 조각마다 회전 4개 — 시계 방향 90도: (x, y) → (높이-1-y, x), 왼쪽 위를 (0, 0) 으로. */
const Rotations: readonly (readonly Cell[])[][] = Shapes.map((shape) => {
  const result: Cell[][] = [];
  let cells: Cell[] = shape.cells.map(([x, y]) => [x, y] as const);
  for (let r = 0; r < 4; r++) {
    result.push(cells);
    const maxY = Math.max(...cells.map((c) => c[1]));
    const turned = cells.map(([x, y]) => [maxY - y, x] as const);
    const minX = Math.min(...turned.map((c) => c[0]));
    const minY = Math.min(...turned.map((c) => c[1]));
    cells = turned
      .map(([x, y]) => [x - minX, y - minY] as const)
      .sort((a, b) => a[1] - b[1] || a[0] - b[0]);
  }
  return result;
});

export function shapeCells(kind: number, rotation: number): readonly Cell[] {
  return Rotations[kind]![rotation]!;
}

export interface DropPoints {
  perDroppedCell: number;
  /** 한 번에 지운 줄 0 · 1 · 2 · 3 · 4. */
  lines: number[];
  linesPerLevel: number;
}

export interface DropReplay {
  score: number;
  lines: number;
  pieces: number;
  over: boolean;
  /** 둘 수 없는 동작의 위치 (없으면 null). */
  invalidAt: number | null;
}

export class DropEngine {
  /** 칸 값: 0 = 빈칸, n = (n-1)번 조각이 남긴 칸. 인덱스 = y * Width + x. */
  readonly board = new Uint8Array(Width * Height);
  kind = 0;
  next = 0;
  rotation = 0;
  x = 0;
  y = 0;
  score = 0;
  lines = 0;
  pieces = 0;
  over = false;
  private random: number;

  constructor(
    seed: number,
    readonly points: DropPoints,
  ) {
    this.random = seed >>> 0 || 0x9e3779b9;
    this.kind = this.draw();
    this.next = this.draw();
    this.spawn();
  }

  get level(): number {
    return 1 + Math.floor(this.lines / this.points.linesPerLevel);
  }

  cell(x: number, y: number): number {
    return this.board[y * Width + x]!;
  }

  /** 동작 하나. 알 수 없는 문자거나 게임이 끝난 뒤면 false. */
  apply(action: string): boolean {
    if (this.over) return false;
    switch (action) {
      case "L":
        if (this.fits(this.kind, this.rotation, this.x - 1, this.y)) this.x--;
        return true;
      case "R":
        if (this.fits(this.kind, this.rotation, this.x + 1, this.y)) this.x++;
        return true;
      case "C": {
        const rotation = (this.rotation + 1) % 4;
        for (const kick of Kicks) {
          if (!this.fits(this.kind, rotation, this.x + kick, this.y)) continue;
          this.rotation = rotation;
          this.x += kick;
          break;
        }
        return true;
      }
      case "D":
        if (this.fits(this.kind, this.rotation, this.x, this.y + 1)) this.y++;
        else this.lock();
        return true;
      case "H": {
        const d = this.dropDistance();
        this.y += d;
        this.score += this.points.perDroppedCell * d;
        this.lock();
        return true;
      }
      default:
        return false;
    }
  }

  /** 지금 조각을 바로 떨어뜨리면 내려갈 칸 수 (그림자 표시용). */
  dropDistance(): number {
    let d = 0;
    while (this.fits(this.kind, this.rotation, this.x, this.y + d + 1)) d++;
    return d;
  }

  fits(kind: number, rotation: number, x: number, y: number): boolean {
    for (const [cx, cy] of shapeCells(kind, rotation)) {
      const px = x + cx;
      const py = y + cy;
      if (px < 0 || px >= Width || py < 0 || py >= Height || this.board[py * Width + px] !== 0)
        return false;
    }
    return true;
  }

  /** 시드와 입력 기록으로 처음부터 다시 둔다 (서버와 같은 계산). */
  static replay(seed: number, actions: string, points: DropPoints): DropReplay {
    const engine = new DropEngine(seed, points);
    for (let i = 0; i < actions.length; i++) {
      if (!engine.apply(actions[i]!)) return { ...engine.summary(), invalidAt: i };
    }
    return { ...engine.summary(), invalidAt: null };
  }

  summary() {
    return { score: this.score, lines: this.lines, pieces: this.pieces, over: this.over };
  }

  private draw(): number {
    // xorshift32 — C# 와 비트 단위로 같다
    let x = this.random;
    x = (x ^ (x << 13)) >>> 0;
    x = (x ^ (x >>> 17)) >>> 0;
    x = (x ^ (x << 5)) >>> 0;
    this.random = x;
    return x % Shapes.length;
  }

  private spawn() {
    this.rotation = 0;
    const width = Math.max(...shapeCells(this.kind, 0).map((c) => c[0])) + 1;
    this.x = Math.floor((Width - width) / 2);
    this.y = 0;
    if (!this.fits(this.kind, 0, this.x, this.y)) this.over = true;
  }

  private lock() {
    for (const [cx, cy] of shapeCells(this.kind, this.rotation)) {
      this.board[(this.y + cy) * Width + this.x + cx] = this.kind + 1;
    }
    this.pieces++;

    let cleared = 0;
    for (let row = Height - 1; row >= 0; row--) {
      let full = true;
      for (let col = 0; col < Width && full; col++) full = this.board[row * Width + col] !== 0;
      if (!full) continue;
      this.board.copyWithin(Width, 0, row * Width); // 위의 줄들을 한 줄씩 내린다
      this.board.fill(0, 0, Width);
      cleared++;
      row++; // 내려온 줄을 다시 본다
    }

    this.score += this.points.lines[cleared]! * this.level;
    this.lines += cleared;

    this.kind = this.next;
    this.next = this.draw();
    this.spawn();
  }
}
