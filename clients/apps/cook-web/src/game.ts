/** 규칙만: 화면 · 저장 · 시간을 모른다. 상태는 늘 새로 만들어 돌려준다. */
import { type MixId, mixes } from "./mixes";

export const columns = 7;
/** 재료 갈래의 단계 수. 이 가운데 `firstDish` 부터가 요리다. */
export const topLevel = 6;
export const firstDish = 4;
export const topToolLevel = 3;

export const chains = {
  wheat: ["밀 이삭", "밀가루", "반죽", "식빵", "샌드위치", "피자"],
  rice: ["벼 이삭", "쌀", "밥", "주먹밥", "김밥", "모둠초밥"],
  veg: ["새싹", "상추", "썬 채소", "샐러드", "채소볶음", "비빔밥"],
  fruit: ["딸기", "썬 딸기", "딸기잼", "딸기주스", "딸기타르트", "딸기빙수"],
  egg: ["달걀", "깬 달걀", "달걀물", "달걀프라이", "달걀말이", "오므라이스"],
  milk: ["우유", "생크림", "치즈", "푸딩", "아이스크림", "케이크"],
  meat: ["고기", "다진 고기", "양념고기", "떡갈비", "스테이크", "갈비찜"],
  fish: ["생선", "생선살", "어묵", "어묵탕", "생선구이", "해물찜"],
  coffee: ["커피 원두", "원두 가루", "에스프레소", "커피", "아이스 아메리카노", "아인슈페너"],
  matcha: ["찻잎", "말차 가루", "말차 크림", "말차 라테", "말차 롤케이크", "말차 파르페"],
  sweet: ["꿀", "캐러멜 시럽", "초콜릿", "핫초코", "쿠키", "초코케이크"],
  ice: ["얼음", "간 얼음", "레몬 얼음", "레몬에이드", "블루베리 스무디", "과일빙수"],
} as const;
export type Chain = keyof typeof chains;
export const chainNames = Object.keys(chains) as Chain[];

export const tools = {
  sack: { name: "곡식 자루", gives: ["wheat", "rice"] },
  basket: { name: "텃밭 바구니", gives: ["veg", "fruit"] },
  fridge: { name: "냉장고", gives: ["egg", "milk"] },
  cooler: { name: "얼음 상자", gives: ["meat", "fish"] },
  barista: { name: "커피 도구", gives: ["coffee"] },
  blender: { name: "블렌더", gives: ["sweet", "ice", "matcha"] },
} as const satisfies Record<string, { name: string; gives: readonly Chain[] }>;
export type Tool = keyof typeof tools;
export const toolNames = Object.keys(tools) as Tool[];

/** `mix` 는 서로 다른 재료를 섞은 요리. 단계 없이 늘 1이고 더 자라지 않는다. */
export type Kind = Chain | Tool | MixId;
export interface Item {
  /** 화면에서 같은 것을 따라가기 위한 번호. */
  id: number;
  kind: Kind;
  level: number;
}
export type Food = Pick<Item, "kind" | "level">;
export interface Order {
  id: number;
  /** 손님 그림 번호. */
  guest: number;
  /** 원하는 요리 이름들 ("wheat4", "pancake1"). */
  wants: string[];
}
export interface Game {
  cells: (Item | null)[];
  /** 한 번이라도 만든 것 ("wheat4"). */
  found: string[];
  /** 요리마다 손님상에 낸 횟수. */
  served: Record<string, number>;
  nextId: number;
  coins: number;
  xp: number;
  /** 도구 종류마다 코인으로 강화한 단계 (0부터). */
  boosts: Record<Tool, number>;
  orders: Order[];
  /** 아직 판에 놓지 않은 선물. */
  gifts: Tool[];
}

/** 도구가 단계마다 1 · 2 · 3단계 재료를 줄 확률. */
const odds = [[1], [0.65, 0.35], [0.4, 0.35, 0.25]];

/** 요리를 몇 가지 찾으면 받는 도구. 모두 모으면 도구마다 최고 단계 하나가 된다. */
export const giftAt: Record<number, Tool> = {
  1: "sack",
  2: "basket",
  3: "basket",
  4: "fridge",
  5: "fridge",
  6: "sack",
  7: "sack",
  8: "basket",
  9: "basket",
  10: "fridge",
  11: "fridge",
  12: "cooler",
  14: "cooler",
  17: "cooler",
  20: "cooler",
  22: "barista",
  24: "blender",
  26: "barista",
  29: "blender",
  32: "barista",
  35: "blender",
  38: "barista",
  41: "blender",
};

