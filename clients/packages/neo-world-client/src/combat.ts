/**
 * 내 캐릭터의 전투 · 성장 · 가방 상태 (C# Neo.Client.World WorldCombat 과 같다):
 * HP · 타깃 · 쿨다운(서버가 SkillResult 로 알려 준 남은 시간) · 레벨 · 능력치 · 가방 · 장비. 판정은 모두 서버가 한다.
 */
import {
  CombatEvent,
  Died,
  Equip,
  EquipResult,
  Inventory,
  LootReceived,
  Progress,
  Respawn,
  Respawned,
  SkillResult,
  Stats,
  TargetInfo,
  TargetSelect,
  Unequip,
  UseSkill,
  Vitals,
} from "@neo/world-protocol";
import type { WorldRoute, WorldSender } from "./sender";

export {
  WorldCombatFlags,
  WorldEquipResultCodes,
  WorldEquipSlots,
  WorldSkillResultCodes,
} from "./generated/constants.g";

/** 이벤트 하나 — on(처리기) 은 떼는 함수를 돌려준다. */
export class Signal<T> {
  private readonly listeners = new Set<(value: T) => void>();
  on(listener: (value: T) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }
  emit(value: T): void {
    for (const listener of [...this.listeners]) listener(value);
  }
}

export class WorldCombat {
  private skillSeq = 0;
  hp = 0;
  maxHp = 0;
  /** 죽어 있다 (died 뒤, respawned 전). */
  isDead = false;
  /** 지금 타깃 (0 = 없음). 서버가 TargetInfo 로 정한다. */
  targetId = 0;
  targetKind = 0;
  targetHp = 0;
  targetMaxHp = 0;
  level = 1;
  exp = 0;
  /** 다음 레벨까지 필요한 양 (최고 레벨이면 0). */
  expToNext = 0;
  attack = 0;
  defense = 0;
  /** 원장 골드 + 아직 반영 안 된 골드. */
  gold = 0;
  /** 가방: 아이템 ID → 개수. */
  readonly items = new Map<number, number>();
  /** 장비 칸 → 아이템 ID. */
  readonly equipped = new Map<number, number>();

  readonly vitalsChanged = new Signal<void>();
  readonly targetChanged = new Signal<void>();
  readonly skillResult = new Signal<SkillResult>();
  readonly combatEvent = new Signal<CombatEvent>();
  readonly died = new Signal<Died>();
  readonly respawned = new Signal<Respawned>();
  readonly progressChanged = new Signal<Progress>();
  readonly leveledUp = new Signal<number>();
  readonly statsChanged = new Signal<void>();
  readonly lootReceived = new Signal<LootReceived>();
  readonly inventoryChanged = new Signal<void>();
  readonly equipResult = new Signal<EquipResult>();

  private readonly readyAt = new Map<number, number>();
  private globalReadyAt = 0;
  private respawnAt = 0;

  constructor(private readonly now: () => number) {}

  /** 스킬을 다시 쓸 수 있을 때까지 남은 ms (스킬 쿨다운 · 글로벌 쿨다운 중 긴 것). */
  cooldownOf(skillId: number): number {
    return Math.max(this.remaining(this.readyAt.get(skillId) ?? 0), this.globalCooldown);
  }

  /** 글로벌 쿨다운 남은 ms. */
  get globalCooldown(): number {
    return this.remaining(this.globalReadyAt);
  }

  /** 부활할 수 있을 때까지 남은 ms (죽어 있지 않으면 0). */
  get respawnIn(): number {
    return this.isDead ? this.remaining(this.respawnAt) : 0;
  }

  /** @internal */
  reset(): void {
    this.targetId = this.targetKind = this.targetHp = this.targetMaxHp = 0;
    this.isDead = false;
  }

  /** @internal */
  vitals(m: Vitals): void {
    this.hp = m.hp;
    this.maxHp = m.maxHp;
    this.vitalsChanged.emit();
  }

  /** @internal */
  target(m: TargetInfo): void {
    this.targetId = m.targetId;
    this.targetKind = m.kind;
    this.targetHp = m.hp;
    this.targetMaxHp = m.maxHp;
    this.targetChanged.emit();
  }

