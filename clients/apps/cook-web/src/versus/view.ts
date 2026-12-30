/** 서버가 보낸 대전 판을 혼자 하기의 규칙(game.ts)으로 다루게 바꾼다. */
import { chainNames, dishes, type Game, type Item, keyOf, type Order } from "../game";

/** 서버(CookDuel.cs)의 Show 와 같은 모양. */
export interface DuelView {
  cells: (Item | null)[];
  /** 상대 판의 재료 이름들. 빈 칸은 "". */
  rival: string[];
  /** 지금까지 합쳐 만든 수. 다음에 만들 것의 번호를 미리 안다. */
  made: number;
  /** 서버가 처리한 내 마지막 행동 번호. */
  acked: number;
  /** 마지막으로 누른 도구의 칸. */
  lastPull: number;
  scores: number[];
  goal: number;
  orders: Order[];
  startsAt: number;
  /** 오래 끊긴 사람이 이때까지 안 오면 진다. 0 이면 해당 없음. */
  loseAt: number[];
  lastSeat: number;
  lastOrder: Order | null;
  ending: "goal" | "time" | "left" | "gone" | null;
}

/** 서버의 CookDuel.MadeId 와 같다. */
export const madeId = 1_000_000;

/** 대전에서는 만드는 법을 모두 보여 준다 — 요리책을 덜 채운 사람이 불리하지 않게. */
const found = [
  ...dishes.map((d) => keyOf(d.kind, d.level)),
  ...chainNames.flatMap((kind) => [1, 2, 3].map((level) => keyOf(kind, level))),
];

export const toGame = (view: DuelView): Game => ({
  cells: view.cells,
  found,
  served: {},
  nextId: madeId + view.made,
  coins: 0,
  xp: 0,
  boosts: { sack: 0, basket: 0, fridge: 0, cooler: 0 },
  orders: view.orders,
  gifts: [],
});

/** 서버의 답을 기다리지 않고 먼저 그린 행동. `n` 을 서버가 처리했으면 버린다. */
export interface Pending {
  n: number;
  apply(game: Game): Game;
}
export const predict = (view: DuelView, pending: Pending[]) =>
  pending.reduce((game, p) => (p.n > view.acked ? p.apply(game) : game), toGame(view));

export const clock = (ms: number) => {
  const seconds = Math.max(0, Math.ceil(ms / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
};