/** 판은 아래로 한 줄씩 넓어진다. */
export const startRows = 7;
export const rowPrices = [
  { level: 3, coins: 250 },
  { level: 7, coins: 800 },
];
export const maxRows = startRows + rowPrices.length;
/** 도구 강화: 한 단계마다 재료가 두 개 나올 확률이 는다. */
export const boostPrices = [120, 350, 900];
export const boostChance = 0.15;
export const guests = [
  "비옷 고양이",
  "우산 개구리",
  "헤드폰 너구리",
  "목도리 토끼",
  "털모자 곰",
  "나비넥타이 펭귄",
];

export const isTool = (kind: Kind): kind is Tool => kind in tools;
export const isMix = (kind: Kind): kind is MixId => kind in mixes;
export const isDish = ({ kind, level }: Food) =>
  isMix(kind) || (!isTool(kind) && level >= firstDish);
export const keyOf = (kind: Kind, level: number) => `${kind}${level}`;
export const foodOf = (key: string): Food => ({
  kind: key.slice(0, -1) as Kind,
  level: Number(key.slice(-1)),
});
export const nameOf = ({ kind, level }: Food) =>
  isTool(kind)
    ? tools[kind].name
    : isMix(kind)
      ? mixes[kind].name
      : (chains[kind][level - 1] ?? "");
export const topOf = (kind: Kind) => (isTool(kind) ? topToolLevel : isMix(kind) ? 1 : topLevel);
export const rowsOf = (game: Game) => game.cells.length / columns;

/** 요리책에 실리는 차례: 키우는 요리, 섞는 요리. */
export const grownDishes: Food[] = chainNames.flatMap((kind) =>
  Array.from({ length: topLevel - firstDish + 1 }, (_, i) => ({ kind, level: firstDish + i })),
);
export const mixedDishes: Food[] = (Object.keys(mixes) as MixId[]).map((kind) => ({
  kind,
  level: 1,
}));
export const dishes = [...grownDishes, ...mixedDishes];
const dishKeys = new Set(dishes.map((d) => keyOf(d.kind, d.level)));
export const foundDishes = (game: Pick<Game, "found">) =>
  game.found.filter((key) => dishKeys.has(key)).length;

/** 두 재료 → 섞은 요리. */
const mixOf = new Map<string, MixId>();
for (const kind of Object.keys(mixes) as MixId[]) {
  const [a, b] = mixes[kind].of;
  mixOf.set(`${a}+${b}`, kind);
  mixOf.set(`${b}+${a}`, kind);
}
/** 이 재료로 섞을 수 있는 것: 짝 재료와 나오는 요리. */
export const mixesWith = (food: Food) => {
  const key = keyOf(food.kind, food.level);
  return (Object.keys(mixes) as MixId[]).flatMap((kind) => {
    const { of } = mixes[kind];
    const at = of.indexOf(key as never);
    return at < 0 ? [] : [{ kind, partner: foodOf(of[1 - at] as string) }];
  });
};

/** 들어간 1단계 재료의 수. 코인과 경험치의 바탕이다. */
export function worth(food: Food): number {
  if (isTool(food.kind)) return 0;
  if (!isMix(food.kind)) return 2 ** (food.level - 1);
  const [a, b] = mixes[food.kind].of;
  return worth(foodOf(a)) + worth(foodOf(b)) + 2;
}
/** 주문 없이 팔 때와 주문으로 낼 때의 코인. */
export const priceOf = (food: Food) => Math.ceil(worth(food) * 0.4);
export const rewardOf = (order: Order) =>
  order.wants.reduce((sum, key) => sum + Math.ceil(worth(foodOf(key)) * 1.5) + 4, 0) +
  (order.wants.length > 1 ? 8 : 0);

/** 다음 레벨까지 필요한 경험치. */
const need = (level: number) => 40 * level;
export function levelOf(xp: number) {
  let level = 1;
  let left = xp;
  while (left >= need(level)) left -= need(level++);
  return { level, left, need: need(level) };
}
/** 새 요리를 찾으면 받는 코인. 경험치는 요리의 값만큼. */
export const newDishCoins = 10;
export const levelReward = (level: number) => 20 * level;
export const orderSlots = (level: number) => (level >= 4 ? 3 : 2);

