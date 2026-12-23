/**
 * 보이는 엔터티 표 (보간) · 내 캐릭터 이동 예측 — C# Neo.Client.World 의 WorldEntities · MovementPredictor 와 같은 동작. 엔진 무관.
 */
import {
  type AoiUpdate,
  type EntityInfos,
  type EntitySnapshot,
  type EntityState,
  q16,
  type ZoneInfo,
} from "@neo/world-protocol";

/** 엔터티 종류 (EntityState.kind). */
export const WorldEntityKinds = { player: 1, npc: 2, gold: 3, monster: 4 } as const;

const capacity = 16;

/** 보이는 엔터티 하나: 마지막 값과 보간용 위치 기록. */
export class WorldEntity {
  kind = 0;
  /** 서버가 마지막으로 알려 준 위치 (m). */
  x = 0;
  z = 0;
  /** 방향 (360도 / 256). */
  yaw = 0;
  hpPct = 0;
  anim = 0;
  /** 이름 — 캐릭터 이름 · 몬스터 이름 (서버가 알려 주기 전이면 빈 문자열). */
  name = "";
  /** 몬스터 종류 (서버 설정의 몬스터 Id). 몬스터가 아니면 0. */
  type = 0;
  /** 플레이어 레벨 (몬스터는 0). */
  level = 0;
  /** 낀 무기 · 갑옷 아이템 ID (없으면 0). */
  weapon = 0;
  armor = 0;
  /** 마지막으로 바뀐 틱. */
  lastTick = 0;
  /** @internal 존 서버가 바뀐 뒤 새 서버가 아직 다시 보내지 않았다. */
  stale = false;
  private readonly ticks: number[] = [];
  private readonly xs: number[] = [];
  private readonly zs: number[] = [];

  constructor(readonly id: number) {}

  /** 방향 (라디안). */
  get yawRadians(): number {
    return (this.yaw / 256) * Math.PI * 2;
  }

  /** @internal */
  record(tick: number, x: number, z: number): void {
    // 한동안 멈춰 있던 엔터티: 바로 앞 틱에 예전 위치를 넣는다 (긴 구간을 천천히 미끄러지지 않게)
    if (this.ticks.length > 0 && tick > this.lastTick + 1) this.push(tick - 1, this.x, this.z);
    this.push(tick, x, z);
    this.x = x;
    this.z = z;
    this.lastTick = tick;
  }

  private push(tick: number, x: number, z: number): void {
    const last = this.ticks.length - 1;
    if (last >= 0 && (this.ticks[last] ?? 0) >= tick) {
      this.xs[last] = x;
      this.zs[last] = z;
      return;
    }
    this.ticks.push(tick);
    this.xs.push(x);
    this.zs.push(z);
    if (this.ticks.length > capacity) {
      this.ticks.shift();
      this.xs.shift();
      this.zs.shift();
    }
  }

  /** renderTick(소수 틱) 때의 위치 — 받은 두 값 사이를 선형 보간 (마지막 값 뒤면 마지막 값). */
  sample(renderTick: number): { x: number; z: number } {
    const n = this.ticks.length;
    const t0 = this.ticks[0];
    if (n === 0 || t0 === undefined) return { x: this.x, z: this.z };
    if (renderTick <= t0) return { x: this.xs[0] ?? this.x, z: this.zs[0] ?? this.z };
    for (let i = 1; i < n; i++) {
      const ta = this.ticks[i - 1] ?? 0;
      const tb = this.ticks[i] ?? 0;
      if (renderTick <= tb) {
        const t = (renderTick - ta) / (tb - ta);
        const xa = this.xs[i - 1] ?? 0;
        const za = this.zs[i - 1] ?? 0;
        return { x: xa + ((this.xs[i] ?? 0) - xa) * t, z: za + ((this.zs[i] ?? 0) - za) * t };
      }
    }
    return { x: this.x, z: this.z };
  }
}

