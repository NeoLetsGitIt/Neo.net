/**
 * 월드(MMORPG 존 서버) 클라이언트 — C# Neo.Client.World 와 같은 기능 (WebSocket 전용: 브라우저 · Cocos Creator · Node 22+).
 * 캐릭터 API(게이트웨이) → 입장(티켓 → 존 서버 WebSocket) → 메시지 처리기 · 보내기 도우미 · 존 이동 자동 처리 · 유예 안 재입장 · 왕복 시간 · 보간 · 이동 예측.
 */
import { ApiError, ApiResult, type NeoClient, type WalletDto } from "@neo/game-client";
import {
  AoiUpdate,
  AuctionBid,
  AuctionBuyout,
  AuctionCancel,
  AuctionCatalog,
  AuctionCreate,
  AuctionPage,
  AuctionResult,
  AuctionSearch,
  BorderCancel,
  BorderPrepare,
  ChatMessage,
  ChatResult,
  ChatSend,
  CombatEvent,
  codecsById,
  Died,
  Disconnect,
  decodeBody,
  Enter,
  EnterResult,
  EntityInfos,
  EntitySnapshot,
  type EntityState,
  Equip,
  EquipResult,
  encodeFrame,
  FrameDecoder,
  GoldPickup,
  GuildBank,
  GuildCreate,
  GuildDeposit,
  GuildDisband,
  GuildInvite,
  GuildInvited,
  GuildKick,
  GuildLeave,
  GuildPresence,
  GuildRespond,
  GuildResult,
  GuildSetRank,
  GuildState,
  GuildTransfer,
  GuildWithdraw,
  Inventory,
  Kicked,
  LootReceived,
  MailArrived,
  MailCatalog,
  MailClaim,
  MailContent,
  MailDelete,
  MailList,
  MailListRequest,
  MailOpen,
  MailResult,
  MailSend,
  MoveAck,
  MoveInput,
  PartyInvite,
  PartyInvited,
  PartyKick,
  PartyLeave,
  PartyPromote,
  PartyRespond,
  PartyResult,
  PartySetLoot,
  PartyState,
  PartyVitals,
  Ping,
  Pong,
  Progress,
  QuestAbandon,
  QuestAccept,
  QuestCatalog,
  QuestCompleted,
  QuestDialog,
  QuestLog,
  QuestResult,
  QuestTalk,
  QuestTurnIn,
  QuestUpdated,
  q16,
  Respawn,
  Respawned,
  SCHEMA_HASH,
  SkillResult,
  Stats,
  StorageCatalog,
  StorageContents,
  StorageDeposit,
  StorageOpen,
  StorageResult,
  StorageWithdraw,
  TargetInfo,
  TargetSelect,
  TradeCancel,
  TradeClosed,
  TradeConfirm,
  TradeLock,
  TradeOffer,
  TradeRequest,
  TradeRequested,
  TradeRespond,
  TradeResult,
  TradeState,
  Transfer,
  Unequip,
  UseSkill,
  Vitals,
  type WorldMessageCodec,
  ZoneCrossed,
  ZoneInfo,
} from "@neo/world-protocol";
import { WorldAuction, WorldAuctionScopes, WorldAuctionSorts } from "./auction";
import { Signal, WorldCombat } from "./combat";
import { MovementPredictor, WorldEntities } from "./entities";
import { WorldGuild } from "./guild";
import { WorldMailbox } from "./mail";
import { WorldParty } from "./party";
import { WorldQuests } from "./quests";
import { WorldStorage } from "./storage";
import { WorldTrade } from "./trade";

export { Signal };

export const WorldRoutes = {
  characters: "api/world/characters",
  enter: "api/world/enter",
  character: (id: string): string => `api/world/characters/${encodeURIComponent(id)}`,
  wallet: (id: string): string => `api/world/characters/${encodeURIComponent(id)}/wallet`,
} as const;

/** 채팅 채널 (서버 Neo.World.Chat.ChatChannels 와 같은 값). */
export const WorldChatChannels = {
  /** 주변 — 말한 사람의 시야 반경 안. */
  say: 1,
  /** 존 전체. */
  zone: 2,
  /** 귓속말 (캐릭터 이름, 다른 존 서버도). */
  whisper: 3,
  /** 파티 — 다른 서버의 파티원에게도 간다. 파티가 없으면 noParty 로 거절된다. */
  party: 4,
  /** 길드 — 다른 서버의 길드원에게도 간다. 길드가 없으면 noGuild 로 거절된다. */
  guild: 5,
} as const;

/** 채팅 거절 사유 (ChatResult.code). */
export const WorldChatResultCodes = {
  empty: 1,
  tooLong: 2,
  rateLimited: 3,
  blocked: 4,
  targetNotFound: 5,
  unsupported: 6,
  notInZone: 7,
  /** 파티 채널인데 파티가 없다. */
  noParty: 8,
  /** 길드 채널인데 길드가 없다. */
  noGuild: 9,
} as const;

/** 캐릭터 · 입장 오류 코드 (ApiError.code). */
export const WorldErrorCodes = {
  nameTaken: "world.name_taken",
  characterLimit: "world.character_limit",
  characterOnline: "world.character_online",
  /** 길드에 있는 캐릭터는 지울 수 없다 (먼저 떠난다). */
  characterInGuild: "world.character_in_guild",
  /** 받지 않은 우편 첨부가 있는 캐릭터는 지울 수 없다 (먼저 받는다). */
  characterHasMail: "world.character_has_mail",
  /** 열린 경매에 올렸거나 최고 입찰자인 캐릭터는 지울 수 없다 (끝난 뒤에). */
  characterInAuction: "world.character_in_auction",
  characterNotFound: "world.character_not_found",
  noServer: "world.no_server",
  /** 존 서버가 입장을 거절했다 (message 에 EnterResult 코드). */
  enterRejected: "world.enter_rejected",
  /** 존 서버에 붙지 못했다. */
  connectFailed: "world.connect_failed",
} as const;