export const noBoosts = () =>
  Object.fromEntries(toolNames.map((tool) => [tool, 0])) as Record<Tool, number>;

export function newGame(random = Math.random): Game {
  const cells: Game["cells"] = Array(startRows * columns).fill(null);
  cells[Math.floor(cells.length / 2)] = { id: 1, kind: "sack", level: 1 };
  return fillOrders(
    {
      cells,
      found: [],
      served: {},
      nextId: 2,
      coins: 0,
      xp: 0,
      boosts: noBoosts(),
      orders: [],
      gifts: [],
    },
    random,
  );
}

/** 지금 가진 도구로 만들 수 있는 재료 갈래. */
function openChains(game: Game) {
  const owned = new Set(game.cells.flatMap((c) => (c && isTool(c.kind) ? [c.kind] : [])));
  return new Set<string>(toolNames.filter((t) => owned.has(t)).flatMap((t) => [...tools[t].gives]));
}

/** 손님이 시킬 만한 요리. 레벨이 낮을 때는 손이 많이 가는 것을 시키지 않는다. */
function orderable(game: Game) {
  const open = openChains(game);
  const { level } = levelOf(game.xp);
  const limit = level < 2 ? 8 : level < 4 ? 16 : 40;
  return dishes.filter((d) => {
    if (worth(d) > limit) return false;
    if (isMix(d.kind)) return mixes[d.kind].of.every((key) => open.has(foodOf(key).kind));
    return open.has(d.kind);
  });
}

/** 빈 자리에 손님을 앉힌다. 만들어 본 요리를 더 자주 시킨다. */
export function fillOrders(game: Game, random = Math.random): Game {
  const slots = orderSlots(levelOf(game.xp).level);
  if (game.orders.length >= slots) return game;
  const orders = [...game.orders];
  let { nextId } = game;
  const all = orderable(game).map((d) => keyOf(d.kind, d.level));
  while (orders.length < slots) {
    const taken = new Set(orders.flatMap((o) => o.wants));
    const fresh = all.filter((key) => !taken.has(key));
    const pick = () => {
      const known = fresh.filter((key) => game.found.includes(key));
      const from = known.length > 0 && random() < 0.65 ? known : fresh.length > 0 ? fresh : all;
      const key = from[Math.floor(random() * from.length)] ?? all[0] ?? "wheat4";
      if (fresh.includes(key)) fresh.splice(fresh.indexOf(key), 1);
      return key;
    };
    const two = levelOf(game.xp).level >= 3 && random() < 0.35;
    const seated = new Set(orders.map((o) => o.guest));
    const free = [...guests.keys()].filter((g) => !seated.has(g));
    orders.push({
      id: nextId++,
      guest: free[Math.floor(random() * free.length)] ?? 0,
      wants: two ? [pick(), pick()] : [pick()],
    });
  }
  return { ...game, orders, nextId };
}

export const canMerge = (a: Item | null | undefined, b: Item | null | undefined) =>
  !!a && !!b && a !== b && a.kind === b.kind && a.level === b.level && a.level < topOf(a.kind);
export const mixFor = (a: Item | null | undefined, b: Item | null | undefined) =>
  a && b ? mixOf.get(`${keyOf(a.kind, a.level)}+${keyOf(b.kind, b.level)}`) : undefined;

/** `from` 에서 가장 가까운 빈 칸. 꽉 찼으면 -1. */
function nearestEmpty(cells: Game["cells"], from: number) {
  let best = -1;
  let least = Number.POSITIVE_INFINITY;
  cells.forEach((item, at) => {
    if (item) return;
    const x = (at % columns) - (from % columns);
    const y = Math.floor(at / columns) - Math.floor(from / columns);
    const far = x * x + y * y;
    if (far < least) {
      least = far;
      best = at;
    }
  });
  return best;
}

const find = (found: string[], key: string) => (found.includes(key) ? found : [...found, key]);

