/**
 * 내 퀘스트 (C# Neo.Client.World WorldQuests 와 같다): 정의 전체(QuestCatalog — 입장 때 한 번) · 진행 중 · 끝낸 횟수 · NPC · 대화.
 * 진행은 서버가 보낸다 (처치 · 드롭 · 대화 · 거래) — 클라이언트는 talkToNpc · 받기 · 버리기 · 반납만 보낸다.
 */
import {
  QuestAbandon,
  QuestAccept,
  QuestCatalog,
  QuestCompleted,
  QuestDialog,
  type QuestInfo,
  QuestLog,
  type QuestNpcInfo,
  type QuestObjectiveInfo,
  QuestResult,
  type QuestRewardInfo,
  QuestTalk,
  QuestTurnIn,
  QuestUpdated,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldQuestStates } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export {
  WorldQuestActions,
  WorldQuestObjectiveKinds,
  WorldQuestResultCodes,
  WorldQuestStates,
} from "./generated/constants.g";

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

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(QuestCatalog, (m) => this.catalog(m));
    route(QuestLog, (m) => this.log(m));
    route(QuestUpdated, (m) => this.update(m));
    route(QuestDialog, (m) => this.openDialog(m));
    route(QuestResult, (m) => this.result.emit(m));
    route(QuestCompleted, (m) => this.questCompleted.emit(m));
  }
}

type Self = WorldSender & { readonly quests: WorldQuests };

/** 퀘스트 요청 — WorldConnection 의 메서드가 된다 (connection.acceptQuest(…)). 답은 quests 의 신호로 온다. */
export const questsRequests = {
  /** 퀘스트 NPC 에게 말한다 (같은 맵 · 가까이): 대화 목표가 오르고 quests.dialogOpened. */
  talkToNpc(this: Self, npcId: number): boolean {
    return this.send(QuestTalk, { npcId });
  },

  /** 퀘스트를 받는다 (주는 NPC 근처). 결과는 quests.result (accept). */
  acceptQuest(this: Self, questId: number): boolean {
    return this.send(QuestAccept, { questId });
  },

  /** 진행 중인 퀘스트를 버린다. */
  abandonQuest(this: Self, questId: number): boolean {
    return this.send(QuestAbandon, { questId });
  },

  /** 반납한다 (반납 NPC 근처, 목표를 다 채웠을 때) — 모은 아이템을 내고 보상을 받는다 (quests.questCompleted). */
  turnInQuest(this: Self, questId: number): boolean {
    return this.send(QuestTurnIn, { questId });
  },
};
