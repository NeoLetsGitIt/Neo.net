import { expect, test } from "vitest";
import { ballAt, racedAt, standing, travel } from "./draw";

test("공은 두 장면 사이를 매끄럽게 지나고, 끝에서 멈춘다", () => {
  const path = [100, 0, 200, 400, 300, 1000];
  expect(ballAt(path, -500, 40)).toEqual([10, 0]);
  expect(ballAt(path, 20, 40)).toEqual([15, 20]);
  expect(ballAt(path, 9_000, 40)).toEqual([30, 100]);
});

test("사다리는 길이만큼 고르게 내려간다", () => {
  const path: [number, number][] = [
    [0, 0],
    [0, 10],
    [10, 10],
    [10, 30],
  ];
  expect(travel(path, 0).at(-1)).toEqual([0, 0]);
  expect(travel(path, 0.375).at(-1)).toEqual([5, 10]);
  expect(travel(path, 2)).toEqual(path);
});

test("느린 화면 동안은 경주의 시각이 천천히 간다", () => {
  expect(racedAt(900, [1000, 2000], 0.4)).toBe(900);
  expect(racedAt(1500, [1000, 2000], 0.4)).toBe(1200);
  expect(racedAt(3000, [1000, 2000], 0.4)).toBe(2400);
});

test("순위는 들어온 공이 먼저, 나머지는 더 내려간 공이 앞이다", () => {
  const paths = [
    [0, 0, 0, 100],
    [0, 0, 0, 900],
    [0, 0, 0, 500],
  ];
  expect(standing(paths, [9000, 9000, 9000], 240, 40)).toEqual([1, 2, 0]);
  expect(standing(paths, [200, 9000, 100], 240, 40)).toEqual([2, 0, 1]);
});