/** 도구에서 재료를 꺼내 가까운 빈 칸에 놓는다. 강화한 도구는 가끔 두 개를 준다. 자리가 없으면 null. */
export function pull(game: Game, at: number, random = Math.random) {
  const tool = game.cells[at];
  if (!tool || !isTool(tool.kind)) return null;
  const { gives } = tools[tool.kind];
  const count = random() < game.boosts[tool.kind] * boostChance ? 2 : 1;
  const cells = [...game.cells];
  const to: number[] = [];
  let { nextId, found } = game;
  while (to.length < count) {
    const empty = nearestEmpty(cells, at);
    if (empty < 0) break;
    const kind = gives[Math.floor(random() * gives.length)] ?? gives[0];
    let roll = random();
    let level = 1;
    for (const chance of odds[tool.level - 1] ?? []) {
      if (roll < chance) break;
      roll -= chance;
      level++;
    }
    level = Math.min(level, tool.level);
    cells[empty] = { id: nextId++, kind, level };
    found = find(found, keyOf(kind, level));
    to.push(empty);
  }
  return to.length > 0 ? { to, game: { ...game, cells, found, nextId } } : null;
}

export interface Dropped {
  game: Game;
  /** 합치거나 섞어 생긴 것. 자리만 바꿨으면 없다. */
  made?: Item;
  /** 처음 만든 요리인가, 그래서 받은 도구. */
  isNewDish?: boolean;
  gift?: Tool;
}

/** 끌어다 놓기: 같은 것이면 합치고, 섞이는 것이면 섞고, 아니면 자리를 바꾼다 (빈 칸이면 옮긴다). */
export function drop(game: Game, from: number, to: number): Dropped {
  const a = game.cells[from];
  const b = game.cells[to];
  if (!a || b === undefined || from === to) return { game };
  const cells = [...game.cells];
  const mix = mixFor(a, b);
  if (!mix && !canMerge(a, b)) {
    cells[from] = b;
    cells[to] = a;
    return { game: { ...game, cells } };
  }
  const made: Item = mix
    ? { id: game.nextId, kind: mix, level: 1 }
    : { id: game.nextId, kind: a.kind, level: a.level + 1 };
  cells[from] = null;
  cells[to] = made;
  const key = keyOf(made.kind, made.level);
  const isNewDish = isDish(made) && !game.found.includes(key);
  const next: Game = {
    ...game,
    cells,
    found: isTool(made.kind) ? game.found : find(game.found, key),
    nextId: game.nextId + 1,
  };
  if (!isNewDish) return { game: next, made, isNewDish };
  const gift = giftAt[foundDishes(next)];
  const paid = earn(next, newDishCoins, worth(made));
  return {
    game: gift ? placeGift({ ...paid, gifts: [...paid.gifts, gift] }, to) : paid,
    made,
    isNewDish,
    gift,
  };
}

/** 기다리는 선물 하나를 판에 놓는다. 자리가 없으면 그대로 기다린다. */
export function placeGift(game: Game, near = Math.floor(game.cells.length / 2)): Game {
  const [kind, ...gifts] = game.gifts;
  const at = nearestEmpty(game.cells, near);
  if (!kind || at < 0) return game;
  const cells = [...game.cells];
  cells[at] = { id: game.nextId, kind, level: 1 };
  return { ...game, cells, gifts, nextId: game.nextId + 1 };
}

/** 기다리는 선물을 들어가는 만큼 놓는다. */
export function settle(game: Game): Game {
  const next = placeGift(game);
  return next === game ? game : settle(next);
}

/** 번 것을 더한다. 레벨이 오르면 그 보상까지. */
function earn(game: Game, coins: number, xp: number): Game {
  const before = levelOf(game.xp).level;
  const after = levelOf(game.xp + xp).level;
  let bonus = 0;
  for (let level = before + 1; level <= after; level++) bonus += levelReward(level);
  return { ...game, coins: game.coins + coins + bonus, xp: game.xp + xp };
}
const serve = (served: Game["served"], key: string) => ({
  ...served,
  [key]: (served[key] ?? 0) + 1,
});

/** 칸마다 놓을 것의 번호 (빈 칸은 0). */
export const layoutOf = (game: Game) => game.cells.map((c) => c?.id ?? 0);

/** 번호대로 다시 놓는다. 판에 없는 번호는 건너뛰고, 자리를 받지 못한 것은 앞의 빈 칸부터 채운다. */
export function arrange(game: Game, layout: number[]): Game {
  const left = new Map(game.cells.flatMap((c) => (c ? [[c.id, c] as const] : [])));
  const cells = game.cells.map((_, at) => {
    const item = left.get(layout[at] ?? 0) ?? null;
    if (item) left.delete(item.id);
    return item;
  });
  for (const item of left.values()) cells[cells.indexOf(null)] = item;
  return { ...game, cells };
}