/** AOI 엔터티 표: AoiUpdate · EntitySnapshot 을 적용하고, 서버 틱 시계를 어림해 조금 과거를 보간해 그린다. */
export class WorldEntities {
  /** 얼마나 과거를 그릴지 (틱). 기본 2 = 20Hz 에서 100ms. */
  interpolationDelayTicks = 2;
  width = 1;
  height = 1;
  tickRate = 20;
  /** 마지막으로 받은 서버 틱. */
  latestTick = 0;
  private readonly map = new Map<number, WorldEntity>();
  private tickOffset = Number.NaN;
  private staleUntil?: number;
  private readonly appeared = new Set<(entity: WorldEntity) => void>();
  private readonly disappeared = new Set<(entity: WorldEntity) => void>();
  private readonly infoChanged = new Set<(entity: WorldEntity) => void>();

  constructor(private readonly now: () => number = () => performance.now()) {}

  get all(): ReadonlyMap<number, WorldEntity> {
    return this.map;
  }

  get(id: number): WorldEntity | undefined {
    return this.map.get(id);
  }

  /** 시야에 들어왔다. 돌려준 함수로 뗀다. */
  onAppeared(handler: (entity: WorldEntity) => void): () => void {
    this.appeared.add(handler);
    return () => this.appeared.delete(handler);
  }

  /** 시야에서 나갔다 · 사라졌다. */
  onDisappeared(handler: (entity: WorldEntity) => void): () => void {
    this.disappeared.add(handler);
    return () => this.disappeared.delete(handler);
  }

  /** 겉모습(이름 · 종류 · 레벨 · 장비)을 받았다 · 바뀌었다. onAppeared 바로 뒤에 온다. */
  onInfoChanged(handler: (entity: WorldEntity) => void): () => void {
    this.infoChanged.add(handler);
    return () => this.infoChanged.delete(handler);
  }

  decodeX(q: number): number {
    return q16.decode(q, 0, this.width);
  }

  decodeZ(q: number): number {
    return q16.decode(q, 0, this.height);
  }

  /** 지금 그릴 서버 틱 (소수). */
  get renderTick(): number {
    if (Number.isNaN(this.tickOffset)) return this.latestTick;
    return (this.now() / 1000) * this.tickRate + this.tickOffset - this.interpolationDelayTicks;
  }

  /** 지금 그릴 위치 (보간). */
  renderPosition(id: number): { x: number; z: number } | undefined {
    return this.map.get(id)?.sample(this.renderTick);
  }

  /** 새 존 — 표를 비운다. */
  reset(zone: ZoneInfo): void {
    this.clear();
    this.width = Math.max(1, zone.width);
    this.height = Math.max(1, zone.height);
    this.tickRate = Math.max(1, zone.tickRate);
    this.tickOffset = Number.NaN;
  }

  /**
   * @internal 걸어서 다른 서버의 이웃 존으로 넘어갔다 (심리스): 표는 그대로 두고, 새 서버가 1초 안에 다시 보내지 않은 것만 지운다.
   */
  continue(): void {
    for (const entity of this.map.values()) entity.stale = true;
    this.staleUntil = this.now() + 1_000;
  }

  private removeStale(): void {
    if (this.staleUntil === undefined || this.now() < this.staleUntil) return;
    this.staleUntil = undefined;
    for (const entity of [...this.map.values()]) {
      if (!entity.stale) continue;
      this.map.delete(entity.id);
      for (const h of this.disappeared) h(entity);
    }
  }

  clear(): void {
    this.staleUntil = undefined;
    const gone = [...this.map.values()];
    this.map.clear();
    for (const entity of gone) for (const h of this.disappeared) h(entity);
  }