/** 서버 Disconnect 사유 (서버 WorldDisconnectReason 과 같은 값). */
export const WorldDisconnectReasons = {
  clientClosed: 0,
  protocolError: 1,
  frameTooLarge: 2,
  rateLimited: 3,
  slowConsumer: 4,
  serverShutdown: 5,
  kicked: 6,
  duplicate: 7,
  sanctioned: 8,
  serverError: 9,
  transferred: 10,
} as const;

/** 다시 들어가도 소용없는 사유. */
export const isFinalDisconnect = (reason: number): boolean =>
  reason === 7 || reason === 8 || reason === 6 || reason === 1 || reason === 2;

/** EnterResult 코드. */
export const WorldEnterCodes = {
  ok: 0,
  invalidTicket: 1,
  schemaMismatch: 2,
  zoneFull: 3,
  unknownZone: 4,
  alreadyInZone: 5,
  wrongServer: 6,
  busy: 7,
  characterUnavailable: 8,
} as const;

export interface WorldCharacterDto {
  id: string;
  name: string;
  mapId: number;
  level: number;
  exp: number;
  createdAtUtc: string;
}

export interface WorldEntryGrantDto {
  host: string;
  port: number;
  wsUrl?: string | null;
  ticket: string;
  mapId: number;
  channel: number;
  instance: number;
  expiresInSeconds: number;
  /** TCP(host:port)가 TLS 를 받는다 — 이 SDK 는 WebSocket 만 쓴다 (암호화는 wsUrl 의 wss://). */
  tls?: boolean;
}

/** WebSocket 처럼 동작하는 것 (브라우저 · Cocos · Node 의 WebSocket, 테스트의 가짜). */
export interface WorldSocket {
  binaryType: string;
  readonly readyState: number;
  onopen: ((event: unknown) => void) | null;
  onmessage: ((event: { data: unknown }) => void) | null;
  onclose: ((event: unknown) => void) | null;
  onerror: ((event: unknown) => void) | null;
  send(data: Uint8Array): void;
  close(): void;
}

export interface WorldConnectionOptions {
  clientVersion?: string;
  /** 소켓을 만든다 (기본 globalThis.WebSocket). */
  createSocket?: (url: string) => WorldSocket;
  /** 연결 · 입장 응답을 기다리는 시간 (기본 10000ms). */
  connectTimeoutMs?: number;
  /** Ping 간격 (기본 2000ms, 0 이면 보내지 않음). */
  pingIntervalMs?: number;
  /** 갑자기 끊겼을 때 다시 들어가기를 시도하는 시간 (기본 25000ms, 0 이면 안 함). 서버 재접속 유예(기본 20초) 안이면 같은 캐릭터로 돌아간다. */
  reconnectWindowMs?: number;
  /** 재접속 시도 사이 간격 (마지막 값 되풀이). */
  reconnectDelaysMs?: number[];
  /** 시계 (ms) — 테스트에서 바꾼다. 기본 performance.now. */
  now?: () => number;
}

export type WorldConnectionState =
  | "connecting"
  | "entered"
  | "transferring"
  | "reconnecting"
  | "closed";

export interface WorldDisconnectInfo {
  /** 서버 Disconnect 사유 (말없이 끊겼으면 clientClosed). */
  reason: number;
  /** Kicked 를 먼저 받았으면 그 사유. */
  kickReason?: string;
  error?: string;
}

/** 캐릭터 API · 입장. 로그인(neo.auth)은 먼저 해 둔다. */
export class NeoWorld {
  constructor(
    readonly client: NeoClient,
    readonly options: WorldConnectionOptions = {},
  ) {}

  listCharacters(): Promise<ApiResult<WorldCharacterDto[]>> {
    return this.client.get<WorldCharacterDto[]>(WorldRoutes.characters);
  }

  /** 400(이름 규칙) · 409 world.name_taken · world.character_limit. */
  createCharacter(name: string): Promise<ApiResult<WorldCharacterDto>> {
    return this.client.post<WorldCharacterDto>(WorldRoutes.characters, { name });
  }

  /** 접속 중이면 409 world.character_online. */
  deleteCharacter(id: string): Promise<ApiResult> {
    return this.client.delete(WorldRoutes.character(id));
  }

  /** 캐릭터의 골드 · 아이템 (원장). */
  getWallet(id: string): Promise<ApiResult<WalletDto>> {
    return this.client.get<WalletDto>(WorldRoutes.wallet(id));
  }

  /** 입장권만 (재접속 때도 이것으로 새 티켓을 받는다). */
  requestEntry(characterId: string): Promise<ApiResult<WorldEntryGrantDto>> {
    return this.client.post<WorldEntryGrantDto>(WorldRoutes.enter, { characterId });
  }

  /** 캐릭터로 들어간다: 티켓 → 존 서버 WebSocket → Enter → EnterResult · ZoneInfo 까지 (성공하면 `zone` 이 있다). 존 이동 · 재접속은 연결이 스스로 처리한다. */
  async enter(characterId: string): Promise<ApiResult<WorldConnection>> {
    const grant = await this.requestEntry(characterId);
    if (grant.isFailure) return ApiResult.failure(grant.error);
    const connection = new WorldConnection(this, characterId);
    const error = await connection.start(grant.value);
    if (error) {
      connection.close();
      return ApiResult.failure(error);
    }
    return ApiResult.success(connection);
  }
}

/**
 * 존 서버 연결 하나 (캐릭터 하나). 받은 메시지로 entities · movement 를 채우고 on(codec) 처리기를 부른다.
 * Transfer 면 새 서버로, 갑자기 끊기면 게이트웨이에서 새 티켓을 받아 다시 들어간다. duplicate · 제재 · kick 이면 끝난다(onDisconnected).
 */
