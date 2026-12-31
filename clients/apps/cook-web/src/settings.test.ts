import { hardcodedText } from "@neo/settings";
import { expect, test } from "vitest";
import ko from "../localization/cook.ko.json";
import rules from "../rules.json";
import { dishes, guestCount, guestName, keyOf, nameOf, toolNames } from "./game";
import { cookProblems } from "./rules-check";

test("화면 코드에 문구가 박혀 있지 않다 — localization/cook.ko.json 에 적는다", () => {
  const found = hardcodedText("src").filter((line) => !line.startsWith("rules-check.ts"));
  expect(found).toEqual([]);
});

test("모든 재료, 도구, 손님에 이름이 있고 남는 이름은 없다", () => {
  const foods = [
    ...rules.chains.flatMap((kind) => [1, 2, 3, 4, 5, 6].map((level) => ({ kind, level }))),
    ...Object.keys(rules.mixes).map((kind) => ({ kind, level: 1 })),
  ];
  const keys = [
    ...foods.map(({ kind, level }) => `food.${keyOf(kind, level)}`),
    ...toolNames.map((tool) => `tool.${tool}`),
    ...Array.from({ length: guestCount }, (_, i) => `guest.${i}`),
  ];
  const names = Object.keys(ko).filter((key) => /^(food|tool|guest)\./.test(key));
  expect(names.sort()).toEqual(keys.sort());
  expect(nameOf(dishes[0] ?? { kind: "", level: 0 })).toBe(ko["food.wheat4"]);
  expect(guestName(0)).toBe(ko["guest.0"]);
});

test("rules.json 의 값이 맞고, 잘못 고치면 어느 항목인지 알린다", () => {
  expect(cookProblems(rules)).toEqual([]);
  const wrong = (change: (copy: typeof rules) => void) => {
    const copy = structuredClone(rules);
    change(copy);
    return cookProblems(copy).join("\n");
  };
  expect(wrong((r) => r.coins.boostPrices.splice(0, 1, -120))).toContain("coins.boostPrices.0: 0");
  expect(wrong((r) => r.coins.boostPrices.pop())).toContain("coins.boostPrices: 셋보다");
  expect(wrong((r) => r.coins.rowPrices.pop())).toContain("coins.rowPrices: 둘보다");
  expect(wrong((r) => r.chance.toolLevels[1]?.pop())).toContain("chance.toolLevels.1: 합이 1");
  expect(wrong((r) => r.levels.orderSlots.reverse())).toContain("levels.orderSlots: 첫 줄");
  expect(wrong((r) => Object.assign(r.gifts, { 1: "basket" }))).toContain('"sack" 이 startTool');
  expect(wrong((r) => Object.assign(r.mixes, { pancake: ["wheat2", "egg9"] }))).toContain(
    "mixes.pancake: chains 에 있는",
  );
  expect(wrong((r) => Object.assign(r.mixes, { pancake: ["veg3", "wheat2"] }))).toContain(
    "veg3 + wheat2 는 이미",
  );
});
