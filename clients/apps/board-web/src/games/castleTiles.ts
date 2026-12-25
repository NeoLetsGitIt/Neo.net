/** 타일 그림 자료. 변(북 0 · 동 1 · 남 2 · 서 3)과 특징 번호 순서(도시 → 길 → 들판 → 수도원)는 서버(CastleRoads.cs)와 같다. */
export interface TileArt {
  cities: number[][];
  roads: number[][];
  /** 들판마다 말을 그릴 반쪽 변 하나 (0–7). */
  fields: number[];
  shield?: boolean;
  monastery?: boolean;
}

export const tiles: Record<string, TileArt> = {
  A: { cities: [], roads: [[2]], fields: [0], monastery: true },
  B: { cities: [], roads: [], fields: [0], monastery: true },
  C: { cities: [[0, 1, 2, 3]], roads: [], fields: [], shield: true },
  D: { cities: [[0]], roads: [[1, 3]], fields: [2, 4] },
  E: { cities: [[0]], roads: [], fields: [4] },
  F: { cities: [[1, 3]], roads: [], fields: [0, 4], shield: true },
  G: { cities: [[0, 2]], roads: [], fields: [2, 6] },
  H: { cities: [[1], [3]], roads: [], fields: [0] },
  I: { cities: [[0], [1]], roads: [], fields: [6] },
  J: { cities: [[0]], roads: [[1, 2]], fields: [6, 3] },
  K: { cities: [[0]], roads: [[2, 3]], fields: [3, 6] },
  L: { cities: [[0]], roads: [[1], [2], [3]], fields: [2, 3, 6] },
  M: { cities: [[0, 3]], roads: [], fields: [4], shield: true },
  N: { cities: [[0, 3]], roads: [], fields: [4] },
  O: { cities: [[0, 3]], roads: [[1, 2]], fields: [2, 3], shield: true },
  P: { cities: [[0, 3]], roads: [[1, 2]], fields: [2, 3] },
  Q: { cities: [[0, 1, 3]], roads: [], fields: [4], shield: true },
  R: { cities: [[0, 1, 3]], roads: [], fields: [4] },
  S: { cities: [[0, 1, 3]], roads: [[2]], fields: [4, 5], shield: true },
  T: { cities: [[0, 1, 3]], roads: [[2]], fields: [4, 5] },
  U: { cities: [], roads: [[0, 2]], fields: [2, 6] },
  V: { cities: [], roads: [[2, 3]], fields: [5, 1] },
  W: { cities: [], roads: [[1], [2], [3]], fields: [0, 3, 6] },
  X: { cities: [], roads: [[0], [1], [2], [3]], fields: [1, 3, 5, 7] },
};

type Point = [number, number];
const halves: Point[] = [
  [30, 10],
  [70, 10],
  [90, 31],
  [90, 70],
  [70, 90],
  [30, 90],
  [10, 70],
  [10, 31],
];

const turn = ([x, y]: Point, rot: number): Point =>
  rot === 0 ? [x, y] : turn([100 - y, x], rot - 1);

/** 특징 번호에 말을 그릴 자리 (타일 100×100 안, 돌린 뒤). */
export function anchor(id: string, feature: number, rot: number): Point {
  const t = tiles[id] as TileArt;
  const city = t.cities[feature];
  let at: Point;
  if (city) {
    at =
      city.length === 1
        ? turn([50, 12], city[0] as number)
        : city.length === 3
          ? [50, 34]
          : city[0] === 0 && city[1] === 3
            ? [24, 24]
            : [50, 50];
  } else {
    const road = t.roads[feature - t.cities.length];
    const field = t.fields[feature - t.cities.length - t.roads.length];
    if (road) {
      const a = road[0] as number;
      at =
        road.length === 1
          ? turn([50, 24], a)
          : (road[1] as number) - a === 2
            ? [50, 50]
            : turn([62, 38], a);
    } else at = field !== undefined ? (halves[field] as Point) : [50, 50];
  }
  return turn(at, rot);
}