export class WorldConnection {
  state: WorldConnectionState = "connecting";
  /** 내 엔터티 ID (존이 바뀌면 바뀐다). */
  entityId = 0;
  /** 지금 존. enter() 가 성공하면 있다 — 입장은 EnterResult 와 바로 뒤의 ZoneInfo 를 적용한 뒤에 끝난다 (존 이동 · 재접속도 같다). */
  zone?: ZoneInfo;
  readonly entities: WorldEntities;
  readonly movement = new MovementPredictor();
  /** 내 캐릭터의 전투 · 성장 · 가방 (HP · 타깃 · 쿨다운 · 레벨 · 능력치 · 아이템 · 장비). */
  readonly combat: WorldCombat;
  /** 내 파티 (파티원 · 파티장 · 분배 규칙 · 파티원 위치/HP · 받은 초대). */
  readonly party = new WorldParty();
  /** 내 거래 (받은 신청 · 열린 창). 같은 존의 캐릭터와만. */
  readonly trade = new WorldTrade();
  /** 내 퀘스트 (정의 · NPC · 진행 중 · 끝낸 것 · 대화). */
  readonly quests = new WorldQuests();
  /** 내 길드 (길드원 · 등급 · 접속 상태 · 금고 · 받은 초대). 서버 여러 대에 걸친다. */
  readonly guild = new WorldGuild();
  /** 계정 창고 (창고 NPC · 열어 둔 창고의 내용). 같은 계정의 캐릭터가 함께 쓴다. */
  readonly storage = new WorldStorage();
  /** 내 우편 (읽지 않은 수 · 목록 · 첨부). 어느 존 서버에 있든 새 우편을 알린다. */
  readonly mail = new WorldMailbox();
  /** 경매장 (기간 · 수수료 · 찾은 쪽). 모든 존 서버가 같은 경매장을 본다. */
  readonly auction = new WorldAuction();
  /** 왕복 시간 (부드럽게 한 값, ms). 모르면 -1. */
  rttMs = -1;
  bytesSent = 0;
  bytesReceived = 0;
  transfers = 0;
  reconnects = 0;
  /** 걸어서 이웃 존으로 넘어간 횟수 (심리스 대륙 — 같은 서버 · 다른 서버). */
  crossings = 0;

  readonly entered = new Signal<EnterResult>();
  readonly zoneChanged = new Signal<ZoneInfo>();
  /**
   * 걸어서 이웃 존으로 넘어갔다: zone 만 바뀌고 엔터티 · 내 위치 · 전투 상태는 이어진다 — 로딩 화면을 띄우지 않는다.
   * entered · zoneChanged 는 부르지 않는다.
   */
  readonly zoneCrossed = new Signal<ZoneInfo>();
  readonly transferring = new Signal<Transfer>();
  readonly reconnecting = new Signal<void>();
  readonly kicked = new Signal<string>();
  readonly disconnected = new Signal<WorldDisconnectInfo>();
  readonly goldPicked = new Signal<GoldPickup>();
  /** 채팅을 받았다 (내가 보낸 것도 서버를 거쳐 돌아온다). */
  readonly chatReceived = new Signal<ChatMessage>();
  /** 보낸 채팅을 서버가 거절했다 (WorldChatResultCodes). */
  readonly chatRejected = new Signal<ChatResult>();

  private readonly options: Required<Omit<WorldConnectionOptions, "createSocket">> & {
    createSocket: (url: string) => WorldSocket;
  };
  private readonly handlers = new Map<number, Set<(message: unknown) => void>>();
  private socket?: WorldSocket;
  private decoder = new FrameDecoder();
  private pendingTransfer?: Transfer;
  /** 다른 서버의 이웃 존에 미리 붙은 연결 (심리스 경계). done: true = 본 연결이 되었다, false = 닫혔다. */
  private standby?: {
    socket: WorldSocket;
    mapId: number;
    done: (promoted: boolean) => void;
    promoted: Promise<boolean>;
  };
  /** 넘어온 연결의 EnterResult 를 받았다 — 바로 뒤의 ZoneInfo 도 이어서 적용한다. */
  private crossing = false;
  private lastDisconnect?: number;
  private lastKick?: string;
  private spawn?: EntityState;
  private closing = false;
  private skillSeq = 0;
  private pingTimer?: ReturnType<typeof setInterval>;
  private enterWaiter?: (result: EnterResult | undefined) => void;
  /** 입장 허락을 받고 ZoneInfo 를 기다리는 중. */
  private enterOk?: EnterResult;

  constructor(
    private readonly world: NeoWorld,
    readonly characterId: string,
  ) {
    const o = world.options;
    this.options = {
      clientVersion: o.clientVersion ?? "neo-world-client",
      createSocket:
        o.createSocket ??
        ((url) => {
          const ws = (globalThis as { WebSocket?: new (url: string) => WorldSocket }).WebSocket;
          if (!ws)
            throw new Error("WebSocket 이 없는 런타임입니다 — options.createSocket 을 주세요.");
          return new ws(url);
        }),
      connectTimeoutMs: o.connectTimeoutMs ?? 10_000,
      pingIntervalMs: o.pingIntervalMs ?? 2_000,
      reconnectWindowMs: o.reconnectWindowMs ?? 25_000,
      reconnectDelaysMs: o.reconnectDelaysMs ?? [0, 500, 1_000, 2_000],
      now: o.now ?? (() => performance.now()),
    };
    this.entities = new WorldEntities(this.options.now);
    this.combat = new WorldCombat(this.options.now);
  }

  /** 메시지 처리기. 돌려준 함수로 뗀다. */
  on<T>(codec: WorldMessageCodec<T>, handler: (message: T) => void): () => void {
    let set = this.handlers.get(codec.id);
    if (!set) {
      set = new Set();
      this.handlers.set(codec.id, set);
    }
    const wrapped = handler as (message: unknown) => void;
    set.add(wrapped);
    return () => set.delete(wrapped);
  }

  /** 메시지 하나를 보낸다. 연결이 없으면(이동 · 재접속 중) false. */
  send<T>(codec: WorldMessageCodec<T>, message: T): boolean {
    if (this.state !== "entered" || !this.socket) return false;
    return this.write(encodeFrame(codec, message));
  }

