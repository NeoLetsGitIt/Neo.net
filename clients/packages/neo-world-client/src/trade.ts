/**
 * 내 거래 (C# Neo.Client.World WorldTrade 와 같다): 받은 신청, 열린 창(내 쪽 · 상대 쪽 제안 · 잠금 · 확정).
 * 서버가 거래 하나를 상태 하나(TradeState, 버전이 오른다)로 보내므로 그대로 그리면 된다. 끊기거나 존을 옮기면 서버가 거래를 닫는다 — 다시 들어오면 비운다.
 */
import type { TradeClosed, TradeRequested, TradeResult, TradeState } from "@neo/world-protocol";
import { Signal } from "./combat";

/** TradeResult.action — 서버 TradeActions 와 같다. */
export const WorldTradeActions = {
  request: 1,
  respond: 2,
  offer: 3,
  lock: 4,
  confirm: 5,
  cancel: 6,
} as const;

/** TradeResult.code — 서버 TradeResultCodes 와 같다. */
export const WorldTradeResultCodes = {
  ok: 0,
  notFound: 1,
  self: 2,
  /** 상대가 다른 거래 중이다. */
  partnerBusy: 3,
  tooFar: 4,
  /** 열린 거래가 없다 (또는 다른 거래 ID). */
  noTrade: 5,
  /** 잠근 뒤에는 제안을 바꿀 수 없다. */
  locked: 6,
  /** 둘 다 잠가야 확정할 수 있다. */
  notLocked: 7,
  notOwned: 8,
  unknownItem: 9,
  notTradable: 10,
  invalidOffer: 11,
  /** 가방을 읽는 중 (입장 직후). */
  loading: 12,
  alreadyTrading: 13,
  /** 이 서버는 거래를 하지 않는다 (저장 · 원장이 꺼져 있다). */
  unavailable: 14,
  /** 주고받는 중 — 취소할 수 없다. */
  settling: 15,
  bagFull: 16,
} as const;

/** TradeClosed.reason — 서버 TradeCloseReasons 와 같다. */
export const WorldTradeCloseReasons = {
  completed: 1,
  cancelled: 2,
  declined: 3,
  /** 신청에 답이 없었거나 창이 너무 오래 열려 있었다. */
  expired: 4,
  tooFar: 5,
  /** 한쪽이 떠났다 (끊김 · 존 이동 · 퇴장). */
  left: 6,
  /** 원장 반영 실패 — 아무것도 바뀌지 않았다. */
  failed: 7,
  bagFull: 8,
  /** 잠근 뒤 다른 곳에서 써 버렸다 — 아무것도 바뀌지 않았다. */
  notOwned: 9,
} as const;

export class WorldTrade {
  /** 받은 거래 신청 (답하면 · 닫히면 빠진다). */
  requests: TradeRequested[] = [];
  /** 열린 거래 창 (없으면 undefined) — 내 쪽 my* · 상대 쪽 their*. */
  current?: TradeState;

  /** 거래 신청을 받았다. */
  readonly requested = new Signal<TradeRequested>();
  /** 창이 열렸거나 바뀌었다 (current). */
  readonly changed = new Signal<void>();
  /** 요청 결과 (WorldTradeActions · WorldTradeResultCodes). */
  readonly result = new Signal<TradeResult>();
  /** 거래가 끝났다 (WorldTradeCloseReasons — completed 면 가방이 곧 바뀐다). */
  readonly closed = new Signal<TradeClosed>();

  get isOpen(): boolean {
    return this.current !== undefined;
  }

  /** 열린 거래 ID (없으면 빈 문자열). */
  get tradeId(): string {
    return this.current?.tradeId ?? "";
  }

  /** 둘 다 잠갔고 아직 확정하지 않았다. */
  get canConfirm(): boolean {
    const s = this.current;
    return s?.myLocked === true && s.theirLocked && !s.myConfirmed;
  }

  /** @internal */
  request(requested: TradeRequested): void {
    this.requests = [...this.requests.filter((r) => r.tradeId !== requested.tradeId), requested];
    this.requested.emit(requested);
  }

  /** @internal */
  state(state: TradeState): void {
    const now = this.current;
    if (now && now.tradeId === state.tradeId && state.version < now.version) return; // 오래된 상태
    this.current = state;
    this.forget(state.tradeId);
    this.changed.emit();
  }

  /** @internal */
  close(closed: TradeClosed): void {
    this.forget(closed.tradeId);
    if (this.current?.tradeId === closed.tradeId) {
      this.current = undefined;
      this.changed.emit();
    }
    this.closed.emit(closed);
  }

  /** @internal */
  forget(tradeId: string): void {
    this.requests = this.requests.filter((r) => r.tradeId !== tradeId);
  }

  /** @internal 새 세션 (재접속 · 다른 서버) — 서버는 끊길 때 거래를 닫았다. */
  reset(): void {
    this.requests = [];
    if (this.current) {
      this.current = undefined;
      this.changed.emit();
    }
  }
}
