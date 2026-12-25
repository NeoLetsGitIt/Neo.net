/** 숫자 타일 러미의 세트 판정 — 화면 표시용. 최종 판정은 서버(TileRummy.cs)가 한다. */
export const isJoker = (t: number) => t >= 104;
export const tileNumber = (t: number) => (t % 13) + 1;
export const tileColor = (t: number) => Math.floor(t / 26);

/** 유효한 세트면 놓을 순서와 합계, 아니면 null. */
export function arrange(tiles: number[]): { tiles: number[]; value: number } | null {
  if (tiles.length < 3 || tiles.length > 13) return null;
  const jokers = tiles.filter(isJoker);
  const plain = tiles.filter((t) => !isJoker(t));
  const first = plain[0];
  if (first === undefined) return null;

  const run = arrangeRun(plain, jokers);
  const sameNumber = plain.every((t) => tileNumber(t) === tileNumber(first));
  const group =
    tiles.length <= 4 && sameNumber && new Set(plain.map(tileColor)).size === plain.length
      ? { tiles, value: tileNumber(first) * tiles.length }
      : null;
  return !run || (group && group.value > run.value) ? group : run;
}

function arrangeRun(plain: number[], jokers: number[]) {
  const sorted = [...plain].sort((a, b) => tileNumber(a) - tileNumber(b));
  const colors = new Set(plain.map(tileColor));
  const numbers = sorted.map(tileNumber);
  if (colors.size !== 1 || new Set(numbers).size !== numbers.length) return null;
  let low = numbers[0] as number;
  const high = numbers[numbers.length - 1] as number;
  const spare = jokers.length - (high - low + 1 - sorted.length);
  if (spare < 0) return null;
  low -= spare - Math.min(spare, 13 - high);
  if (low < 1) return null;
  const free = [...jokers];
  const tiles = Array.from(
    { length: plain.length + jokers.length },
    (_, i) => sorted.find((t) => tileNumber(t) === low + i) ?? (free.shift() as number),
  );
  return { tiles, value: tiles.reduce((sum, _, i) => sum + low + i, 0) };
}

export function sortHand(hand: number[], by: "color" | "number"): number[] {
  const key = (t: number) =>
    isJoker(t)
      ? 9999
      : by === "color"
        ? tileColor(t) * 100 + tileNumber(t)
        : tileNumber(t) * 100 + tileColor(t);
  return [...hand].sort((a, b) => key(a) - key(b) || a - b);
}