  /** 채팅을 보낸다. 받아들이면 chatReceived, 거절하면 chatRejected 로 돌아온다. */
  chat(channel: number, text: string, target = ""): boolean {
    return this.send(ChatSend, { channel, target, text });
  }

  /** 타깃을 고른다 (0 = 풀기). 서버가 확인하면 combat.targetChanged. */
  selectTarget(entityId: number): boolean {
    return this.send(TargetSelect, { targetId: entityId });
  }

  /** 스킬을 쓴다 (targetId 0 = 지금 타깃). 결과는 combat.skillResult (같은 순번). 순번을 돌려준다 — 연결이 없으면 0. */
  useSkill(skillId: number, targetId = 0): number {
    this.skillSeq = (this.skillSeq % 0xffff) + 1;
    return this.send(UseSkill, { seq: this.skillSeq, skillId, targetId }) ? this.skillSeq : 0;
  }

  /** 죽은 뒤 부활한다 (combat.respawnIn 이 0 이 된 뒤). */
  respawn(): boolean {
    return this.send(Respawn, { point: 0 });
  }

  /** 가방의 아이템을 낀다. 결과는 combat.equipResult. */
  equip(itemId: number): boolean {
    return this.send(Equip, { itemId });
  }

  /** 장비 칸(WorldEquipSlots)을 비운다. */
  unequip(slot: number): boolean {
    return this.send(Unequip, { slot });
  }

  /** 주변(시야 반경 안)에 말한다. */
  say(text: string): boolean {
    return this.chat(WorldChatChannels.say, text);
  }

  /** 지금 존 전체에 말한다. */
  sayToZone(text: string): boolean {
    return this.chat(WorldChatChannels.zone, text);
  }

  /** 캐릭터 이름으로 귓속말 (다른 존 서버에 있어도). */
  whisper(characterName: string, text: string): boolean {
    return this.chat(WorldChatChannels.whisper, text, characterName);
  }

  /** 파티원 모두에게 말한다 (다른 서버의 파티원도). 파티가 없으면 chatRejected 로 noParty. */
  sayToParty(text: string): boolean {
    return this.chat(WorldChatChannels.party, text);
  }

  /** 캐릭터 이름으로 파티에 초대한다 (파티가 있으면 파티장만). 결과는 party.result (invite). */
  inviteToParty(characterName: string): boolean {
    return this.send(PartyInvite, { target: characterName });
  }

  /** 받은 초대(party.invites 의 fromId)에 답한다. 수락하면 party.changed. */
  respondPartyInvite(fromId: string, accept: boolean): boolean {
    this.party.forget(fromId);
    return this.send(PartyRespond, { from: fromId, accept });
  }

  /** 파티를 떠난다 (파티장이면 다음 사람이 파티장, 둘만 남았으면 해산). */
  leaveParty(): boolean {
    return this.send(PartyLeave, {});
  }

  /** 파티원을 내보낸다 (파티장만). */
  kickFromParty(characterId: string): boolean {
    return this.send(PartyKick, { memberId: characterId });
  }

  /** 파티장을 넘긴다 (파티장만). */
  promoteToLeader(characterId: string): boolean {
    return this.send(PartyPromote, { memberId: characterId });
  }

  /** 분배 규칙(WorldPartyLootRules)을 바꾼다 (파티장만). */
  setPartyLootRule(rule: number): boolean {
    return this.send(PartySetLoot, { rule });
  }

  /** 캐릭터 이름으로 거래를 신청한다 (같은 존 · 가까이). 결과는 trade.result (request), 상대가 받으면 trade.changed. */
  requestTrade(characterName: string): boolean {
    return this.send(TradeRequest, { target: characterName });
  }

  /** 받은 신청(trade.requests 의 tradeId)에 답한다. 수락하면 창이 열린다. */
  respondTrade(tradeId: string, accept: boolean): boolean {
    this.trade.forget(tradeId);
    return this.send(TradeRespond, { tradeId, accept });
  }

  /** 내 제안 전체를 바꾼다 (골드 · 아이템). 상대의 잠금 · 양쪽 확정이 풀린다. 잠근 뒤에는 locked. */
  offerTrade(gold: number, items: { itemId: number; count: number }[] = []): boolean {
    return this.send(TradeOffer, { gold, items });
  }

  /** 내 제안을 잠근다 — 둘 다 잠그면 확정할 수 있다. */
  lockTrade(): boolean {
    return this.send(TradeLock, {});
  }

  /** 확정한다 — 둘 다 확정하면 서버가 원장 작업 하나로 주고받는다 (trade.closed completed). */
  confirmTrade(): boolean {
    return this.send(TradeConfirm, {});
  }

  /** 신청 · 창을 닫는다 (주고받는 중이면 settling). */
  cancelTrade(): boolean {
    return this.send(TradeCancel, {});
  }

  /** 퀘스트 NPC 에게 말한다 (같은 맵 · 가까이): 대화 목표가 오르고 quests.dialogOpened. */
  talkToNpc(npcId: number): boolean {
    return this.send(QuestTalk, { npcId });
  }

  /** 퀘스트를 받는다 (주는 NPC 근처). 결과는 quests.result (accept). */
  acceptQuest(questId: number): boolean {
    return this.send(QuestAccept, { questId });
  }

  /** 진행 중인 퀘스트를 버린다. */
  abandonQuest(questId: number): boolean {
    return this.send(QuestAbandon, { questId });
  }

  /** 반납한다 (반납 NPC 근처, 목표를 다 채웠을 때) — 모은 아이템을 내고 보상을 받는다 (quests.questCompleted). */
  turnInQuest(questId: number): boolean {
    return this.send(QuestTurnIn, { questId });
  }

  /** 길드원 모두에게 말한다 (다른 서버의 길드원도). 길드가 없으면 chatRejected 로 noGuild. */
  sayToGuild(text: string): boolean {
    return this.chat(WorldChatChannels.guild, text);
  }

  /** 길드를 만든다 (이름은 월드에서 고유, 서버 설정의 비용을 원장에서 낸다). 결과는 guild.result (create). */
  createGuild(name: string): boolean {
    return this.send(GuildCreate, { name });
  }

