/**
 * 내 파티 (C# Neo.Client.World WorldParty 와 같다): 파티원 · 파티장 · 분배 규칙 · 파티원 위치/HP(다른 존 · 서버도) · 받은 초대.
 * 존 이동 · 재접속 뒤에도 서버가 PartyState 를 다시 보내 그대로 이어진다.
 */
import {
  PartyInvite,
  PartyInvited,
  PartyKick,
  PartyLeave,
  type PartyMember,
  type PartyMemberVitals,
  PartyPromote,
  PartyRespond,
  PartyResult,
  PartySetLoot,
  PartyState,
  PartyVitals,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldChatChannels } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export {
  WorldPartyActions,
  WorldPartyLootRules,
  WorldPartyResultCodes,
} from "./generated/constants.g";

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

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(PartyState, (m) => this.state(m));
    route(PartyVitals, (m) => this.memberVitals(m));
    route(PartyInvited, (m) => this.invite(m));
    route(PartyResult, (m) => this.result.emit(m));
  }
}

type Self = WorldSender & { readonly party: WorldParty };

/** 파티 요청 — WorldConnection 의 메서드가 된다 (connection.inviteToParty(…)). 답은 party 의 신호로 온다. */
export const partyRequests = {
  /** 파티원 모두에게 말한다 (다른 서버의 파티원도). 파티가 없으면 chatRejected 로 noParty. */
  sayToParty(this: Self, text: string): boolean {
    return this.chat(WorldChatChannels.party, text);
  },

  /** 캐릭터 이름으로 파티에 초대한다 (파티가 있으면 파티장만). 결과는 party.result (invite). */
  inviteToParty(this: Self, characterName: string): boolean {
    return this.send(PartyInvite, { target: characterName });
  },

  /** 받은 초대(party.invites 의 fromId)에 답한다. 수락하면 party.changed. */
  respondPartyInvite(this: Self, fromId: string, accept: boolean): boolean {
    this.party.forget(fromId);
    return this.send(PartyRespond, { from: fromId, accept });
  },

  /** 파티를 떠난다 (파티장이면 다음 사람이 파티장, 둘만 남았으면 해산). */
  leaveParty(this: Self): boolean {
    return this.send(PartyLeave, {});
  },

  /** 파티원을 내보낸다 (파티장만). */
  kickFromParty(this: Self, characterId: string): boolean {
    return this.send(PartyKick, { memberId: characterId });
  },

  /** 파티장을 넘긴다 (파티장만). */
  promoteToLeader(this: Self, characterId: string): boolean {
    return this.send(PartyPromote, { memberId: characterId });
  },

  /** 분배 규칙(WorldPartyLootRules)을 바꾼다 (파티장만). */
  setPartyLootRule(this: Self, rule: number): boolean {
    return this.send(PartySetLoot, { rule });
  },
};