const kindOrder = new Map(
  [...toolNames, ...chainNames, ...Object.keys(mixes)].map((kind, i) => [kind as Kind, i]),
);
/** 가지런히 놓은 차례: 도구(별이 많은 것부터), 갈래마다 단계 차례로 재료와 요리, 섞은 요리. */
export function sorted(game: Game): number[] {
  const items = game.cells.filter((c) => c !== null);
  items.sort(
    (a, b) =>
      (kindOrder.get(a.kind) ?? 0) - (kindOrder.get(b.kind) ?? 0) ||
      (isTool(a.kind) ? b.level - a.level : a.level - b.level),
  );
  return game.cells.map((_, at) => items[at]?.id ?? 0);
}

/** 요리는 팔고, 재료는 버린다. 도구는 치울 수 없다. */
export function clear(game: Game, at: number): Game {
  const item = game.cells[at];
  if (!item || isTool(item.kind)) return game;
  const cells = [...game.cells];
  cells[at] = null;
  if (!isDish(item)) return { ...game, cells };
  const next = { ...game, cells, served: serve(game.served, keyOf(item.kind, item.level)) };
  return earn(next, priceOf(item), Math.ceil(worth(item) / 2));
}

/** 주문한 요리가 놓인 칸들. 하나라도 없으면 null. */
export function ready(game: Game, order: Order): number[] | null {
  const used: number[] = [];
  for (const key of order.wants) {
    const at = game.cells.findIndex(
      (c, i) => c && keyOf(c.kind, c.level) === key && !used.includes(i),
    );
    if (at < 0) return null;
    used.push(at);
  }
  return used;
}

/** 주문을 낸다: 요리가 나가고, 코인과 경험치를 받고, 새 손님이 앉는다. */
export function fulfil(game: Game, orderId: number, random = Math.random): Game {
  const order = game.orders.find((o) => o.id === orderId);
  const used = order && ready(game, order);
  if (!used) return game;
  const cells = game.cells.map((c, i) => (used.includes(i) ? null : c));
  const xp = order.wants.reduce((sum, key) => sum + worth(foodOf(key)), 0);
  const next = earn(
    {
      ...game,
      cells,
      served: order.wants.reduce(serve, game.served),
      orders: game.orders.filter((o) => o.id !== orderId),
    },
    rewardOf(order),
    xp,
  );
  return seatAt(next, game.orders.indexOf(order), random);
}
/** 다른 손님을 받는다. */
export function skip(game: Game, orderId: number, random = Math.random): Game {
  const at = game.orders.findIndex((o) => o.id === orderId);
  if (at < 0) return game;
  return seatAt({ ...game, orders: game.orders.filter((o) => o.id !== orderId) }, at, random);
}
/** 비운 바로 그 자리에 새 손님이 오게 한다 (다른 손님의 자리는 움직이지 않는다). */
function seatAt(game: Game, at: number, random: () => number): Game {
  const filled = fillOrders(game, random);
  const kept = filled.orders.slice(0, game.orders.length);
  const [first, ...rest] = filled.orders.slice(game.orders.length);
  if (!first) return filled;
  return { ...filled, orders: [...kept.slice(0, at), first, ...kept.slice(at), ...rest] };
}

export const rowPrice = (game: Game) => rowPrices[rowsOf(game) - startRows];
export function buyRow(game: Game): Game {
  const price = rowPrice(game);
  if (!price || game.coins < price.coins || levelOf(game.xp).level < price.level) return game;
  return {
    ...game,
    coins: game.coins - price.coins,
    cells: [...game.cells, ...Array(columns).fill(null)],
  };
}
export function buyBoost(game: Game, tool: Tool): Game {
  const price = boostPrices[game.boosts[tool]];
  if (price === undefined || game.coins < price) return game;
  return {
    ...game,
    coins: game.coins - price,
    boosts: { ...game.boosts, [tool]: game.boosts[tool] + 1 },
  };
}

/** 할 만한 두 칸: 주문에 필요한 섞기가 먼저, 다음은 가장 많이 키운 것끼리. */
export function hint(game: Game): [number, number] | null {
  const at = new Map<string, number[]>();
  game.cells.forEach((item, i) => {
    if (!item) return;
    const key = keyOf(item.kind, item.level);
    at.set(key, [...(at.get(key) ?? []), i]);
  });
  for (const key of game.orders.flatMap((o) => o.wants)) {
    const { kind } = foodOf(key);
    if (!isMix(kind) || at.has(key)) continue;
    const [a, b] = mixes[kind].of.map((of) => at.get(of)?.[0]);
    if (a !== undefined && b !== undefined) return [a, b];
  }
  let best: [number, number] | null = null;
  let level = 0;
  for (const [a, b] of at.values()) {
    const item = game.cells[a ?? -1];
    if (!item || a === undefined || b === undefined) continue;
    if (item.level > level && canMerge(item, game.cells[b])) {
      best = [a, b];
      level = item.level;
    }
  }
  return best;
}