  /** 캐릭터 이름으로 길드에 초대한다 (간부 이상, 다른 서버의 캐릭터도). */
  inviteToGuild(characterName: string): boolean {
    return this.send(GuildInvite, { target: characterName });
  }

  /** 받은 초대(guild.invites 의 guildId)에 답한다. */
  respondGuildInvite(guildId: string, accept: boolean): boolean {
    this.guild.forget(guildId);
    return this.send(GuildRespond, { guildId, accept });
  }

  /** 길드를 떠난다 (길드장은 다른 길드원이 있으면 먼저 넘긴다). */
  leaveGuild(): boolean {
    return this.send(GuildLeave, {});
  }

  /** 길드원을 내보낸다 (자기보다 낮은 등급만). */
  kickFromGuild(characterId: string): boolean {
    return this.send(GuildKick, { memberId: characterId });
  }

  /** 등급을 바꾼다 (길드장만 — officer · member). */
  setGuildRank(characterId: string, rank: number): boolean {
    return this.send(GuildSetRank, { memberId: characterId, rank });
  }

  /** 길드장을 넘긴다 (길드장만 — 나는 간부가 된다). */
  transferGuild(characterId: string): boolean {
    return this.send(GuildTransfer, { memberId: characterId });
  }

  /** 길드를 해산한다 (길드장만, 금고가 비어 있어야 한다). */
  disbandGuild(): boolean {
    return this.send(GuildDisband, {});
  }

  /** 길드 금고에 골드를 넣는다 (길드원 누구나). 모든 길드원에게 guild.bankChanged. */
  depositToGuild(gold: number): boolean {
    return this.send(GuildDeposit, { gold });
  }

  /** 길드 금고에서 골드를 꺼낸다 (간부 이상). */
  withdrawFromGuild(gold: number): boolean {
    return this.send(GuildWithdraw, { gold });
  }

  /** 창고 NPC 근처에서 계정 창고를 연다 → storage.changed. */
  openStorage(npcId: number): boolean {
    return this.send(StorageOpen, { npcId });
  }

  /** 가방에서 계정 창고로 넣는다 (골드 · 아이템 여럿을 한 번에 — 모두 되거나 하나도 안 된다). 캐릭터 귀속 아이템은 안 된다. */
  depositToStorage(gold: number, items: { itemId: number; count: number }[] = []): boolean {
    return this.send(StorageDeposit, { gold, items });
  }

  /** 계정 창고에서 가방으로 꺼낸다. */
  withdrawFromStorage(gold: number, items: { itemId: number; count: number }[] = []): boolean {
    return this.send(StorageWithdraw, { gold, items });
  }

  /** 받은 우편 목록을 달라 → mail.changed. */
  requestMail(): boolean {
    return this.send(MailListRequest, {});
  }

  /** 우편을 읽는다 (읽음 표시) → mail.opened. */
  openMail(mailId: string): boolean {
    return this.send(MailOpen, { mailId });
  }

  /**
   * 캐릭터 이름으로 우편을 보낸다 (접속하지 않은 캐릭터도). 첨부 · 우편값은 바로 빠진다 — 모두 되거나 하나도 안 된다.
   * 거래할 수 없는 아이템은 안 되고, 계정 귀속은 같은 계정의 캐릭터에게만. 결과는 mail.result (send).
   */
  sendMail(
    to: string,
    subject: string,
    body = "",
    gold = 0,
    items: { itemId: number; count: number }[] = [],
  ): boolean {
    return this.send(MailSend, { to, subject, body, gold, items });
  }

  /** 첨부를 모두 받는다 (가방 칸이 있어야). 결과는 mail.result (claim). */
  claimMail(mailId: string): boolean {
    return this.send(MailClaim, { mailId });
  }

  /** 우편을 지운다 (받지 않은 첨부가 있으면 거절된다). */
  deleteMail(mailId: string): boolean {
    return this.send(MailDelete, { mailId });
  }

  /** 경매를 찾는다 (아이템 하나 또는 이름의 일부, 비우면 모두) → auction.changed. */
  searchAuctions(
    query: { scope?: number; text?: string; itemId?: number; sort?: number; page?: number } = {},
  ): boolean {
    return this.send(AuctionSearch, {
      scope: query.scope ?? WorldAuctionScopes.all,
      itemId: query.itemId ?? 0,
      text: query.text ?? "",
      sort: query.sort ?? WorldAuctionSorts.endingSoon,
      page: query.page ?? 0,
    });
  }

  /**
   * 가방의 아이템을 경매에 올린다 (buyout 0 = 즉시 구매 없음, duration 은 auction.durations 의 순번).
   * 결과는 auction.result (create). 팔리면 대금이, 안 팔리면 물건이 우편으로 온다.
   */
  createAuction(
    itemId: number,
    count: number,
    startPrice: number,
    buyout = 0,
    duration = 0,
  ): boolean {
    return this.send(AuctionCreate, { itemId, count, startPrice, buyout, duration });
  }

  /** 입찰한다 — 골드가 바로 맡겨지고, 밀려나면 우편으로 돌아온다. 낮으면 bidTooLow 와 최소 금액이 온다. */
  bidAuction(auctionId: string, amount: number): boolean {
    return this.send(AuctionBid, { auctionId, amount });
  }

  /** 즉시 구매한다 — 물건은 우편으로 온다. */
  buyoutAuction(auctionId: string): boolean {
    return this.send(AuctionBuyout, { auctionId });
  }

  /** 내가 올린 경매를 거둔다 (입찰이 없을 때만) — 물건은 우편으로 온다. */
  cancelAuction(auctionId: string): boolean {
    return this.send(AuctionCancel, { auctionId });
  }