  /** @internal */
  result(m: SkillResult): void {
    if (m.cooldownMs > 0) this.readyAt.set(m.skillId, this.now() + m.cooldownMs);
    if (m.globalCooldownMs > 0) this.globalReadyAt = this.now() + m.globalCooldownMs;
    this.skillResult.emit(m);
  }

  /** @internal */
  hit(m: CombatEvent): void {
    this.combatEvent.emit(m);
  }

  /** @internal */
  death(m: Died): void {
    this.isDead = true;
    this.hp = 0;
    this.respawnAt = this.now() + m.respawnMs;
    this.vitalsChanged.emit();
    this.died.emit(m);
  }

  /** @internal */
  revive(m: Respawned): void {
    this.isDead = false;
    this.hp = m.hp;
    this.maxHp = m.maxHp;
    this.vitalsChanged.emit();
    this.respawned.emit(m);
  }

  /** @internal */
  progress(m: Progress): void {
    const leveled = m.level > this.level && m.gained > 0;
    this.level = m.level;
    this.exp = m.exp;
    this.expToNext = m.expToNext;
    this.progressChanged.emit(m);
    if (leveled) this.leveledUp.emit(m.level);
  }

  /** @internal */
  stats(m: Stats): void {
    this.maxHp = m.maxHp;
    this.attack = m.attack;
    this.defense = m.defense;
    this.statsChanged.emit();
  }

  /** @internal */
  loot(m: LootReceived): void {
    this.lootReceived.emit(m);
  }

  /** @internal */
  inventory(m: Inventory): void {
    this.gold = m.gold;
    this.items.clear();
    for (const stack of m.items) this.items.set(stack.itemId, stack.count);
    this.equipped.clear();
    for (const item of m.equipped) this.equipped.set(item.slot, item.itemId);
    this.inventoryChanged.emit();
  }

  /** @internal */
  equip(m: EquipResult): void {
    this.equipResult.emit(m);
  }

  private remaining(at: number): number {
    return Math.max(0, at - this.now());
  }

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(Vitals, (m) => this.vitals(m));
    route(TargetInfo, (m) => this.target(m));
    route(SkillResult, (m) => this.result(m));
    route(CombatEvent, (m) => this.hit(m));
    route(Died, (m) => this.death(m));
    route(Respawned, (m) => this.revive(m));
    route(Progress, (m) => this.progress(m));
    route(Stats, (m) => this.stats(m));
    route(LootReceived, (m) => this.loot(m));
    route(Inventory, (m) => this.inventory(m));
    route(EquipResult, (m) => this.equip(m));
  }

  /** 스킬 순번 (1부터, 0 은 건너뛴다). */
  nextSkillSeq(): number {
    this.skillSeq = (this.skillSeq % 0xffff) + 1;
    return this.skillSeq;
  }
}

type Self = WorldSender & { readonly combat: WorldCombat };

/** 타깃 · 스킬 · 부활 · 장비 요청 — WorldConnection 의 메서드가 된다 (connection.useSkill(…)). 답은 combat 의 신호로 온다. */
export const combatRequests = {
  /** 타깃을 고른다 (0 = 풀기). 서버가 확인하면 combat.targetChanged. */
  selectTarget(this: Self, entityId: number): boolean {
    return this.send(TargetSelect, { targetId: entityId });
  },

  /** 스킬을 쓴다 (targetId 0 = 지금 타깃). 결과는 combat.skillResult (같은 순번). 순번을 돌려준다 — 연결이 없으면 0. */
  useSkill(this: Self, skillId: number, targetId = 0): number {
    const seq = this.combat.nextSkillSeq();
    return this.send(UseSkill, { seq, skillId, targetId }) ? seq : 0;
  },

  /** 죽은 뒤 부활한다 (combat.respawnIn 이 0 이 된 뒤). */
  respawn(this: Self): boolean {
    return this.send(Respawn, { point: 0 });
  },

  /** 가방의 아이템을 낀다. 결과는 combat.equipResult. */
  equip(this: Self, itemId: number): boolean {
    return this.send(Equip, { itemId });
  },

  /** 장비 칸(WorldEquipSlots)을 비운다. */
  unequip(this: Self, slot: number): boolean {
    return this.send(Unequip, { slot });
  },
};
