/** 규칙만: 화면 · 저장 · 시간을 모른다. 상태는 늘 새로 만들어 돌려준다. */

export const columns = 7;
export const cellCount = columns * 7;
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
} as const;
export type Chain = keyof typeof chains;
export const chainNames = Object.keys(chains) as Chain[];

export const tools = {
  sack: { name: "곡식 자루", gives: ["wheat", "rice"] },
  basket: { name: "텃밭 바구니", gives: ["veg", "fruit"] },
  fridge: { name: "냉장고", gives: ["egg", "milk"] },
} as const satisfies Record<string, { name: string; gives: readonly Chain[] }>;
export type Tool = keyof typeof tools;

export type Kind = Chain | Tool;
export interface Item {
  /** 화면에서 같은 것을 따라가기 위한 번호. */
  id: number;
  kind: Kind;
  level: number;
}
export interface Game {
  cells: (Item | null)[];
  /** 한 번이라도 만든 것 ("wheat4"). */
  found: string[];
  /** 요리마다 손님상에 낸 횟수. */
  served: Record<string, number>;
  nextId: number;
}

/** 도구가 단계마다 1 · 2 · 3단계 재료를 줄 확률. */
const odds = [[1], [0.65, 0.35], [0.4, 0.35, 0.25]];

/** 새 요리를 찾을 때마다 차례로 받는 도구. 처음 자루까지 더하면 도구마다 넷 = 최고 단계 하나. */
export const gifts: Tool[] = [
  "sack",
  "basket",
  "basket",
  "fridge",
  "fridge",
  "sack",
  "sack",
  "basket",
  "basket",
  "fridge",
  "fridge",
];

export const isTool = (kind: Kind): kind is Tool => kind in tools;
export const isDish = (item: Pick<Item, "kind" | "level">) =>
  !isTool(item.kind) && item.level >= firstDish;
export const keyOf = (kind: Kind, level: number) => `${kind}${level}`;
export const nameOf = (kind: Kind, level: number) =>
  isTool(kind) ? tools[kind].name : (chains[kind][level - 1] ?? "");
export const topOf = (kind: Kind) => (isTool(kind) ? topToolLevel : topLevel);

/** 요리책에 실리는 차례. */
export const dishes = chainNames.flatMap((kind) =>
  Array.from({ length: topLevel - firstDish + 1 }, (_, i) => ({ kind, level: firstDish + i })),
);
export const foundDishes = (game: Game) =>
  dishes.filter((d) => game.found.includes(keyOf(d.kind, d.level))).length;

export function newGame(): Game {
  const cells: Game["cells"] = Array(cellCount).fill(null);
  cells[Math.floor(cellCount / 2)] = { id: 1, kind: "sack", level: 1 };
  return { cells, found: [], served: {}, nextId: 2 };
}

export const canMerge = (a: Item | null | undefined, b: Item | null | undefined) =>
  !!a && !!b && a !== b && a.kind === b.kind && a.level === b.level && a.level < topOf(a.kind);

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

/** 도구에서 재료 하나를 꺼내 가까운 빈 칸에 놓는다. 자리가 없으면 null. */
export function pull(game: Game, at: number, random = Math.random) {
  const tool = game.cells[at];
  if (!tool || !isTool(tool.kind)) return null;
  const to = nearestEmpty(game.cells, at);
  if (to < 0) return null;
  const { gives } = tools[tool.kind];
  const kind = gives[Math.floor(random() * gives.length)] ?? gives[0];
  let roll = random();
  let level = 1;
  for (const chance of odds[tool.level - 1] ?? []) {
    if (roll < chance) break;
    roll -= chance;
    level++;
  }
  const cells = [...game.cells];
  cells[to] = { id: game.nextId, kind, level };
  return {
    to,
    game: {
      ...game,
      cells,
      found: find(game.found, keyOf(kind, level)),
      nextId: game.nextId + 1,
    },
  };
}

export interface Dropped {
  game: Game;
  /** 합쳐져 생긴 것. 자리만 바꿨으면 없다. */
  made?: Item;
  /** 처음 만든 요리인가, 그래서 받은 도구는 어디에 놓였나. */
  isNewDish?: boolean;
  giftAt?: number;
}

/** 끌어다 놓기: 같은 것이면 합치고, 아니면 자리를 바꾼다 (빈 칸이면 옮긴다). */
export function drop(game: Game, from: number, to: number): Dropped {
  const a = game.cells[from];
  const b = game.cells[to];
  if (!a || b === undefined || from === to) return { game };
  const cells = [...game.cells];
  if (!canMerge(a, b)) {
    cells[from] = b;
    cells[to] = a;
    return { game: { ...game, cells } };
  }
  const made: Item = { id: game.nextId, kind: a.kind, level: a.level + 1 };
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
  const gift = isNewDish ? gifts[foundDishes(next) - 1] : undefined;
  if (!gift) return { game: next, made, isNewDish };
  // 방금 합쳐 한 칸이 비었으니 놓을 자리는 늘 있다
  const giftAt = nearestEmpty(cells, to);
  cells[giftAt] = { id: next.nextId, kind: gift, level: 1 };
  return { game: { ...next, nextId: next.nextId + 1 }, made, isNewDish, giftAt };
}

/** 요리는 손님상에 내고, 재료는 버린다. 도구는 치울 수 없다. */
export function clear(game: Game, at: number): Game {
  const item = game.cells[at];
  if (!item || isTool(item.kind)) return game;
  const cells = [...game.cells];
  cells[at] = null;
  if (!isDish(item)) return { ...game, cells };
  const key = keyOf(item.kind, item.level);
  return { ...game, cells, served: { ...game.served, [key]: (game.served[key] ?? 0) + 1 } };
}

/** 합칠 수 있는 두 칸. 가장 많이 키운 것부터 알려 준다. */
export function hint(game: Game): [number, number] | null {
  const seen = new Map<string, number>();
  let best: [number, number] | null = null;
  let level = 0;
  game.cells.forEach((item, at) => {
    if (!item) return;
    const key = keyOf(item.kind, item.level);
    const other = seen.get(key);
    if (other === undefined) seen.set(key, at);
    else if (item.level > level && canMerge(game.cells[other], item)) {
      best = [other, at];
      level = item.level;
    }
  });
  return best;
}

/** 저장된 것을 검사한다. 칸 하나라도 이상하면 버리고 새로 시작한다. */
export function readGame(raw: unknown): Game | null {
  const game = raw as Game | null;
  if (!game || !Array.isArray(game.cells) || game.cells.length !== cellCount) return null;
  if (!Array.isArray(game.found) || !Number.isInteger(game.nextId)) return null;
  if (!game.served || typeof game.served !== "object") return null;
  const ids = new Set<number>();
  for (const item of game.cells) {
    if (item === null) continue;
    if (typeof item !== "object" || !(item.kind in tools || item.kind in chains)) return null;
    if (!Number.isInteger(item.level) || item.level < 1 || item.level > topOf(item.kind))
      return null;
    if (!Number.isInteger(item.id) || item.id >= game.nextId || ids.has(item.id)) return null;
    ids.add(item.id);
  }
  // 도구가 하나도 없으면 더 할 수 없다
  return game.cells.some((item) => item && isTool(item.kind)) ? game : null;
}
