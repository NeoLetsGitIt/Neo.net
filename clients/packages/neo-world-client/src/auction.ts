/**
 * 경매장 (C# Neo.Client.World WorldAuction 과 같다): 경매인 자리 · 기간 · 수수료, 마지막으로 찾은 쪽.
 * 물건 · 대금 · 환불은 모두 우편으로 온다 (mail.arrived). 가격은 다른 사람의 입찰로 바뀔 수 있다 — 다시 찾으면 새 값이다.
 */
import type {
  AuctionCatalog,
  AuctionInfo,
  AuctionPage,
  AuctionResult,
  QuestNpcInfo,
} from "@neo/world-protocol";
import { Signal } from "./combat";

/** 찾는 범위 (AuctionSearch.scope) — 서버 AuctionScopes 와 같다. */
export const WorldAuctionScopes = {
  all: 0,
  mine: 1,
  bids: 2,
} as const;

/** 정렬 (AuctionSearch.sort) — 서버 AuctionSorts 와 같다. */
export const WorldAuctionSorts = {
  endingSoon: 0,
  priceLow: 1,
  priceHigh: 2,
  newest: 3,
} as const;

/** AuctionInfo.flags — 서버 AuctionFlags 와 같다. */
export const WorldAuctionFlags = {
  mine: 1,
  highestBidder: 2,
} as const;

/** AuctionResult.action — 서버 AuctionActions 와 같다. */
export const WorldAuctionActions = {
  search: 1,
  create: 2,
  bid: 3,
  buyout: 4,
  cancel: 5,
} as const;

/** AuctionResult.code — 서버 AuctionResultCodes 와 같다. */
export const WorldAuctionResultCodes = {
  ok: 0,
  /** 이 서버는 경매장을 쓰지 않는다. */
  unavailable: 1,
  /** 없는(끝난 · 팔린 · 거둔) 경매 · 모르는 아이템. */
  notFound: 2,
  /** 경매인과 멀다. */
  tooFar: 3,
  /** 개수 0 · 시작가 0 · 즉시 구매가가 시작가보다 낮음 · 상한 초과 · 모르는 기간 · 모르는 찾기 조건. */
  invalidAmount: 4,
  /** 그만큼 갖고 있지 않다 (올리기). */
  notOwned: 5,
  /** 거래할 수 없는 아이템. */
  notTradable: 6,
  /** 골드가 모자란다 (올리는 값 · 입찰 · 구매). */
  notEnoughGold: 7,
  /** 올려 둘 수 있는 수를 넘었다. */
  tooManyListings: 8,
  /** 입찰가가 낮다 (price 가 최소 금액). */
  bidTooLow: 9,
  /** 자기(같은 계정)가 올린 경매에는 입찰할 수 없다. */
  self: 10,
  /** 즉시 구매가가 없다. */
  noBuyout: 11,
  /** 입찰이 있어 거둘 수 없다. */
  hasBids: 12,
  /** 내가 올린 경매가 아니다. */
  notSeller: 13,
  /** 앞 요청이 많이 밀렸다 · 원장이 바쁘다 — 다시. */
  busy: 14,
  /** 가방(원장)을 아직 읽는 중. */
  loading: 15,
  /** 거래 중에는 올리기 · 입찰 · 구매를 할 수 없다. */
  inTrade: 16,
} as const;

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
}
