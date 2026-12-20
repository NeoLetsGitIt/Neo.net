/**
 * 내 파티 (C# Neo.Client.World WorldParty 와 같다): 파티원 · 파티장 · 분배 규칙 · 파티원 위치/HP(다른 존 · 서버도) · 받은 초대.
 * 존 이동 · 재접속 뒤에도 서버가 PartyState 를 다시 보내 그대로 이어진다.
 */
import type {
  PartyInvited,
  PartyMember,
  PartyMemberVitals,
  PartyResult,
  PartyState,
  PartyVitals,
} from "@neo/world-protocol";
import { Signal } from "./combat";

/** PartyResult.action — 서버 PartyActions 와 같다. */
export const WorldPartyActions = {
  invite: 1,
  respond: 2,
  leave: 3,
  kick: 4,
  promote: 5,
  lootRule: 6,
  /** 파티 인스턴스(던전) 입장 — 출구에 들어갔을 때의 거절. */
  instance: 7,
} as const;

/** PartyResult.code — 서버 PartyResultCodes 와 같다. */
export const WorldPartyResultCodes = {
  ok: 0,
  notFound: 1,
  alreadyInParty: 2,
  full: 3,
  notLeader: 4,
  noInvite: 5,
  notInParty: 6,
  /** 상대가 초대를 거절했다 (초대한 사람에게 오는 알림 — name 이 상대). */
  declined: 7,
  self: 8,
  busy: 9,
  invalidRule: 10,
  /** 인스턴스: 파티가 있어야 한다. */
  needParty: 11,
  /** 인스턴스: 파티장이 먼저 들어가야 한다. */
  leaderFirst: 12,
  /** 인스턴스: 레벨이 모자란다. */
  levelTooLow: 13,
  /** 인스턴스를 띄울 서버가 없다. */
  noServer: 14,
} as const;

/** 분배 규칙 (PartyState.lootRule). */
export const WorldPartyLootRules = {
  /** 잡은 사람이 모두. */
  freeForAll: 1,
  /** 골드는 나누고, 아이템은 차례대로. */
  roundRobin: 2,
} as const;

export class WorldParty {
  /** 파티 ID (없으면 빈 문자열). */
  partyId = "";
  /** 파티장 캐릭터 ID. */
  leaderId = "";
  /** WorldPartyLootRules. */
  lootRule = 0;
  /** 파티원 (들어온 순서, 나 포함). */
  members: PartyMember[] = [];
  /** 받은 초대 (답하거나 수명이 지나면 서버가 버린다). */
  invites: PartyInvited[] = [];
  private readonly vitalsById = new Map<string, PartyMemberVitals>();

  /** 파티가 바뀌었다 (들어감 · 나감 · 파티원 · 파티장 · 분배 규칙). */
  readonly changed = new Signal<void>();
  /** 파티원 위치 · HP 가 왔다. */
  readonly vitalsChanged = new Signal<void>();
  /** 초대를 받았다. */
  readonly invited = new Signal<PartyInvited>();
  /** 요청 결과 · 알림 (WorldPartyActions · WorldPartyResultCodes — 강퇴 · 거절 · 인스턴스 입장 거절도). */
  readonly result = new Signal<PartyResult>();

  get inParty(): boolean {
    return this.partyId.length > 0;
  }

  isLeader(characterId: string): boolean {
    return this.inParty && this.leaderId === characterId;
  }

  /** 파티원(나 말고)의 마지막 위치 · HP. 같은 존이 아니면 mapId · instance 로 어디 있는지 안다. */
  vitals(characterId: string): PartyMemberVitals | undefined {
    return this.vitalsById.get(characterId);
  }

  /** @internal */
  state(state: PartyState): void {
    this.partyId = state.partyId;
    this.leaderId = state.leaderId;
    this.lootRule = state.lootRule;
    this.members = [...state.members];
    const keep = new Set(state.members.map((m) => m.id));
    for (const id of [...this.vitalsById.keys()]) if (!keep.has(id)) this.vitalsById.delete(id);
    if (this.inParty) this.invites = []; // 들어갔다 — 남은 초대는 쓸 수 없다
    this.changed.emit();
  }

  /** @internal */
  memberVitals(vitals: PartyVitals): void {
    for (const member of vitals.members) this.vitalsById.set(member.id, member);
    this.vitalsChanged.emit();
  }

  /** @internal */
  invite(invited: PartyInvited): void {
    this.invites = [...this.invites.filter((i) => i.fromId !== invited.fromId), invited];
    this.invited.emit(invited);
  }

  /** @internal */
  forget(fromId: string): void {
    this.invites = this.invites.filter((i) => i.fromId !== fromId);
  }
}