  applyUpdate(update: AoiUpdate): void {
    this.observe(update.tick);
    for (const id of update.disappear) {
      const entity = this.map.get(id);
      if (!entity) continue;
      this.map.delete(id);
      for (const h of this.disappeared) h(entity);
    }
    for (const state of update.appear) this.upsert(state, update.tick);
    this.removeStale();
    for (const delta of update.updates) {
      const entity = this.map.get(delta.id);
      if (!entity) continue;
      if (delta.x !== undefined || delta.z !== undefined) {
        entity.record(
          update.tick,
          delta.x !== undefined ? this.decodeX(delta.x) : entity.x,
          delta.z !== undefined ? this.decodeZ(delta.z) : entity.z,
        );
      }
      if (delta.yaw !== undefined) entity.yaw = delta.yaw;
      if (delta.hpPct !== undefined) entity.hpPct = delta.hpPct;
      if (delta.anim !== undefined) entity.anim = delta.anim;
    }
  }

  applyInfos(infos: EntityInfos): void {
    for (const info of infos.entities) {
      const entity = this.map.get(info.id);
      if (!entity) continue;
      entity.type = info.type;
      entity.level = info.level;
      entity.name = info.name;
      entity.weapon = info.weapon;
      entity.armor = info.armor;
      for (const h of this.infoChanged) h(entity);
    }
  }

  applySnapshot(snapshot: EntitySnapshot): void {
    this.observe(snapshot.tick);
    for (const state of snapshot.entities) this.upsert(state, snapshot.tick);
  }

  private upsert(state: EntityState, tick: number): void {
    let entity = this.map.get(state.id);
    const isNew = !entity;
    if (!entity) {
      entity = new WorldEntity(state.id);
      this.map.set(state.id, entity);
    }
    entity.stale = false;
    entity.kind = state.kind;
    entity.yaw = state.yaw;
    entity.hpPct = state.hpPct;
    entity.anim = state.anim;
    entity.record(tick, this.decodeX(state.x), this.decodeZ(state.z));
    if (isNew) for (const h of this.appeared) h(entity);
  }

  private observe(tick: number): void {
    if (tick > this.latestTick) this.latestTick = tick;
    const offset = tick - (this.now() / 1000) * this.tickRate;
    this.tickOffset =
      Number.isNaN(this.tickOffset) || offset > this.tickOffset
        ? offset
        : this.tickOffset + (offset - this.tickOffset) * 0.05;
  }
}

/** 내 캐릭터 이동 예측 · 보정 (서버가 고치면 서버 위치로, 확인 안 된 입력은 버린다). */
export class MovementPredictor {
  /** 예측한 내 위치 (m). */
  x = 0;
  z = 0;
  /** 서버가 확인한 마지막 위치. */
  confirmedX = 0;
  confirmedZ = 0;
  /** 서버가 고친 횟수. */
  corrections = 0;
  private pendingSeqs: number[] = [];
  private seq = 0;

  get pending(): number {
    return this.pendingSeqs.length;
  }

  reset(x: number, z: number): void {
    this.x = this.confirmedX = x;
    this.z = this.confirmedZ = z;
    this.pendingSeqs = [];
  }

  /** 새 입력: 위치를 바로 반영하고 순번(MoveInput.seq)을 돌려준다. */
  predict(x: number, z: number): number {
    this.x = x;
    this.z = z;
    this.seq = (this.seq + 1) & 0xffff;
    this.pendingSeqs.push(this.seq);
    if (this.pendingSeqs.length > 256) this.pendingSeqs.shift();
    return this.seq;
  }

  acknowledge(seq: number, x: number, z: number, corrected: boolean): void {
    // u16 순번 비교 (넘침 고려)
    while (this.pendingSeqs.length > 0 && (((this.pendingSeqs[0] ?? 0) - seq) << 16) >> 16 <= 0) {
      this.pendingSeqs.shift();
    }
    this.confirmedX = x;
    this.confirmedZ = z;
    if (corrected) {
      this.corrections++;
      this.pendingSeqs = [];
      this.x = x;
      this.z = z;
    }
  }
}