  /** 내 캐릭터를 (x, z) 로 — 예측에 바로 반영하고 MoveInput 을 보낸다. 순번을 돌려준다. */
  move(x: number, z: number, yaw = 0, flags = 0): number {
    const cx = Math.max(0, Math.min(this.entities.width - 0.01, x));
    const cz = Math.max(0, Math.min(this.entities.height - 0.01, z));
    const seq = this.movement.predict(cx, cz);
    this.send(MoveInput, {
      seq,
      x: q16.encode(cx, 0, this.entities.width),
      z: q16.encode(cz, 0, this.entities.height),
      yaw,
      flags,
    });
    return seq;
  }

  /** 연결을 닫는다 (다시 들어가지 않는다). */
  close(): void {
    if (this.closing) return;
    this.closing = true;
    if (this.pingTimer) clearInterval(this.pingTimer);
    this.dropStandby();
    this.socket?.close();
    this.finish({ reason: WorldDisconnectReasons.clientClosed });
  }

  // ── 연결 · 입장 ────────────────────────────────────

  /** @internal */
  async start(grant: WorldEntryGrantDto): Promise<ApiError | undefined> {
    const { result, error } = await this.open(grant.wsUrl, grant.ticket);
    if (!result?.ok) {
      this.state = "closed";
      return error ?? rejected(result);
    }
    if (this.options.pingIntervalMs > 0) {
      this.pingTimer = setInterval(
        () => this.send(Ping, { clientTime: Math.floor(this.options.now()) >>> 0 }),
        this.options.pingIntervalMs,
      );
    }
    return undefined;
  }

  private open(
    wsUrl: string | null | undefined,
    ticket: string,
  ): Promise<{ result?: EnterResult; error?: ApiError }> {
    if (!wsUrl) {
      return Promise.resolve({
        error: new ApiError(
          WorldErrorCodes.connectFailed,
          "존 서버가 WebSocket 주소를 주지 않았습니다 (서버 Neo:World:Entry:PublicWebSocketUrl).",
          0,
        ),
      });
    }
    this.dropStandby();
    return new Promise((resolve) => {
      let socket: WorldSocket;
      try {
        socket = this.options.createSocket(wsUrl);
      } catch (e) {
        resolve({ error: new ApiError(WorldErrorCodes.connectFailed, String(e), 0) });
        return;
      }
      socket.binaryType = "arraybuffer";
      this.socket = socket;
      this.decoder = new FrameDecoder();
      this.lastDisconnect = undefined;
      this.lastKick = undefined;
      this.enterOk = undefined;
      let settled = false;
      const settle = (value: { result?: EnterResult; error?: ApiError }) => {
        if (settled) return;
        settled = true;
        clearTimeout(timer);
        this.enterWaiter = undefined;
        if (value.result?.ok) this.state = "entered";
        else if (this.socket === socket) {
          this.socket = undefined;
          socket.onclose = null;
          socket.close();
        }
        resolve(value);
      };
      const timer = setTimeout(
        () =>
          settle({
            error: new ApiError(
              WorldErrorCodes.connectFailed,
              `존 서버(${wsUrl}) 응답이 없습니다.`,
              0,
            ),
          }),
        this.options.connectTimeoutMs,
      );
      this.enterWaiter = (result) =>
        settle(
          result
            ? { result }
            : {
                error: new ApiError(
                  WorldErrorCodes.connectFailed,
                  "존 서버가 입장 전에 연결을 닫았습니다.",
                  0,
                ),
              },
        );
      socket.onopen = () =>
        this.write(
          encodeFrame(Enter, {
            ticket,
            schemaHash: SCHEMA_HASH,
            clientVersion: this.options.clientVersion,
          }),
          socket,
        );
      const decoder = this.decoder;
      socket.onmessage = (event) => this.receive(event.data, socket, decoder);
      socket.onerror = () => {};
      socket.onclose = () => {
        if (!settled) {
          settle({
            error: new ApiError(
              WorldErrorCodes.connectFailed,
              `존 서버(${wsUrl})에 붙지 못했습니다.`,
              0,
            ),
          });
          return;
        }
        if (this.socket === socket) void this.onClosed();
      };
    });
  }

  // ── 심리스 경계: 다른 서버의 이웃 존에 미리 붙기 ──

  private prepare(prepare: BorderPrepare): void {
    this.dropStandby();
    if (!prepare.wsUrl) return; // 붙을 주소가 없다 — 넘을 때 서버가 Transfer 로 옮긴다
    let socket: WorldSocket;
    try {
      socket = this.options.createSocket(prepare.wsUrl);
    } catch {
      return;
    }
    socket.binaryType = "arraybuffer";
    let done: (promoted: boolean) => void = () => {};
    const promoted = new Promise<boolean>((resolve) => {
      done = resolve;
    });
    const standby = { socket, mapId: prepare.mapId, done, promoted };
    this.standby = standby;
    const decoder = new FrameDecoder();
    socket.onopen = () =>
      this.write(
        encodeFrame(Enter, {
          ticket: prepare.ticket,
          schemaHash: SCHEMA_HASH,
          clientVersion: this.options.clientVersion,
        }),
        socket,
      );
    socket.onerror = () => {};
    socket.onmessage = (event) => this.receive(event.data, socket, decoder);
    socket.onclose = () => {
      if (this.standby === standby) this.dropStandby();
      else if (this.socket === socket) void this.onClosed();
    };
  }

  private dropStandby(): void {
    const standby = this.standby;
    if (!standby) return;
    this.standby = undefined;
    standby.socket.onclose = null;
    standby.socket.close();
    standby.done(false);
  }

  /** 미리 붙은 연결이 본 연결이 된다 (그 연결의 EnterResult 를 받고). */
  private promote(socket: WorldSocket): void {
    const standby = this.standby;
    const old = this.socket;
    this.standby = undefined;
    this.socket = socket;
    this.lastDisconnect = undefined;
    this.crossing = true;
    if (old) {
      old.onclose = null;
      old.close();
    }
    standby?.done(true);
  }

  private write(frame: Uint8Array, socket = this.socket): boolean {
    if (!socket) return false;
    try {
      socket.send(frame);
      this.bytesSent += frame.length;
      return true;
    } catch {
      return false;
    }
  }

