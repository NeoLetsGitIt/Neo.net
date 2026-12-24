/**
 * 내 거래 (C# Neo.Client.World WorldTrade 와 같다): 받은 신청, 열린 창(내 쪽 · 상대 쪽 제안 · 잠금 · 확정).
 * 서버가 거래 하나를 상태 하나(TradeState, 버전이 오른다)로 보내므로 그대로 그리면 된다. 끊기거나 존을 옮기면 서버가 거래를 닫는다 — 다시 들어오면 비운다.
 */
import {
  TradeCancel,
  TradeClosed,
  TradeConfirm,
  TradeLock,
  TradeOffer,
  TradeRequest,
  TradeRequested,
  TradeRespond,
  TradeResult,
  TradeState,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import type { WorldRoute, WorldSender } from "./sender";

export {
  WorldTradeActions,
  WorldTradeCloseReasons,
  WorldTradeResultCodes,
} from "./generated/constants.g";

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

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(TradeRequested, (m) => this.request(m));
    route(TradeState, (m) => this.state(m));
    route(TradeResult, (m) => this.result.emit(m));
    route(TradeClosed, (m) => this.close(m));
  }
}

type Self = WorldSender & { readonly trade: WorldTrade };

/** 거래 요청 — WorldConnection 의 메서드가 된다 (connection.respondTrade(…)). 답은 trade 의 신호로 온다. */
export const tradeRequests = {
  /** 캐릭터 이름으로 거래를 신청한다 (같은 존 · 가까이). 결과는 trade.result (request), 상대가 받으면 trade.changed. */
  requestTrade(this: Self, characterName: string): boolean {
    return this.send(TradeRequest, { target: characterName });
  },

  /** 받은 신청(trade.requests 의 tradeId)에 답한다. 수락하면 창이 열린다. */
  respondTrade(this: Self, tradeId: string, accept: boolean): boolean {
    this.trade.forget(tradeId);
    return this.send(TradeRespond, { tradeId, accept });
  },

  /** 내 제안 전체를 바꾼다 (골드 · 아이템). 상대의 잠금 · 양쪽 확정이 풀린다. 잠근 뒤에는 locked. */
  offerTrade(this: Self, gold: number, items: { itemId: number; count: number }[] = []): boolean {
    return this.send(TradeOffer, { gold, items });
  },

  /** 내 제안을 잠근다 — 둘 다 잠그면 확정할 수 있다. */
  lockTrade(this: Self): boolean {
    return this.send(TradeLock, {});
  },

  /** 확정한다 — 둘 다 확정하면 서버가 원장 작업 하나로 주고받는다 (trade.closed completed). */
  confirmTrade(this: Self): boolean {
    return this.send(TradeConfirm, {});
  },

  /** 신청 · 창을 닫는다 (주고받는 중이면 settling). */
  cancelTrade(this: Self): boolean {
    return this.send(TradeCancel, {});
  },
};
