/**
 * 경매장 (C# Neo.Client.World WorldAuction 과 같다): 경매인 자리 · 기간 · 수수료, 마지막으로 찾은 쪽.
 * 물건 · 대금 · 환불은 모두 우편으로 온다 (mail.arrived). 가격은 다른 사람의 입찰로 바뀔 수 있다 — 다시 찾으면 새 값이다.
 */
import {
  AuctionBid,
  AuctionBuyout,
  AuctionCancel,
  AuctionCatalog,
  AuctionCreate,
  type AuctionInfo,
  AuctionPage,
  AuctionResult,
  AuctionSearch,
  type QuestNpcInfo,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldAuctionScopes, WorldAuctionSorts } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export {
  WorldAuctionActions,
  WorldAuctionFlags,
  WorldAuctionResultCodes,
  WorldAuctionScopes,
  WorldAuctionSorts,
} from "./generated/constants.g";

export class WorldAuction {
  /** 이 서버가 경매장을 쓴다 (입장 때 안내가 왔다). */
  available = false;
  /** 경매인 (모든 맵). 비면 어디서나 쓴다. */
  npcs: QuestNpcInfo[] = [];
  /** 고를 수 있는 기간 (초) — createAuction 의 duration 은 순번. */
  durations: number[] = [];
  /** 올리는 값 (골드, 돌려받지 않는다). */
  listingFee = 0;
  /** 팔렸을 때 떼는 수수료 (%). */
  saleFeePercent = 0;
  /** 한 캐릭터가 동시에 올릴 수 있는 수. */
  maxListings = 0;

  /** 마지막으로 찾은 범위 (WorldAuctionScopes). */
  scope = 0;
  page = 0;
  /** 다음 쪽이 있다. */
  more = false;
  auctions: AuctionInfo[] = [];

  /** 입장 때 경매장 안내가 왔다. */
  readonly catalogChanged = new Signal<void>();
  /** 찾은 쪽이 왔다. */
  readonly changed = new Signal<void>();
  /** 요청 결과 (WorldAuctionActions · WorldAuctionResultCodes). */
  readonly result = new Signal<AuctionResult>();

  /** 팔렸을 때 받을 골드 (수수료를 뺀). */
  proceeds(price: number): number {
    return price - Math.floor((price * this.saleFeePercent) / 100);
  }

  /** @internal */
  catalog(catalog: AuctionCatalog): void {
    this.available = true;
    this.npcs = [...catalog.npcs];
    this.durations = [...catalog.durations];
    this.listingFee = catalog.listingFee;
    this.saleFeePercent = catalog.saleFeePercent;
    this.maxListings = catalog.maxListings;
    this.catalogChanged.emit();
  }

  /** @internal */
  results(page: AuctionPage): void {
    this.scope = page.scope;
    this.page = page.page;
    this.more = page.more;
    this.auctions = [...page.auctions];
    this.changed.emit();
  }

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(AuctionCatalog, (m) => this.catalog(m));
    route(AuctionPage, (m) => this.results(m));
    route(AuctionResult, (m) => this.result.emit(m));
  }
}

type Self = WorldSender & { readonly auction: WorldAuction };

/** 경매장 요청 — WorldConnection 의 메서드가 된다 (connection.createAuction(…)). 답은 auction 의 신호로 온다. */
export const auctionRequests = {
  /** 경매를 찾는다 (아이템 하나 또는 이름의 일부, 비우면 모두) → auction.changed. */
  searchAuctions(
    this: Self,
    query: { scope?: number; text?: string; itemId?: number; sort?: number; page?: number } = {},
  ): boolean {
    return this.send(AuctionSearch, {
      scope: query.scope ?? WorldAuctionScopes.all,
      itemId: query.itemId ?? 0,
      text: query.text ?? "",
      sort: query.sort ?? WorldAuctionSorts.endingSoon,
      page: query.page ?? 0,
    });
  },

  /**
   * 가방의 아이템을 경매에 올린다 (buyout 0 = 즉시 구매 없음, duration 은 auction.durations 의 순번).
   * 결과는 auction.result (create). 팔리면 대금이, 안 팔리면 물건이 우편으로 온다.
   */
  createAuction(
    this: Self,
    itemId: number,
    count: number,
    startPrice: number,
    buyout = 0,
    duration = 0,
  ): boolean {
    return this.send(AuctionCreate, { itemId, count, startPrice, buyout, duration });
  },

  /** 입찰한다 — 골드가 바로 맡겨지고, 밀려나면 우편으로 돌아온다. 낮으면 bidTooLow 와 최소 금액이 온다. */
  bidAuction(this: Self, auctionId: string, amount: number): boolean {
    return this.send(AuctionBid, { auctionId, amount });
  },

  /** 즉시 구매한다 — 물건은 우편으로 온다. */
  buyoutAuction(this: Self, auctionId: string): boolean {
    return this.send(AuctionBuyout, { auctionId });
  },

  /** 내가 올린 경매를 거둔다 (입찰이 없을 때만) — 물건은 우편으로 온다. */
  cancelAuction(this: Self, auctionId: string): boolean {
    return this.send(AuctionCancel, { auctionId });
  },
};
