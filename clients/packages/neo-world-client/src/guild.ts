/**
 * 내 길드 (C# Neo.Client.World WorldGuild 와 같다): 길드원 · 등급 · 접속 상태 · 금고 · 받은 초대.
 * 길드는 DB 에 남으므로 존 이동 · 재접속 · 다시 입장해도 서버가 GuildState 를 다시 보낸다.
 */
import {
  GuildBank,
  GuildCreate,
  GuildDeposit,
  GuildDisband,
  GuildInvite,
  GuildInvited,
  GuildKick,
  GuildLeave,
  type GuildMemberInfo,
  GuildPresence,
  GuildRespond,
  GuildResult,
  GuildSetRank,
  GuildState,
  GuildTransfer,
  GuildWithdraw,
} from "@neo/world-protocol";
import { Signal } from "./combat";
import { WorldChatChannels } from "./generated/constants.g";
import type { WorldRoute, WorldSender } from "./sender";

export { WorldGuildActions, WorldGuildRanks, WorldGuildResultCodes } from "./generated/constants.g";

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

  /** 받을 메시지를 연결한다 (WorldConnection 이 만들 때). */
  attach(route: WorldRoute): void {
    route(GuildState, (m) => this.state(m));
    route(GuildPresence, (m) => this.presence(m));
    route(GuildBank, (m) => this.bankUpdate(m));
    route(GuildInvited, (m) => this.invite(m));
    route(GuildResult, (m) => this.result.emit(m));
  }
}

type Self = WorldSender & { readonly guild: WorldGuild };

/** 길드 요청 — WorldConnection 의 메서드가 된다 (connection.createGuild(…)). 답은 guild 의 신호로 온다. */
export const guildRequests = {
  /** 길드원 모두에게 말한다 (다른 서버의 길드원도). 길드가 없으면 chatRejected 로 noGuild. */
  sayToGuild(this: Self, text: string): boolean {
    return this.chat(WorldChatChannels.guild, text);
  },

  /** 길드를 만든다 (이름은 월드에서 고유, 서버 설정의 비용을 원장에서 낸다). 결과는 guild.result (create). */
  createGuild(this: Self, name: string): boolean {
    return this.send(GuildCreate, { name });
  },

  /** 캐릭터 이름으로 길드에 초대한다 (간부 이상, 다른 서버의 캐릭터도). */
  inviteToGuild(this: Self, characterName: string): boolean {
    return this.send(GuildInvite, { target: characterName });
  },

  /** 받은 초대(guild.invites 의 guildId)에 답한다. */
  respondGuildInvite(this: Self, guildId: string, accept: boolean): boolean {
    this.guild.forget(guildId);
    return this.send(GuildRespond, { guildId, accept });
  },

  /** 길드를 떠난다 (길드장은 다른 길드원이 있으면 먼저 넘긴다). */
  leaveGuild(this: Self): boolean {
    return this.send(GuildLeave, {});
  },

  /** 길드원을 내보낸다 (자기보다 낮은 등급만). */
  kickFromGuild(this: Self, characterId: string): boolean {
    return this.send(GuildKick, { memberId: characterId });
  },

  /** 등급을 바꾼다 (길드장만 — officer · member). */
  setGuildRank(this: Self, characterId: string, rank: number): boolean {
    return this.send(GuildSetRank, { memberId: characterId, rank });
  },

  /** 길드장을 넘긴다 (길드장만 — 나는 간부가 된다). */
  transferGuild(this: Self, characterId: string): boolean {
    return this.send(GuildTransfer, { memberId: characterId });
  },

  /** 길드를 해산한다 (길드장만, 금고가 비어 있어야 한다). */
  disbandGuild(this: Self): boolean {
    return this.send(GuildDisband, {});
  },

  /** 길드 금고에 골드를 넣는다 (길드원 누구나). 모든 길드원에게 guild.bankChanged. */
  depositToGuild(this: Self, gold: number): boolean {
    return this.send(GuildDeposit, { gold });
  },

  /** 길드 금고에서 골드를 꺼낸다 (간부 이상). */
  withdrawFromGuild(this: Self, gold: number): boolean {
    return this.send(GuildWithdraw, { gold });
  },
};