/** 이 재료나 요리가 놓인 칸. 없으면 -1. */
export const whereIs = (game: Game, key: string) =>
  game.cells.findIndex((c) => c && keyOf(c.kind, c.level) === key);

const count = (n: unknown) =>
  typeof n === "number" && Number.isFinite(n) && n > 0 ? Math.floor(n) : 0;

/** 저장된 것을 검사한다. 칸 하나라도 이상하면 버리고 새로 시작한다. */
export function readGame(raw: unknown): Game | null {
  const game = raw as Game | null;
  if (!game || !Array.isArray(game.cells) || game.cells.length % columns !== 0) return null;
  const rows = game.cells.length / columns;
  if (rows < startRows || rows > maxRows) return null;
  if (!Array.isArray(game.found) || !Number.isInteger(game.nextId)) return null;
  if (!game.served || typeof game.served !== "object") return null;
  const ids = new Set<number>();
  for (const item of game.cells) {
    if (item === null) continue;
    if (typeof item !== "object") return null;
    if (![tools, chains, mixes].some((names) => Object.hasOwn(names, item.kind))) return null;
    if (!Number.isInteger(item.level) || item.level < 1 || item.level > topOf(item.kind))
      return null;
    if (!Number.isInteger(item.id) || item.id >= game.nextId || ids.has(item.id)) return null;
    ids.add(item.id);
  }
  // 도구가 하나도 없으면 더 할 수 없다
  if (!game.cells.some((item) => item && isTool(item.kind))) return null;
  const boosts = noBoosts();
  for (const tool of toolNames) {
    boosts[tool] = Math.min(count(game.boosts?.[tool]), boostPrices.length);
  }
  const orders = (Array.isArray(game.orders) ? game.orders : []).filter(
    (o) =>
      Number.isInteger(o?.id) &&
      o.id < game.nextId &&
      o.guest in guests &&
      Array.isArray(o.wants) &&
      o.wants.length > 0 &&
      o.wants.every((key) => dishKeys.has(key)),
  );
  const gifts = (Array.isArray(game.gifts) ? game.gifts : []).filter((kind) =>
    toolNames.includes(kind),
  );
  const checked: Game = {
    cells: game.cells,
    found: game.found.filter((key) => typeof key === "string"),
    served: game.served,
    nextId: game.nextId,
    coins: count(game.coins),
    xp: count(game.xp),
    boosts,
    orders,
    gifts: [...gifts, ...missedGifts({ ...game, gifts })],
  };
  return fillOrders(checked);
}

/** 카페 도구가 생기기 전에 이미 지나간 선물. 도구는 버릴 수 없어, 판에 있는 것을 세면 받았는지 안다. */
function missedGifts(game: Game): Tool[] {
  const found = foundDishes(game);
  return (["barista", "blender"] as const).flatMap((tool) => {
    const due = Object.entries(giftAt).filter(([n, kind]) => kind === tool && Number(n) <= found);
    const got = game.cells.reduce(
      (sum, c) => sum + (c?.kind === tool ? 2 ** (c.level - 1) : 0),
      game.gifts.filter((kind) => kind === tool).length,
    );
    return Array<Tool>(Math.max(0, due.length - got)).fill(tool);
  });
}

/** 주문과 코인이 없던 첫 판의 저장을 잇는다: 만든 요리만큼 코인과 경험치를, 지나간 만큼 얼음 상자를 준다. */
export function readFirstGame(raw: unknown): Game | null {
  const game = readGame(raw);
  if (!game) return null;
  const made = game.found.filter((key) => dishKeys.has(key));
  const gifts = Object.entries(giftAt)
    .filter(([n, kind]) => kind === "cooler" && Number(n) <= made.length)
    .map(([, kind]) => kind);
  return fillOrders({
    ...game,
    coins: made.length * 20,
    xp: made.reduce((sum, key) => sum + worth(foodOf(key)), 0),
    gifts,
    orders: [],
  });
}