  /** 연결이 닫혔다: 존 이동이면 새 서버로, 갑작스러우면 재접속, 끝이면 disconnected. */
  private async onClosed(): Promise<void> {
    this.socket = undefined;
    if (this.closing) return;
    // 걸어서 다른 서버로 넘어가는 중인데 옛 연결이 먼저 닫혔다 — 미리 붙은 연결이 곧 이어받는다
    if (
      this.standby &&
      !this.pendingTransfer &&
      this.lastDisconnect === WorldDisconnectReasons.transferred
    ) {
      const standby = this.standby;
      const timer = setTimeout(() => {
        if (this.standby === standby) this.dropStandby();
      }, this.options.connectTimeoutMs);
      const promoted = await standby.promoted;
      clearTimeout(timer);
      if (promoted || this.closing) return;
    }
    this.dropStandby();
    const transfer = this.pendingTransfer;
    this.pendingTransfer = undefined;
    if (transfer) {
      this.state = "transferring";
      this.transfers++;
      this.transferring.emit(transfer);
      const { result } = await this.open(transfer.wsUrl, transfer.ticket);
      if (result?.ok) return;
    } else {
      const reason = this.lastDisconnect ?? WorldDisconnectReasons.clientClosed;
      if (
        isFinalDisconnect(reason) ||
        this.lastKick !== undefined ||
        this.options.reconnectWindowMs <= 0
      ) {
        this.finish({ reason, kickReason: this.lastKick });
        return;
      }
    }

    this.state = "reconnecting";
    this.reconnecting.emit();
    if (await this.reconnect()) {
      this.reconnects++;
      return;
    }
    if (!this.closing) {
      this.finish({
        reason: this.lastDisconnect ?? WorldDisconnectReasons.clientClosed,
        kickReason: this.lastKick,
        error: "다시 들어가지 못했습니다.",
      });
    }
  }

  private async reconnect(): Promise<boolean> {
    const until = this.options.now() + this.options.reconnectWindowMs;
    const delays = this.options.reconnectDelaysMs;
    for (let attempt = 0; this.options.now() < until && !this.closing; attempt++) {
      const delay = delays[Math.min(attempt, delays.length - 1)] ?? 1_000;
      if (delay > 0) await new Promise((r) => setTimeout(r, delay));
      if (this.closing) return false;
      const grant = await this.world.requestEntry(this.characterId);
      if (grant.isFailure) {
        if ([401, 403, 404].includes(grant.error.status)) return false;
        continue;
      }
      const { result } = await this.open(grant.value.wsUrl, grant.value.ticket);
      if (result?.ok) return true;
      if (
        result?.code === WorldEnterCodes.schemaMismatch ||
        result?.code === WorldEnterCodes.characterUnavailable
      )
        return false;
    }
    return false;
  }

  private finish(info: WorldDisconnectInfo): void {
    if (this.state === "closed") return;
    this.state = "closed";
    if (this.pingTimer) clearInterval(this.pingTimer);
    this.disconnected.emit(info);
  }

  // ── 받기 ──────────────────────────────────────────

  private receive(data: unknown, socket = this.socket, decoder = this.decoder): void {
    const bytes =
      data instanceof ArrayBuffer
        ? new Uint8Array(data)
        : ArrayBuffer.isView(data)
          ? new Uint8Array(data.buffer, data.byteOffset, data.byteLength)
          : undefined;
    if (!bytes) return; // 텍스트는 쓰지 않는다
    this.bytesReceived += bytes.length;
    for (const frame of decoder.push(bytes)) {
      const codec = codecsById.get(frame.id);
      if (!codec) continue; // 모르는 메시지 — 새 서버 기능
      const message = decodeBody(codec, frame.body);
      if (socket !== this.socket) {
        // 미리 붙은 연결의 입장 허락이면 이것이 본 연결이 된다. 넘어간 뒤 옛 연결에 남아 있던 것은 버린다
        if (this.standby?.socket !== socket || frame.id !== EnterResult.id) return;
        if (!socket || !(message as EnterResult).ok) {
          this.dropStandby();
          return;
        }
        this.promote(socket);
      }
      if (this.crossing && (frame.id === EnterResult.id || frame.id === ZoneInfo.id)) {
        this.handleCrossing(frame.id, message);
        this.notify(frame.id, message);
      } else {
        this.handle(frame.id, message);
      }
    }
  }

  /** 걸어서 다른 서버로 넘어왔다 — 화면은 그대로 두고 연결 · 존 정보만 바꾼다. */
  private handleCrossing(id: number, message: unknown): void {
    if (id === EnterResult.id) {
      this.entityId = (message as EnterResult).entityId;
      this.entities.continue();
      this.trade.reset(); // 거래 · 창고는 서버가 닫았다
      this.storage.reset();
      return;
    }
    this.crossing = false;
    this.zone = message as ZoneInfo;
    this.crossings++;
    this.zoneCrossed.emit(this.zone);
  }

