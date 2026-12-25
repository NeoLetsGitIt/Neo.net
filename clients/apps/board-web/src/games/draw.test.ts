import { expect, test } from "vitest";
import { ballAt, travel } from "./draw";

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
