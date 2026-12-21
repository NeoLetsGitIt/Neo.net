/**
 * 내 퀘스트 (C# Neo.Client.World WorldQuests 와 같다): 정의 전체(QuestCatalog — 입장 때 한 번) · 진행 중 · 끝낸 횟수 · NPC · 대화.
 * 진행은 서버가 보낸다 (처치 · 드롭 · 대화 · 거래) — 클라이언트는 talkToNpc · 받기 · 버리기 · 반납만 보낸다.
 */
import type {
  QuestCatalog,
  QuestCompleted,
  QuestDialog,
  QuestInfo,
  QuestLog,
  QuestNpcInfo,
  QuestObjectiveInfo,
  QuestResult,
  QuestRewardInfo,
  QuestUpdated,
} from "@neo/world-protocol";
import { Signal } from "./combat";

/** QuestObjectiveInfo.kind — 서버 QuestObjectiveKinds 와 같다. */
export const WorldQuestObjectiveKinds = {
  /** 몬스터 처치 (target = 몬스터 종류). */
  kill: 1,
  /** 아이템 모으기 (target = 아이템 ID, 반납할 때 낸다). */
  collect: 2,
  /** NPC 와 대화 (target = NPC ID). */
  talk: 3,
} as const;

/** QuestEntry.state · QuestUpdated.state — 서버 QuestStates 와 같다. */
export const WorldQuestStates = {
  none: 0,
  active: 1,
  /** 목표를 다 채웠다 — 반납 NPC 에게. */
  ready: 2,
  completed: 3,
} as const;

/** QuestResult.action — 서버 QuestActions 와 같다. */
export const WorldQuestActions = {
  accept: 1,
  abandon: 2,
  turnIn: 3,
  talk: 4,
} as const;

/** QuestResult.code — 서버 QuestResultCodes 와 같다. */
export const WorldQuestResultCodes = {
  ok: 0,
  unknownQuest: 1,
  unknownNpc: 2,
  tooFar: 3,
  levelTooLow: 4,
  prerequisite: 5,
  alreadyActive: 6,
  alreadyCompleted: 7,
  notActive: 8,
  notReady: 9,
  logFull: 10,
  bagFull: 11,
  loading: 12,
  failed: 13,
  /** 이 서버는 퀘스트를 하지 않는다. */
  unavailable: 14,
  notOwned: 15,
  /** 같은 퀘스트를 반납하는 중이다. */
  busy: 16,
} as const;

/** 퀘스트 정의 하나 (QuestCatalog 를 퀘스트별로 묶은 것). */
export interface WorldQuestDefinition {
  info: QuestInfo;
  /** 목표 (index 순서 — 진행 수 counts 와 같은 순서). */
  objectives: QuestObjectiveInfo[];
  rewards: QuestRewardInfo[];
}

/** 진행 중인 퀘스트 하나. */
export interface WorldQuestProgress {
  id: number;
  /** WorldQuestStates (active · ready). */
  state: number;
  /** 목표별 진행 수 (4개). */
  counts: [number, number, number, number];
}

export class WorldQuests {
  /** 퀘스트 정의 (ID → 정의). */
  readonly definitions = new Map<number, WorldQuestDefinition>();
  /** 퀘스트 NPC (모든 맵 — npcsOn). */
  npcs: QuestNpcInfo[] = [];
  /** 진행 중 (ID → 진행). */
  readonly active = new Map<number, WorldQuestProgress>();
  /** 끝낸 횟수 (ID → 횟수). */
  readonly completed = new Map<number, number>();
  /** 마지막으로 연 NPC 대화 (talkToNpc 의 답). */
  dialog?: QuestDialog;

  /** 정의 · NPC 가 왔다 (입장 · 재접속). */
  readonly catalogChanged = new Signal<void>();
  /** 진행 중 · 끝낸 것이 바뀌었다. */
  readonly changed = new Signal<void>();
  /** 퀘스트 하나의 진행이 바뀌었다. */
  readonly updated = new Signal<QuestUpdated>();
  /** NPC 대화가 열렸다 — 받을 수 있는 것(offers) · 반납할 수 있는 것(turnIns). */
  readonly dialogOpened = new Signal<QuestDialog>();
  /** 요청 결과 (WorldQuestActions · WorldQuestResultCodes). */
  readonly result = new Signal<QuestResult>();
  /** 반납했다 — 받은 경험치 · 골드 · 아이템 (가방 · 레벨은 combat 으로 따로 온다). */
  readonly questCompleted = new Signal<QuestCompleted>();

  find(questId: number): WorldQuestDefinition | undefined {
    return this.definitions.get(questId);
  }

  findNpc(npcId: number): QuestNpcInfo | undefined {
    return this.npcs.find((n) => n.id === npcId);
  }

  /** 그 맵의 NPC (그릴 것). */
  npcsOn(mapId: number): QuestNpcInfo[] {
    return this.npcs.filter((n) => n.mapId === mapId);
  }

  /** WorldQuestStates — 끝냈고 진행 중이 아니면 completed, 모르면 none. */
  stateOf(questId: number): number {
    const progress = this.active.get(questId);
    if (progress) return progress.state;
    return this.completed.has(questId) ? WorldQuestStates.completed : WorldQuestStates.none;
  }

  timesCompleted(questId: number): number {
    return this.completed.get(questId) ?? 0;
  }

  /** 대화 창을 닫는다 (클라이언트 쪽 상태만). */
  closeDialog(): void {
    this.dialog = undefined;
  }

  /** @internal */
  catalog(catalog: QuestCatalog): void {
    this.definitions.clear();
    for (const info of catalog.quests)
      this.definitions.set(info.id, { info, objectives: [], rewards: [] });
    for (const objective of catalog.objectives)
      this.definitions.get(objective.questId)?.objectives.push(objective);
    for (const reward of catalog.rewards)
      this.definitions.get(reward.questId)?.rewards.push(reward);
    for (const quest of this.definitions.values())
      quest.objectives.sort((a, b) => a.index - b.index);
    this.npcs = [...catalog.npcs];
    this.catalogChanged.emit();
  }

  /** @internal */
  log(log: QuestLog): void {
    this.active.clear();
    this.completed.clear();
    for (const e of log.active)
      this.active.set(e.id, { id: e.id, state: e.state, counts: [e.p0, e.p1, e.p2, e.p3] });
    for (const done of log.completed) this.completed.set(done.id, done.times);
    this.changed.emit();
  }

  /** @internal */
  update(u: QuestUpdated): void {
    if (u.state === WorldQuestStates.none) this.active.delete(u.id);
    else if (u.state === WorldQuestStates.completed) {
      this.active.delete(u.id);
      this.completed.set(u.id, this.timesCompleted(u.id) + 1);
    } else this.active.set(u.id, { id: u.id, state: u.state, counts: [u.p0, u.p1, u.p2, u.p3] });
    this.updated.emit(u);
    this.changed.emit();
  }

  /** @internal */
  openDialog(dialog: QuestDialog): void {
    this.dialog = dialog;
    this.dialogOpened.emit(dialog);
  }
}
