/**
 * 재화 · 아이템 원장 API 계약 (C# Neo.Economy.Contracts 와 같은 이름 · 주소 — 서버 MapNeoEconomyEndpoints).
 * 읽기만 한다: 재화를 쓰는 일(구매 · 보상)은 게임 서버 API 가 하고, 그 응답의 409 error.isInsufficientBalance · details.shortfall 로 부족을 안내한다.
 */
import type { NeoClient } from "./client";
import type { ApiResult } from "./errors";

export const AssetKinds = { currency: "currency", item: "item" } as const;
export type AssetKind = (typeof AssetKinds)[keyof typeof AssetKinds];

export interface BalanceDto {
  kind: AssetKind;
  code: string;
  amount: number;
}

/** 내 재화 · 아이템 (0 인 것은 빠진다). */
export interface WalletDto {
  ownerId: string;
  currencies: BalanceDto[];
  items: BalanceDto[];
}

/** 원장 한 줄 (자산 하나의 변화). */
export interface LedgerEntryDto {
  id: number;
  operationId: string;
  kind: AssetKind;
  code: string;
  delta: number;
  balanceAfter: number;
  reason: string;
  referenceId: string;
  createdAtUtc: string;
}

/** 원장 한 쪽 — nextBefore 를 다음 요청의 before 로 (없으면 끝). */
export interface LedgerPageDto {
  entries: LedgerEntryDto[];
  nextBefore?: number | null;
}

export interface LedgerReceiptDto {
  operationId: string;
  replayed: boolean;
  entries: LedgerEntryDto[];
}

export interface AssetChange {
  kind: AssetKind;
  code: string;
  delta: number;
}

/** 관리자 지급 · 회수 요청. */
export interface LedgerOperationRequest {
  reason: string;
  referenceId: string;
  changes: AssetChange[];
  note?: string;
}

/** 409 economy.insufficient_balance 의 모자란 자산. */
export interface BalanceShortfall {
  kind: AssetKind;
  code: string;
  required: number;
  available: number;
}

export const EconomyRoutes = {
  myWallet: "api/economy/me",
  myLedger: "api/economy/me/ledger",
  userWallet: "api/admin/economy/users/{userId}",
  userLedger: "api/admin/economy/users/{userId}/ledger",
  userOperations: "api/admin/economy/users/{userId}/operations",
  forUser: (route: string, userId: string): string =>
    route.replace("{userId}", encodeURIComponent(userId)),
  ledgerPage: (route: string, before?: number | null, take?: number): string => {
    const query: string[] = [];
    if (before != null) query.push(`before=${before}`);
    if (take != null) query.push(`take=${take}`);
    return query.length === 0 ? route : `${route}?${query.join("&")}`;
  },
} as const;

/** 재화 · 아이템 API (neo.economy). */
export class NeoEconomy {
  constructor(private readonly client: NeoClient) {}

  /** 내 재화 · 아이템. */
  getWallet(): Promise<ApiResult<WalletDto>> {
    return this.client.get<WalletDto>(EconomyRoutes.myWallet);
  }

  /** 내 원장 기록 (최근 것부터). */
  getLedger(before?: number | null, take?: number): Promise<ApiResult<LedgerPageDto>> {
    return this.client.get<LedgerPageDto>(
      EconomyRoutes.ledgerPage(EconomyRoutes.myLedger, before, take),
    );
  }
}
