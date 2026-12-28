/** 모퉁이 블록의 조각 다루기. 마지막 판정은 서버가 한다. */
export type Cell = [x: number, y: number];

/** 시계 방향으로 turns 번 돌리고(먼저 뒤집고) 왼쪽 위로 붙인다. */
export function turned(piece: Cell[], turns: number, flip: boolean): Cell[] {
  let cells = piece.map(([x, y]): Cell => (flip ? [-x, y] : [x, y]));
  for (let i = 0; i < turns; i++) cells = cells.map(([x, y]): Cell => [-y, x]);
  const left = Math.min(...cells.map((c) => c[0]));
  const top = Math.min(...cells.map((c) => c[1]));
  return cells.map(([x, y]): Cell => [x - left, y - top]);
}

export interface BlockTable {
  size: number;
  board: number[];
  /** 덮으면 놓을 수 있게 되는 칸들 (처음에는 시작 칸). */
  corners: number[];
  seat: number;
}

/** 내 조각과 변이 닿지 않고, 비어 있고, 모퉁이 칸을 하나는 덮는다. */
export function allowed({ size, board, corners, seat }: BlockTable, cells: number[]) {
  const mine = (x: number, y: number) =>
    x >= 0 && y >= 0 && x < size && y < size && board[y * size + x] === seat + 1;
  return (
    cells.some((c) => corners.includes(c)) &&
    cells.every((c) => {
      const [x, y] = [c % size, Math.floor(c / size)];
      return (
        board[c] === 0 && !mine(x - 1, y) && !mine(x + 1, y) && !mine(x, y - 1) && !mine(x, y + 1)
      );
    })
  );
}

/** 누른 칸을 조각의 어느 칸으로든 덮어 본다: 놓을 수 있는 자리가 있으면 그것, 없으면 가운데 맞춘 자리. */
export function snap(table: BlockTable, shape: Cell[], at: number) {
  const { size } = table;
  const [x, y] = [at % size, Math.floor(at / size)];
  const wide = Math.max(...shape.map((c) => c[0]));
  const tall = Math.max(...shape.map((c) => c[1]));
  const put = (left: number, top: number) => shape.map((c) => (top + c[1]) * size + left + c[0]);
  for (const [hx, hy] of shape) {
    const [left, top] = [x - hx, y - hy];
    if (left < 0 || top < 0 || left + wide >= size || top + tall >= size) continue;
    const cells = put(left, top);
    if (allowed(table, cells)) return { cells, ok: true };
  }
  const inside = (v: number, long: number) =>
    Math.max(0, Math.min(size - 1 - long, v - Math.floor(long / 2)));
  return { cells: put(inside(x, wide), inside(y, tall)), ok: false };
}
