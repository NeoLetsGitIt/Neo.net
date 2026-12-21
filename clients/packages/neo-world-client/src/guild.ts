/**
 * 내 길드 (C# Neo.Client.World WorldGuild 와 같다): 길드원 · 등급 · 접속 상태 · 금고 · 받은 초대.
 * 길드는 DB 에 남으므로 존 이동 · 재접속 · 다시 입장해도 서버가 GuildState 를 다시 보낸다.
 */
import type {
  GuildBank,
  GuildInvited,
  GuildMemberInfo,
  GuildPresence,
  GuildResult,
  GuildState,
} from "@neo/world-protocol";
import { Signal } from "./combat";

/** GuildMemberInfo.rank — 서버 GuildRanks 와 같다 (작을수록 높다). */
export const WorldGuildRanks = {
  master: 1,
  officer: 2,
  member: 3,
} as const;

/** GuildResult.action — 서버 GuildActions 와 같다. */
export const WorldGuildActions = {
  create: 1,
  invite: 2,
  respond: 3,
  leave: 4,
  kick: 5,
  setRank: 6,
  transfer: 7,
  disband: 8,
  deposit: 9,
  withdraw: 10,
} as const;

/** GuildResult.code — 서버 GuildResultCodes 와 같다. */
export const WorldGuildResultCodes = {
  ok: 0,
  notFound: 1,
  alreadyInGuild: 2,
  notInGuild: 3,
  noPermission: 4,
  full: 5,
  noInvite: 6,
  /** 상대가 초대를 거절했다 (초대한 사람에게 오는 알림 — name 이 상대). */
  declined: 7,
  self: 8,
  busy: 9,
  nameTaken: 10,
  invalidName: 11,
  notEnoughGold: 12,
  invalidRank: 13,
  /** 길드장은 다른 길드원이 있으면 떠날 수 없다 — 먼저 넘긴다. */
  masterMustTransfer: 14,
  /** 해산하려면 금고가 비어 있어야 한다. */
  bankNotEmpty: 15,
  unavailable: 16,
  loading: 17,
  invalidAmount: 18,
} as const;

export class WorldGuild {
  /** 길드 ID (없으면 빈 문자열). */
  guildId = "";
  name = "";
  /** 길드 금고 골드 (원장). */
  bank = 0;
  /** 길드원 (들어온 순서, 나 포함). online 은 presenceChanged 로 고쳐진다. */
  members: GuildMemberInfo[] = [];
  /** 받은 초대 (답하거나 수명이 지나면 서버가 버린다). */
  invites: GuildInvited[] = [];

  /** 길드가 바뀌었다 (들어감 · 나감 · 길드원 · 등급). */
  readonly changed = new Signal<void>();
  /** 길드원이 접속 · 퇴장했다. */
  readonly presenceChanged = new Signal<GuildPresence>();
  /** 금고가 바뀌었다 (누가 · 얼마). */
  readonly bankChanged = new Signal<GuildBank>();
  /** 초대를 받았다. */
  readonly invited = new Signal<GuildInvited>();
  /** 요청 결과 · 알림 (WorldGuildActions · WorldGuildResultCodes — 거절 · 강퇴 알림도). */
  readonly result = new Signal<GuildResult>();

  get inGuild(): boolean {
    return this.guildId.length > 0;
  }

  member(characterId: string): GuildMemberInfo | undefined {
    return this.members.find((m) => m.id === characterId);
  }

  /** 그 캐릭터의 등급 (길드에 없으면 0). */
  rankOf(characterId: string): number {
    return this.member(characterId)?.rank ?? 0;
  }

  /** @internal */
  state(state: GuildState): void {
    this.guildId = state.guildId;
    this.name = state.name;
    this.bank = state.bank;
    this.members = [...state.members];
    if (this.inGuild) this.invites = []; // 들어갔다 — 남은 초대는 쓸 수 없다
    this.changed.emit();
  }

  /** @internal */
  presence(presence: GuildPresence): void {
    this.members = this.members.map((m) =>
      m.id === presence.id ? { ...m, online: presence.online } : m,
    );
    this.presenceChanged.emit(presence);
  }

  /** @internal */
  bankUpdate(bank: GuildBank): void {
    this.bank = bank.gold;
    this.bankChanged.emit(bank);
  }

  /** @internal */
  invite(invited: GuildInvited): void {
    this.invites = [...this.invites.filter((i) => i.guildId !== invited.guildId), invited];
    this.invited.emit(invited);
  }

  /** @internal */
  forget(guildId: string): void {
    this.invites = this.invites.filter((i) => i.guildId !== guildId);
  }
}
