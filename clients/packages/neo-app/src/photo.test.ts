import { expect, test } from "vitest";
import { coverRect, fitWithin } from "./photo";
import { spreadPins } from "./photo-pins";

test("틀을 빈틈없이 채우고, 옮기고 키운 만큼 움직인다", () => {
  const frame = { width: 900, height: 1600 };
  const video = { width: 1080, height: 1440 };
  const r = coverRect(video, frame);
  expect(r.size.width / r.size.height).toBeCloseTo(900 / 1600, 2);
  expect(r.x).toBeLessThanOrEqual(0);
  expect(r.y).toBeLessThanOrEqual(0);
  expect(r.x + r.width).toBeGreaterThanOrEqual(r.size.width - 0.01);
  expect(r.y + r.height).toBeGreaterThanOrEqual(r.size.height - 0.01);
  const moved = coverRect(video, frame, { x: 0.1, y: 0, zoom: 2 });
  expect(moved.width).toBeCloseTo(r.width * 2);
  expect(moved.x + moved.width / 2).toBeCloseTo(r.size.width * 0.6);
});

test("줄이기만 하고 키우지 않는다", () => {
  expect(fitWithin({ width: 2000, height: 1000 }, 1000)).toEqual({ width: 1000, height: 500 });
  expect(fitWithin({ width: 200, height: 100 }, 1000)).toEqual({ width: 200, height: 100 });
});

test("핀은 사진 안에 있고 서로 겹치지 않는다", () => {
  const photo = { width: 1000, height: 1500 };
  const pins = spreadPins(
    [0, 1, 2, 3, 4, 5].map((id) => ({ id, x: 990, y: 5 + id })),
    photo,
  );
  for (const [i, a] of pins.entries()) {
    expect(a.id).toBe(i);
    expect(a.x).toBeLessThanOrEqual(photo.width);
    expect(a.y).toBeGreaterThanOrEqual(0);
    for (const b of pins.slice(i + 1))
      expect(Math.hypot(a.x - b.x, a.y - b.y)).toBeGreaterThanOrEqual(119.9);
  }
});
