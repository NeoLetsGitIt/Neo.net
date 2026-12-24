/**
 * 계정 창고 (C# Neo.Client.World WorldStorage 와 같다): 창고 NPC · 칸, 열어 둔 창고의 내용 (같은 계정의 캐릭터 모두가 함께 쓴다).
 * 입장 · 재접속 · 존 이동 뒤에는 닫힌다 (서버도 닫는다 — 다시 연다).
 */
import {
  type QuestNpcInfo,
  StorageCatalog,
  StorageContents,
  StorageDeposit,
  StorageOpen,
  StorageResult,
  StorageWithdraw,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldStorageActions, WorldStorageResultCodes } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export { WorldStorageActions, WorldStorageResultCodes } from "./generated/constants.g";

export class WorldStorage {
  /** 창고 NPC (모든 맵 — 지금 맵의 것은 mapId 로 고른다). */
  npcs: QuestNpcInfo[] = [];
  /** 창고 칸 (아이템 종류 수, 0 = 제한 없음). */
  slots = 0;
  /** 열어 둔 창고의 NPC (닫혀 있으면 0). */
  openNpcId = 0;
  /** 창고 골드. */
  gold = 0;
  /** 창고 아이템 (아이템 ID → 개수). */
  items = new Map<number, number>();

  /** 창고 NPC 목록이 왔다. */
  readonly catalogChanged = new Signal<void>();
  /** 창고를 열었다 · 내용이 바뀌었다. */
  readonly changed = new Signal<void>();
  /** 요청 결과 (WorldStorageActions · WorldStorageResultCodes). */
  readonly result = new Signal<StorageResult>();

  get isOpen(): boolean {
    return this.openNpcId !== 0;
  }

  countOf(itemId: number): number {
    return this.items.get(itemId) ?? 0;
  }

  /** 그 맵의 창고 NPC. */
  npcsOn(mapId: number): QuestNpcInfo[] {
    return this.npcs.filter((n) => n.mapId === mapId);
  }

  /** @internal */
  catalog(catalog: StorageCatalog): void {
    this.npcs = [...catalog.npcs];
    this.slots = catalog.slots;
    this.close();
    this.catalogChanged.emit();
  }

  /** @internal */
  contents(contents: StorageContents): void {
    this.openNpcId = contents.npcId;
    this.gold = contents.gold;
    this.slots = contents.slots;
    this.items = new Map(contents.items.map((i) => [i.itemId, i.count]));
    this.changed.emit();
  }

  /** @internal */
  handleResult(result: StorageResult): void {
    // 넣기 · 꺼내기가 멀어서 거절되면 서버가 닫았다 (열기 거절은 열린 창고를 건드리지 않는다)
    if (
      result.code === WorldStorageResultCodes.tooFar &&
      result.action !== WorldStorageActions.open
    )
      this.close();
    this.result.emit(result);
  }

  /** @internal 새 세션 (재접속 · 다른 서버) — 서버가 창고를 닫았다. */
  reset(): void {
    this.close();
  }

  private close(): void {
    this.openNpcId = 0;
    this.gold = 0;
    this.items = new Map();
  }

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(StorageCatalog, (m) => this.catalog(m));
    route(StorageContents, (m) => this.contents(m));
    route(StorageResult, (m) => this.handleResult(m));
  }
}

type Self = WorldSender & { readonly storage: WorldStorage };

/** 계정 창고 요청 — WorldConnection 의 메서드가 된다 (connection.depositToStorage(…)). 답은 storage 의 신호로 온다. */
export const storageRequests = {
  /** 창고 NPC 근처에서 계정 창고를 연다 → storage.changed. */
  openStorage(this: Self, npcId: number): boolean {
    return this.send(StorageOpen, { npcId });
  },

  /** 가방에서 계정 창고로 넣는다 (골드 · 아이템 여럿을 한 번에 — 모두 되거나 하나도 안 된다). 캐릭터 귀속 아이템은 안 된다. */
  depositToStorage(
    this: Self,
    gold: number,
    items: { itemId: number; count: number }[] = [],
  ): boolean {
    return this.send(StorageDeposit, { gold, items });
  },

  /** 계정 창고에서 가방으로 꺼낸다. */
  withdrawFromStorage(
    this: Self,
    gold: number,
    items: { itemId: number; count: number }[] = [],
  ): boolean {
    return this.send(StorageWithdraw, { gold, items });
  },
};