  private handle(id: number, message: unknown): void {
    switch (id) {
      case Pong.id: {
        const pong = message as Pong;
        const rtt = ((Math.floor(this.options.now()) >>> 0) - pong.clientTime) >>> 0;
        this.rttMs = this.rttMs < 0 ? rtt : this.rttMs + (rtt - this.rttMs) * 0.2;
        break;
      }
      case BorderPrepare.id:
        this.prepare(message as BorderPrepare);
        break;
      case BorderCancel.id:
        if (this.standby?.mapId === (message as BorderCancel).mapId) this.dropStandby();
        break;
      case ZoneCrossed.id:
        if (this.zone) {
          this.zone = { ...this.zone, ...(message as ZoneCrossed) };
          this.crossings++;
          this.zoneCrossed.emit(this.zone);
        }
        break;
      case Transfer.id:
        this.pendingTransfer = message as Transfer;
        break;
      case Disconnect.id:
        this.lastDisconnect = (message as Disconnect).reason;
        break;
      case Kicked.id:
        this.lastKick = (message as Kicked).reason;
        this.kicked.emit(this.lastKick);
        break;
      case EnterResult.id: {
        const result = message as EnterResult;
        if (result.ok) {
          this.entityId = result.entityId;
          this.spawn = result.spawn;
          this.entities.clear();
          this.combat.reset();
          this.trade.reset(); // 서버는 끊김 · 존 이동 때 거래를 닫았다
          this.storage.reset(); // 열어 둔 창고도 닫혔다
          this.entered.emit(result);
          if (this.enterWaiter) this.enterOk = result; // ZoneInfo 가 바로 뒤에 온다 — 둘 다 적용한 뒤 입장을 끝낸다
        } else {
          this.enterWaiter?.(result);
        }
        break;
      }
      case ZoneInfo.id: {
        const info = message as ZoneInfo;
        this.zone = info;
        this.entities.reset(info);
        if (this.spawn)
          this.movement.reset(
            this.entities.decodeX(this.spawn.x),
            this.entities.decodeZ(this.spawn.z),
          );
        this.zoneChanged.emit(info);
        const entered = this.enterOk;
        this.enterOk = undefined;
        if (entered) this.enterWaiter?.(entered);
        break;
      }
      case AoiUpdate.id:
        this.entities.applyUpdate(message as AoiUpdate);
        break;
      case EntityInfos.id:
        this.entities.applyInfos(message as EntityInfos);
        break;
      case EntitySnapshot.id:
        this.entities.applySnapshot(message as EntitySnapshot);
        break;
      case MoveAck.id: {
        const ack = message as MoveAck;
        this.movement.acknowledge(
          ack.seq,
          this.entities.decodeX(ack.x),
          this.entities.decodeZ(ack.z),
          ack.corrected,
        );
        break;
      }
      case GoldPickup.id:
        this.goldPicked.emit(message as GoldPickup);
        break;
      case ChatMessage.id:
        this.chatReceived.emit(message as ChatMessage);
        break;
      case ChatResult.id:
        this.chatRejected.emit(message as ChatResult);
        break;
      case Vitals.id:
        this.combat.vitals(message as Vitals);
        break;
      case TargetInfo.id:
        this.combat.target(message as TargetInfo);
        break;
      case SkillResult.id:
        this.combat.result(message as SkillResult);
        break;
      case CombatEvent.id:
        this.combat.hit(message as CombatEvent);
        break;
      case Died.id:
        this.combat.death(message as Died);
        break;
      case Respawned.id:
        this.combat.revive(message as Respawned);
        break;
      case Progress.id:
        this.combat.progress(message as Progress);
        break;
      case Stats.id:
        this.combat.stats(message as Stats);
        break;
      case LootReceived.id:
        this.combat.loot(message as LootReceived);
        break;
      case Inventory.id:
        this.combat.inventory(message as Inventory);
        break;
      case EquipResult.id:
        this.combat.equip(message as EquipResult);
        break;
      case PartyState.id:
        this.party.state(message as PartyState);
        break;
      case PartyVitals.id:
        this.party.memberVitals(message as PartyVitals);
        break;
      case PartyInvited.id:
        this.party.invite(message as PartyInvited);
        break;
      case PartyResult.id:
        this.party.result.emit(message as PartyResult);
        break;
      case TradeRequested.id:
        this.trade.request(message as TradeRequested);
        break;
      case TradeState.id:
        this.trade.state(message as TradeState);
        break;
      case TradeResult.id:
        this.trade.result.emit(message as TradeResult);
        break;
      case TradeClosed.id:
        this.trade.close(message as TradeClosed);
        break;
      case QuestCatalog.id:
        this.quests.catalog(message as QuestCatalog);
        break;
      case QuestLog.id:
        this.quests.log(message as QuestLog);
        break;
      case QuestUpdated.id:
        this.quests.update(message as QuestUpdated);
        break;
      case QuestDialog.id:
        this.quests.openDialog(message as QuestDialog);
        break;
      case QuestResult.id:
        this.quests.result.emit(message as QuestResult);
        break;
      case QuestCompleted.id:
        this.quests.questCompleted.emit(message as QuestCompleted);
        break;
      case GuildState.id:
        this.guild.state(message as GuildState);
        break;
      case GuildPresence.id:
        this.guild.presence(message as GuildPresence);
        break;
      case GuildBank.id:
        this.guild.bankUpdate(message as GuildBank);
        break;
      case GuildInvited.id:
        this.guild.invite(message as GuildInvited);
        break;
      case GuildResult.id:
        this.guild.result.emit(message as GuildResult);
        break;
      case StorageCatalog.id:
        this.storage.catalog(message as StorageCatalog);
        break;
      case StorageContents.id:
        this.storage.contents(message as StorageContents);
        break;
      case StorageResult.id:
        this.storage.handleResult(message as StorageResult);
        break;
      case MailCatalog.id:
        this.mail.catalog(message as MailCatalog);
        break;
      case MailList.id:
        this.mail.list(message as MailList);
        break;
      case MailContent.id:
        this.mail.content(message as MailContent);
        break;
      case MailArrived.id:
        this.mail.handleArrived(message as MailArrived);
        break;
      case MailResult.id:
        this.mail.handleResult(message as MailResult);
        break;
      case AuctionCatalog.id:
        this.auction.catalog(message as AuctionCatalog);
        break;
      case AuctionPage.id:
        this.auction.results(message as AuctionPage);
        break;
      case AuctionResult.id:
        this.auction.result.emit(message as AuctionResult);
        break;
    }
    this.notify(id, message);
  }

  private notify(id: number, message: unknown): void {
    const set = this.handlers.get(id);
    if (set) for (const handler of [...set]) handler(message);
  }
}

const rejected = (result: EnterResult | undefined): ApiError =>
  new ApiError(
    WorldErrorCodes.enterRejected,
    result
      ? `존 서버가 입장을 거절했습니다 (EnterResult ${result.code}).`
      : "존 서버가 입장 전에 연결을 닫았습니다.",
    0,
  );
