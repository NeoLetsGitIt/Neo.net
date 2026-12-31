/** rules.json 의 값이 맞는지. 개발 서버 · 빌드(vite.config.ts)와 테스트가 부른다. */
import { between, ruleProblems, whole } from "@neo/settings";
import type rulesFile from "../rules.json";

const chance = between(0, 1);
const rate = between(0, 100);
const coins = whole(0, 100_000);
const level = whole(1, 1000);
const worth = whole(1, 1000);
const seconds = between(0.1, 3600);
const ranges = {
  "coins.mixBonus": coins,
  "coins.sellRate": rate,
  "coins.orderRate": rate,
  "coins.orderPerDish": coins,
  "coins.orderForTwo": coins,
  "coins.newDish": coins,
  "coins.levelUpPerLevel": coins,
  "coins.boostPrices.*": coins,
  "coins.rowPrices.*.level": level,
  "coins.rowPrices.*.coins": coins,
  "chance.toolLevels.*.*": chance,
  "chance.doubleItemPerBoost": chance,
  "chance.twoDishOrder": chance,
  "chance.knownDish": chance,
  "levels.xpPerLevel": whole(1, 100_000),
  "levels.sellXpRate": rate,
  "levels.twoDishFrom": level,
  "levels.orderSlots.*.from": level,
  // 손님 그림이 여섯이다
  "levels.orderSlots.*.slots": whole(1, 6),
  "levels.orderWorth.*.from": level,
  "levels.orderWorth.*.max": worth,
  "duel.goal": whole(1, 20),
  // 방금 낸 손님까지 겹치지 않으려면 하나가 남아야 한다
  "duel.orderSlots": whole(1, 5),
  "duel.countdownSeconds": whole(0, 60),
  "duel.limitSeconds": whole(10, 3600),
  "duel.hurrySeconds": whole(0, 3600),
  "duel.goneSeconds": whole(0, 600),
  "duel.minWorth": worth,
  "duel.orderWorth.*.from": whole(0, 100),
  "duel.orderWorth.*.max": worth,
  "screen.hintAfterSeconds": seconds,
  "screen.comboSeconds": seconds,
  "screen.comboMax": whole(0, 24),
};

type Rules = typeof rulesFile;
export function cookProblems(rules: Rules): string[] {
  const problems = ruleProblems(rules, ranges);
  // 값 하나하나가 틀렸으면 아래의 말은 도움이 안 된다
  if (problems.length > 0) return problems;
  const need = (isRight: boolean, problem: string) => {
    if (!isRight) problems.push(problem);
  };
  const { coins: price, chance: odds, levels, duel } = rules;

  // 이미 산 것이 저장된 부엌에 있다
  need(price.boostPrices.length >= 3, "coins.boostPrices: 셋보다 줄일 수 없습니다");
  need(price.rowPrices.length >= 2, "coins.rowPrices: 둘보다 줄일 수 없습니다");
  need(
    odds.doubleItemPerBoost * price.boostPrices.length <= 1,
    "chance.doubleItemPerBoost: 끝까지 강화하면 확률이 1을 넘습니다",
  );
  need(odds.toolLevels.length === 3, "chance.toolLevels: 별 1 · 2 · 3개의 세 줄이어야 합니다");
  for (const [i, row] of odds.toolLevels.entries()) {
    const sum = row.reduce((all, one) => all + one, 0);
    need(Math.abs(sum - 1) < 1e-9, `chance.toolLevels.${i}: 합이 1이어야 합니다 (지금 ${sum})`);
    need(row.length <= i + 1, `chance.toolLevels.${i}: ${i + 1}개까지만 적을 수 있습니다`);
  }
  const steps = { "levels.orderSlots": levels.orderSlots, "levels.orderWorth": levels.orderWorth };
  for (const [name, list] of Object.entries({ ...steps, "duel.orderWorth": duel.orderWorth })) {
    const first = name === "duel.orderWorth" ? 0 : 1;
    need(list[0]?.from === first, `${name}: 첫 줄의 from 은 ${first} 이어야 합니다`);
    need(
      list.every((step, i) => i === 0 || step.from > (list[i - 1]?.from ?? 0)),
      `${name}: from 이 작은 것부터 적어야 합니다`,
    );
  }
  // 가장 쉬운 요리(4단계)의 값이 8이다
  need(
    levels.orderWorth.every((step) => step.max >= 8),
    "levels.orderWorth: max 가 8보다 작으면 시킬 요리가 없습니다",
  );
  need(
    duel.orderWorth.every((step) => step.max >= Math.max(8, duel.minWorth)),
    "duel.orderWorth: max 가 8이나 minWorth 보다 작으면 시킬 요리가 없습니다",
  );

  const { chains, tools, mixes, gifts, startTool } = rules;
  const given = Object.values(tools).flat();
  for (const chain of chains) {
    need(/^[a-z]+$/.test(chain), `chains: "${chain}" 은 영어 소문자로만 적어야 합니다`);
    need(
      given.filter((name) => name === chain).length === 1,
      `chains: "${chain}" 을 주는 도구가 하나여야 합니다`,
    );
  }
  for (const [tool, gives] of Object.entries(tools)) {
    need(
      gives.length > 0 && gives.every((name) => chains.includes(name)),
      `tools.${tool}: chains 에 있는 재료만 적어야 합니다`,
    );
    const count = [startTool, ...Object.values(gifts)].filter((name) => name === tool).length;
    need(count === 4, `gifts: "${tool}" 이 startTool 까지 넷이어야 합니다 (지금 ${count})`);
  }
  for (const [name, tool] of Object.entries({ ...gifts, startTool }))
    need(Object.hasOwn(tools, tool), `gifts.${name}: "${tool}" 은 tools 에 없습니다`);
  const pairs = new Set<string>();
  for (const [name, of] of Object.entries(mixes)) {
    const kinds = of.map((key) => key.slice(0, -1));
    need(
      of.length === 2 &&
        kinds[0] !== kinds[1] &&
        of.every((key) => /[1-6]$/.test(key) && chains.includes(key.slice(0, -1))),
      `mixes.${name}: chains 에 있는 서로 다른 재료 둘을 "wheat2" 처럼 적어야 합니다`,
    );
    const pair = [...of].sort().join(" + ");
    need(!pairs.has(pair), `mixes.${name}: ${pair} 는 이미 다른 요리입니다`);
    pairs.add(pair);
  }
  return problems;
}
