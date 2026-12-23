/**
 * 가짜 게이트웨이(HTTP 전송) + 가짜 존 서버(WebSocket 흉내)로 연결의 흐름을 본다:
 * 입장 · 이동 확인(예측) · 보정, 다른 엔터티 보간, 처리기, 존 이동(Transfer) 자동, 끊긴 뒤 재입장, kick 은 끝, 골드 줍기, 왕복 시간.
 * 실제 서버는 server.it.test.ts.
 */
import { NeoClient, type TransportRequest } from "@neo/game-client";
import {
  AoiUpdate,
  AuctionBid,
  AuctionCatalog,
  AuctionCreate,
  AuctionPage,
  AuctionResult,
  AuctionSearch,
  ChatMessage,
  ChatResult,
  ChatSend,
  CombatEvent,
  Disconnect,
  decodeBody,
  Enter,
  EnterResult,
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
  MailContent,
  MailList,
  MailResult,
  MailSend,
  MoveAck,
  MoveInput,
  PartyInvite,
  PartyInvited,
  PartyLeave,
  PartyRespond,
  PartyResult,
  PartyState,
  PartyVitals,
  Ping,
  Pong,
  Progress,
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
  TradeClosed,
  TradeConfirm,
  TradeLock,
  TradeOffer,
  TradeRequest,
  TradeRequested,
  TradeRespond,
  TradeState,
  Transfer,
  BorderCancel,
  BorderPrepare,
  ZoneCrossed,
  UseSkill,
  Vitals,
  type WorldMessageCodec,
  ZoneInfo,
} from "@neo/world-protocol";
import { describe, expect, it } from "vitest";
import { WorldAuctionActions, WorldAuctionResultCodes } from "./auction";
import {
  WorldCombatFlags,
  WorldEquipResultCodes,
  WorldEquipSlots,
  WorldSkillResultCodes,
} from "./combat";
import { WorldEntityKinds } from "./entities";
import { WorldGuildActions, WorldGuildRanks, WorldGuildResultCodes } from "./guild";
import { WorldMailActions, WorldMailKinds, WorldMailResultCodes } from "./mail";
import { WorldPartyActions, WorldPartyLootRules } from "./party";
import {
  WorldQuestActions,
  WorldQuestObjectiveKinds,
  WorldQuestResultCodes,
  WorldQuestStates,
} from "./quests";
import { WorldStorageActions, WorldStorageResultCodes } from "./storage";
import { WorldTradeCloseReasons } from "./trade";
import {
  NeoWorld,
  WorldChatChannels,
  WorldChatResultCodes,
  type WorldConnection,
  WorldDisconnectReasons,
  WorldErrorCodes,
  type WorldSocket,
} from "./world";

const size = 128;
const q = (v: number) => q16.encode(v, 0, size);
const tick = () => new Promise((r) => setTimeout(r, 0));

async function until(condition: () => boolean, ms = 2000): Promise<void> {
  const end = Date.now() + ms;
  while (!condition()) {
    if (Date.now() > end) throw new Error("조건이 제때 맞지 않았습니다.");
    await new Promise((r) => setTimeout(r, 5));
  }
}

class FakeSocket implements WorldSocket {
  binaryType = "blob";
  readyState = 0;
  onopen: ((event: unknown) => void) | null = null;
  onmessage: ((event: { data: unknown }) => void) | null = null;
  onclose: ((event: unknown) => void) | null = null;
  onerror: ((event: unknown) => void) | null = null;
  readonly decoder = new FrameDecoder();
  closed = false;

  constructor(
    readonly server: FakeZoneServer,
    readonly url: string,
  ) {
    setTimeout(() => {
      this.readyState = 1;
      this.onopen?.({});
    }, 0);
  }

  send(data: Uint8Array): void {
    if (this.closed) throw new Error("closed");
    for (const frame of this.decoder.push(data)) this.server.receive(this, frame.id, frame.body);
  }

  close(): void {
    if (this.closed) return;
    this.closed = true;
    this.readyState = 3;
    setTimeout(() => this.onclose?.({}), 0);
  }

  /** 서버 → 클라이언트. */
  push<T>(codec: WorldMessageCodec<T>, message: T): void {
    const frame = encodeFrame(codec, message);
    this.onmessage?.({
      data: frame.buffer.slice(frame.byteOffset, frame.byteOffset + frame.byteLength),
    });
  }
}

const land = {
  mapId: 1,
  channel: 1,
  instance: 0,
  width: size,
  height: size,
  viewRadius: 32,
  tickRate: 20,
  maxSpeed: 700,
  continent: 0,
  originX: 0,
  originZ: 0,
  zoneWidth: 80,
  zoneHeight: size,
};

/** 티켓 "{서버}:{사용자}:{n}" 만 받는 존 서버. 엔터티 ID 는 사용자마다 고정 (유예 안 재입장 흉내). */
class FakeZoneServer {
  readonly sockets: FakeSocket[] = [];
  readonly tickets: string[] = [];
  readonly moves: { seq: number; x: number; z: number }[] = [];
  /** 받은 메시지 ID (차례대로). */
  readonly received: number[] = [];
  readonly offers: TradeOffer[] = [];
  readonly deposits: StorageDeposit[] = [];
  readonly mailSends: MailSend[] = [];
  readonly auctionCreates: AuctionCreate[] = [];
  readonly auctionSearches: AuctionSearch[] = [];
  tick = 100;
  skillUses = 0;
  /** 심리스 경계: 미리 붙은 연결은 세워 두고 admit 까지 아무 답도 하지 않는다. */
  park = false;
  /** ZoneInfo 를 EnterResult 보다 늦게 보낸다 (다른 WebSocket 메시지로). */
  zoneInfoDelayMs = 0;

  constructor(
    readonly name: string,
    readonly mapId: number,
    readonly entityIds: Record<string, number> = {},
  ) {}

  get last(): FakeSocket {
    const socket = this.sockets[this.sockets.length - 1];
    if (!socket) throw new Error("연결 없음");
    return socket;
  }

  /** 세워 둔 연결로 플레이어를 맡는다 (대륙: 가로 128 안에서 맵 2 는 x 80 부터라고 하자). */
  admit(socket: FakeSocket, x: number, tick: number): void {
    socket.push(EnterResult, {
      ok: true,
      code: 0,
      entityId: 7,
      zone: this.mapId,
      channel: 1,
      tick,
      spawn: { id: 7, x: q(x), z: q(64), yaw: 0, hpPct: 100, anim: 0, kind: 1 },
    });
    socket.push(ZoneInfo, { ...land, mapId: this.mapId, originX: 80 });
  }

  receive(socket: FakeSocket, id: number, body: Uint8Array): void {
    this.received.push(id);
    if (id === Enter.id && this.park) {
      this.tickets.push(decodeBody(Enter, body).ticket);
      return;
    }
    if (id === TradeOffer.id) this.offers.push(decodeBody(TradeOffer, body));
    if (id === StorageDeposit.id) this.deposits.push(decodeBody(StorageDeposit, body));
    if (id === MailSend.id) this.mailSends.push(decodeBody(MailSend, body));
    if (id === AuctionCreate.id) this.auctionCreates.push(decodeBody(AuctionCreate, body));
    if (id === AuctionSearch.id) this.auctionSearches.push(decodeBody(AuctionSearch, body));
    if (id === Enter.id) {
      const enter = decodeBody(Enter, body);
      this.tickets.push(enter.ticket);
      const [server, user] = enter.ticket.split(":");
      const ok = server === this.name;
      socket.push(EnterResult, {
        ok,
        code: ok ? 0 : 6,
        entityId: ok ? (this.entityIds[user ?? ""] ?? 7) : 0,
        zone: this.mapId,
        channel: 1,
        tick: this.tick,
        spawn: { id: 7, x: q(64), z: q(64), yaw: 0, hpPct: 100, anim: 0, kind: 1 },
      });
      const info = { ...land, mapId: this.mapId };
      if (!ok) socket.close();
      else if (this.zoneInfoDelayMs > 0)
        setTimeout(() => socket.push(ZoneInfo, info), this.zoneInfoDelayMs);
      else socket.push(ZoneInfo, info);
    } else if (id === MoveInput.id) {
      const move = decodeBody(MoveInput, body);
      const x = q16.decode(move.x, 0, size);
      const z = q16.decode(move.z, 0, size);
      const previous = this.moves[this.moves.length - 1] ?? { x: 64, z: 64 };
      const corrected = Math.hypot(x - previous.x, z - previous.z) > 2;
      if (!corrected) this.moves.push({ seq: move.seq, x, z });
      const at = corrected ? previous : { x, z };
      socket.push(MoveAck, { seq: move.seq, x: q(at.x), z: q(at.z), corrected });
    } else if (id === ChatSend.id) {
      // 파티는 거절 (파티 없음), 나머지는 보낸 사람에게 돌려준다
      const send = decodeBody(ChatSend, body);
      if (send.channel === WorldChatChannels.party)
        socket.push(ChatResult, { channel: send.channel, code: WorldChatResultCodes.noParty });
      else
        socket.push(ChatMessage, {
          channel: send.channel,
          speakerId: 7,
          from: "나",
          to: send.target,
          text: send.text,
        });
    } else if (id === PartyInvite.id) {
      socket.push(PartyResult, {
        action: WorldPartyActions.invite,
        code: 0,
        name: decodeBody(PartyInvite, body).target,
      });
    } else if (id === PartyRespond.id) {
      const respond = decodeBody(PartyRespond, body);
      if (respond.accept)
        socket.push(PartyState, {
          partyId: "p-1",
          leaderId: respond.from,
          lootRule: WorldPartyLootRules.freeForAll,
          members: [
            { id: respond.from, name: "Alice" },
            { id: "me", name: "나" },
          ],
        });
    } else if (id === PartyLeave.id) {
      socket.push(PartyResult, { action: WorldPartyActions.leave, code: 0, name: "" });
      socket.push(PartyState, { partyId: "", leaderId: "", lootRule: 0, members: [] });
    } else if (id === TargetSelect.id) {
      const target = decodeBody(TargetSelect, body).targetId;
      socket.push(TargetInfo, {
        targetId: target,
        kind: WorldEntityKinds.monster,
        hp: 50,
        maxHp: 50,
      });
    } else if (id === UseSkill.id) {
      // 처음은 성공 (피해 20, 쿨다운 6초 · 글로벌 1초), 그다음은 글로벌 쿨다운
      const use = decodeBody(UseSkill, body);
      const first = ++this.skillUses === 1;
      socket.push(SkillResult, {
        seq: use.seq,
        skillId: use.skillId,
        code: first ? WorldSkillResultCodes.ok : WorldSkillResultCodes.globalCooldown,
        cooldownMs: 6000,
        globalCooldownMs: 1000,
      });
      if (first) {
        socket.push(CombatEvent, {
          sourceId: 7,
          targetId: use.targetId,
          skillId: use.skillId,
          amount: 50,
          flags: WorldCombatFlags.killed,
          targetHpPct: 0,
        });
        socket.push(Progress, { level: 2, exp: 5, expToNext: 120, gained: 105 });
        socket.push(Stats, { maxHp: 110, attack: 2, defense: 1 });
        socket.push(LootReceived, {
          sourceId: use.targetId,
          gold: 3,
          items: [{ itemId: 1001, count: 1 }],
        });
        socket.push(Inventory, { gold: 3, items: [{ itemId: 1001, count: 1 }], equipped: [] });
      }
    } else if (id === Equip.id) {
      const itemId = decodeBody(Equip, body).itemId;
      const ok = itemId === 1001;
      socket.push(EquipResult, {
        code: ok ? WorldEquipResultCodes.ok : WorldEquipResultCodes.notOwned,
        slot: WorldEquipSlots.weapon,
        itemId,
      });
      if (ok)
        socket.push(Inventory, {
          gold: 3,
          items: [{ itemId: 1001, count: 1 }],
          equipped: [{ slot: WorldEquipSlots.weapon, itemId }],
        });
    } else if (id === Ping.id) {
      socket.push(Pong, { clientTime: decodeBody(Ping, body).clientTime, serverTime: 0 });
    }
  }
}

function setup(servers: FakeZoneServer[]) {
  let issued = 0;
  const grants: string[] = [];
  const byUrl = new Map(servers.map((s) => [`ws://${s.name}/world`, s]));
  const transport = async (request: TransportRequest) => {
    const json = (status: number, body: unknown) => ({
      status,
      header: (name: string) => (name.toLowerCase() === "content-type" ? "application/json" : null),
      body: body === undefined ? "" : JSON.stringify(body),
    });
    if (request.url.endsWith("api/world/characters") && request.method === "POST") {
      const { name } = JSON.parse(request.body ?? "{}");
      if (name === "Taken")
        return json(409, {
          status: 409,
          title: "이름이 이미 있습니다.",
          code: WorldErrorCodes.nameTaken,
        });
      return json(201, {
        id: "c1",
        name,
        mapId: 1,
        level: 1,
        exp: 0,
        createdAtUtc: "2026-12-16T00:00:00Z",
      });
    }
    if (request.url.endsWith("api/world/enter")) {
      const server = servers.find((s) => !s.name.startsWith("-")) ?? servers[0];
      if (!server) return json(503, { status: 503, title: "서버 없음" });
      const ticket = `${server.name.startsWith("-") ? "other" : server.name}:me:${++issued}`;
      grants.push(ticket);
      return json(200, {
        host: "",
        port: 0,
        wsUrl: `ws://${server.name}/world`,
        ticket,
        mapId: server.mapId,
        channel: 1,
        instance: 0,
        expiresInSeconds: 30,
      });
    }
    return json(404, { status: 404, title: "없음" });
  };
  const neo = new NeoClient({ baseUrl: "http://gateway/", transport });
  const sockets: FakeSocket[] = [];
  const world = new NeoWorld(neo, {
    pingIntervalMs: 20,
    reconnectDelaysMs: [0, 10],
    createSocket: (url) => {
      const server = byUrl.get(url);
      if (!server) throw new Error(`no server ${url}`);
      const socket = new FakeSocket(server, url);
      server.sockets.push(socket);
      sockets.push(socket);
      return socket;
    },
  });
  return { world, grants, sockets };
}

async function enter(world: NeoWorld): Promise<WorldConnection> {
  const result = await world.enter("c1");
  expect(result.isSuccess, result.error?.toString()).toBe(true);
  return result.value as WorldConnection;
}

describe("NeoWorld / WorldConnection", () => {
  it("creates characters and maps gateway errors", async () => {
    const { world } = setup([new FakeZoneServer("a", 1)]);
    expect((await world.createCharacter("Alice")).value?.name).toBe("Alice");
    expect((await world.createCharacter("Taken")).error?.code).toBe(WorldErrorCodes.nameTaken);
  });

  it("enters, predicts moves, accepts corrections and interpolates others", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    expect(conn.state).toBe("entered");
    expect(conn.entityId).toBe(7);
    expect(conn.zone?.mapId).toBe(1);
    expect(conn.movement.x).toBeCloseTo(64, 2);

    const seq = conn.move(64.3, 64);
    expect(conn.movement.x).toBeCloseTo(64.3, 2);
    await until(() => conn.movement.pending === 0);
    expect(zone.moves[0]?.seq).toBe(seq);

    conn.move(90, 64); // 너무 멀다 → 서버가 고친다
    await until(() => conn.movement.corrections === 1);
    expect(conn.movement.x).toBeCloseTo(64.3, 2);

    // 다른 엔터티: 나타남 → 움직임 → 보간 위치
    const appeared: number[] = [];
    conn.entities.onAppeared((e) => appeared.push(e.id));
    zone.last.push(AoiUpdate, {
      tick: 101,
      appear: [
        { id: 9, x: q(10), z: q(10), yaw: 0, hpPct: 100, anim: 0, kind: WorldEntityKinds.npc },
      ],
      disappear: [],
      updates: [],
    });
    zone.last.push(AoiUpdate, {
      tick: 102,
      appear: [],
      disappear: [],
      updates: [{ id: 9, x: q(12) }],
    });
    expect(appeared).toEqual([9]);
    const npc = conn.entities.get(9);
    expect(npc?.kind).toBe(WorldEntityKinds.npc);
    expect(npc?.x).toBeCloseTo(12, 2);
    expect(npc?.sample(101.5).x).toBeCloseTo(11, 2); // 두 틱 사이 보간
    expect(npc?.sample(200).x).toBeCloseTo(12, 2); // 마지막 뒤는 마지막 값 (외삽 없음)
    zone.last.push(AoiUpdate, { tick: 103, appear: [], disappear: [9], updates: [] });
    expect(conn.entities.get(9)).toBeUndefined();

    // 처리기 · 골드 · 왕복 시간
    const picked: number[] = [];
    conn.goldPicked.on((g) => picked.push(g.amount));
    const acks: number[] = [];
    const off = conn.on(MoveAck, (m) => acks.push(m.seq));
    zone.last.push(GoldPickup, { entityId: 33, amount: 5 });
    expect(picked).toEqual([5]);

    // 채팅 — 보내기 도우미 · 받은 채팅 · 거절
    const chats: string[] = [];
    const rejected: number[] = [];
    conn.chatReceived.on((m) => chats.push(`${m.channel}:${m.to}:${m.text}`));
    conn.chatRejected.on((r) => rejected.push(r.code));
    expect(conn.say("안녕")).toBe(true);
    conn.sayToZone("모두");
    conn.whisper("Bob", "귓");
    conn.chat(WorldChatChannels.party, "파티");
    await until(() => chats.length === 3 && rejected.length === 1);
    expect(chats).toEqual(["1::안녕", "2::모두", "3:Bob:귓"]);
    expect(rejected).toEqual([WorldChatResultCodes.noParty]);

    // 파티 — 초대 보내기 · 받은 초대 · 수락 · 파티원 위치/HP · 떠남
    const results: string[] = [];
    let changed = 0;
    conn.party.result.on((r) => results.push(`${r.action}:${r.code}:${r.name}`));
    conn.party.changed.on(() => changed++);
    expect(conn.inviteToParty("Bob")).toBe(true);
    zone.last.push(PartyInvited, { fromId: "c-alice", fromName: "Alice" });
    zone.last.push(PartyInvited, { fromId: "c-alice", fromName: "Alice" }); // 같은 사람의 초대는 하나로
    expect(conn.party.invites.map((i) => i.fromName)).toEqual(["Alice"]);
    conn.respondPartyInvite("c-alice", true);
    expect(conn.party.invites).toEqual([]);
    await until(() => conn.party.inParty);
    expect(conn.party.isLeader("c-alice")).toBe(true);
    expect(conn.party.members.map((m) => m.id)).toEqual(["c-alice", "me"]);
    zone.last.push(PartyVitals, {
      members: [
        {
          id: "c-alice",
          level: 3,
          mapId: 2,
          channel: 0,
          instance: 9,
          entityId: 4,
          x: 0,
          z: 0,
          hpPct: 40,
          dead: false,
        },
      ],
    });
    expect(conn.party.vitals("c-alice")?.hpPct).toBe(40);
    conn.leaveParty();
    await until(() => !conn.party.inParty);
    expect(conn.party.vitals("c-alice")).toBeUndefined();
    expect(results).toEqual(["1:0:Bob", "3:0:"]);
    expect(changed).toBe(2);
    const s = conn.move(64.5, 64);
    await until(() => acks.includes(s));
    off();
    conn.move(64.7, 64);
    await until(() => conn.movement.pending === 0);
    expect(acks).toEqual([s]);
    await until(() => conn.rttMs >= 0);
    expect(conn.bytesReceived).toBeGreaterThan(0);
    conn.close();
    expect(conn.state).toBe("closed");
  });

  it("follows a transfer to another server", async () => {
    const a = new FakeZoneServer("a", 1);
    const b = new FakeZoneServer("b", 2);
    const { world } = setup([a, b]);
    const conn = await enter(world);
    const zones: number[] = [];
    conn.zoneChanged.on((z) => zones.push(z.mapId));
    a.last.push(Transfer, {
      host: "",
      port: 0,
      wsUrl: "ws://b/world",
      ticket: "b:me:t",
      mapId: 2,
      channel: 1,
      instance: 0,
      tls: false,
    });
    a.last.push(Disconnect, { reason: WorldDisconnectReasons.transferred, retryAfterMs: 0 });
    a.last.close();
    await until(() => zones.includes(2));
    expect(conn.transfers).toBe(1);
    expect(conn.state).toBe("entered");
    expect(b.tickets).toEqual(["b:me:t"]);
    conn.close();
  });

  it("crosses a seamless border on the same server without touching anything but the zone", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const events: string[] = [];
    conn.zoneChanged.on(() => events.push("zone"));
    conn.zoneCrossed.on((z) => events.push(`crossed ${z.mapId}`));
    conn.entities.onDisappeared(() => events.push("gone"));
    const state = { id: 9, x: q(90), z: q(64), yaw: 0, hpPct: 100, anim: 0, kind: 1 };
    zone.last.push(AoiUpdate, { tick: 101, appear: [state], disappear: [], updates: [] });
    zone.last.push(ZoneCrossed, {
      mapId: 2,
      channel: 1,
      originX: 80,
      originZ: 0,
      zoneWidth: 48,
      zoneHeight: size,
    });
    expect(events).toEqual(["crossed 2"]);
    expect(conn.zone).toMatchObject({ mapId: 2, originX: 80, width: size, tickRate: 20 });
    expect(conn.entities.get(9)).toBeDefined();
    expect(conn.crossings).toBe(1);
  });

  it("crosses to another server on the standby connection and keeps the screen", async () => {
    const a = new FakeZoneServer("a", 1);
    const b = new FakeZoneServer("b", 2);
    b.park = true;
    const { world, grants } = setup([a, b]);
    const conn = await enter(world);
    const events: string[] = [];
    conn.entered.on(() => events.push("entered"));
    conn.zoneCrossed.on((z) => events.push(`crossed ${z.mapId}`));
    conn.transferring.on(() => events.push("transfer"));
    conn.reconnecting.on(() => events.push("reconnect"));
    conn.entities.onDisappeared((e) => events.push(`gone ${e.id}`));
    const at = (id: number, x: number) => ({
      id,
      x: q(x),
      z: q(64),
      yaw: 0,
      hpPct: 100,
      anim: 0,
      kind: 1,
    });
    a.last.push(AoiUpdate, {
      tick: 101,
      appear: [at(8, 60), at(9, 90)],
      disappear: [],
      updates: [],
    });
    const prepare = {
      host: "",
      port: 0,
      wsUrl: "ws://b/world",
      ticket: "b:me:s",
      mapId: 2,
      channel: 1,
      tls: false,
    };

    // 다가갔다가 멀어지면 닫는다
    a.last.push(BorderPrepare, prepare);
    await until(() => b.tickets.length === 1);
    a.last.push(BorderCancel, { mapId: 2 });
    expect(b.last.closed).toBe(true);

    a.last.push(BorderPrepare, prepare);
    await until(() => b.tickets.length === 2);
    expect(conn.state).toBe("entered");
    for (let i = 1; i <= 8; i++) conn.move(64 + i, 64);

    // 옛 연결이 먼저 닫힌 뒤에 새 서버가 받아 준다 (순서는 어느 쪽이든)
    a.last.push(Disconnect, { reason: WorldDisconnectReasons.transferred, retryAfterMs: 0 });
    a.last.close();
    await tick();
    await tick();
    expect(conn.state).toBe("entered");
    b.admit(b.last, 71, 105);
    expect(events).toEqual(["crossed 2"]);
    expect(conn.zone?.mapId).toBe(2);
    expect(conn.movement.x).toBeCloseTo(72, 1); // 예측 위치는 서버가 받은 자리(71)로 튀지 않는다
    expect(conn.move(72.5, 64)).toBe(9); // 순번도 이어진다
    expect(b.moves).toHaveLength(0); // 가짜 서버: 64 에서 뛰었다고 거절
    await until(() => conn.movement.corrections === 1);

    // 새 서버가 다시 보내지 않은 것만 1초 뒤에 사라진다
    b.last.push(AoiUpdate, { tick: 106, appear: [at(9, 91)], disappear: [], updates: [] });
    expect(conn.entities.get(8)).toBeDefined();
    expect(conn.entities.get(9)?.x).toBeCloseTo(91, 1);
    await new Promise((r) => setTimeout(r, 1_050));
    b.last.push(AoiUpdate, { tick: 127, appear: [], disappear: [], updates: [] });
    expect(events).toEqual(["crossed 2", "gone 8"]);
    expect(grants).toHaveLength(1);

    // 넘어간 뒤 이 연결이 끊기면 보통 재접속
    b.park = false;
    b.last.close();
    await until(() => conn.state === "entered" && conn.reconnects === 1);
  });

  it("finishes enter and transfer only after ZoneInfo, even when it comes later", async () => {
    const a = new FakeZoneServer("a", 1);
    const b = new FakeZoneServer("b", 2);
    a.zoneInfoDelayMs = 30;
    b.zoneInfoDelayMs = 30;
    const { world } = setup([a, b]);
    const conn = await enter(world);
    expect(conn.zone?.mapId).toBe(1); // 바로 — 기다리지 않는다
    expect(conn.movement.x).toBeCloseTo(64, 2);

    a.last.push(Transfer, {
      host: "",
      port: 0,
      wsUrl: "ws://b/world",
      ticket: "b:me:t",
      mapId: 2,
      channel: 1,
      instance: 0,
      tls: false,
    });
    a.last.push(Disconnect, { reason: WorldDisconnectReasons.transferred, retryAfterMs: 0 });
    a.last.close();
    await until(() => conn.transfers === 1 && conn.state === "entered");
    expect(conn.zone?.mapId).toBe(2); // 새 서버의 ZoneInfo 까지 받은 뒤에 entered
    conn.close();
  });

  it("reconnects with a new ticket after an unexpected drop", async () => {
    const zone = new FakeZoneServer("a", 1, { me: 42 });
    const { world, grants } = setup([zone]);
    const conn = await enter(world);
    let reconnecting = 0;
    conn.reconnecting.on(() => reconnecting++);
    zone.last.close(); // 말없이 끊김
    await until(() => conn.reconnects === 1);
    expect(reconnecting).toBe(1);
    expect(conn.state).toBe("entered");
    expect(conn.entityId).toBe(42);
    expect(grants).toHaveLength(2); // 게이트웨이에서 새 티켓
    conn.close();
  });

  it("stops on duplicate kick without reconnecting", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world, grants } = setup([zone]);
    const conn = await enter(world);
    const ended: number[] = [];
    let kicked = "";
    conn.kicked.on((r) => (kicked = r));
    conn.disconnected.on((d) => ended.push(d.reason));
    zone.last.push(Kicked, { reason: "duplicate" });
    zone.last.push(Disconnect, { reason: WorldDisconnectReasons.duplicate, retryAfterMs: 0 });
    zone.last.close();
    await until(() => ended.length === 1);
    await tick();
    expect(kicked).toBe("duplicate");
    expect(ended).toEqual([WorldDisconnectReasons.duplicate]);
    expect(conn.state).toBe("closed");
    expect(conn.reconnects).toBe(0);
    expect(grants).toHaveLength(1);
  });

  it("tracks vitals, target, cooldowns, rewards and equipment through combat", async () => {
    const zone = new FakeZoneServer("a", 1);
    let now = 1000;
    const { world } = setup([zone]);
    (world.options as { now?: () => number }).now = () => now;
    const conn = await enter(world);
    const levels: number[] = [];
    const loot: number[] = [];
    conn.combat.leveledUp.on((l) => levels.push(l));
    conn.combat.lootReceived.on((m) => loot.push(...m.items.map((i) => i.itemId)));

    zone.last.push(Vitals, { hp: 80, maxHp: 100 });
    expect([conn.combat.hp, conn.combat.maxHp]).toEqual([80, 100]);

    expect(conn.selectTarget(42)).toBe(true);
    await until(() => conn.combat.targetId === 42);
    expect([conn.combat.targetKind, conn.combat.targetMaxHp]).toEqual([
      WorldEntityKinds.monster,
      50,
    ]);

    const results: number[] = [];
    conn.combat.skillResult.on((r) => results.push(r.code));
    const kills: boolean[] = [];
    conn.combat.combatEvent.on((e) => kills.push((e.flags & WorldCombatFlags.killed) !== 0));
    const first = conn.useSkill(1);
    const second = conn.useSkill(1);
    expect([first, second]).toEqual([1, 2]);
    await until(() => results.length === 2);
    expect(results).toEqual([WorldSkillResultCodes.ok, WorldSkillResultCodes.globalCooldown]);
    expect(kills).toEqual([true]);
    expect(conn.combat.cooldownOf(1)).toBe(6000);
    expect(conn.combat.cooldownOf(2)).toBe(1000); // 다른 스킬은 글로벌 쿨다운만
    now += 1500;
    expect([
      conn.combat.cooldownOf(1),
      conn.combat.cooldownOf(2),
      conn.combat.globalCooldown,
    ]).toEqual([4500, 0, 0]);

    expect([conn.combat.level, conn.combat.exp, conn.combat.expToNext]).toEqual([2, 5, 120]);
    expect(levels).toEqual([2]);
    expect([conn.combat.maxHp, conn.combat.attack]).toEqual([110, 2]);
    expect(loot).toEqual([1001]);
    expect(conn.combat.items.get(1001)).toBe(1);
    expect(conn.combat.gold).toBe(3);

    const equips: number[] = [];
    conn.combat.equipResult.on((r) => equips.push(r.code));
    conn.equip(999);
    conn.equip(1001);
    await until(() => equips.length === 2);
    expect(equips).toEqual([WorldEquipResultCodes.notOwned, WorldEquipResultCodes.ok]);
    expect(conn.combat.equipped.get(WorldEquipSlots.weapon)).toBe(1001);
    conn.close();
  });

  it("tracks trade requests, the latest window and its close, and sends trade actions", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const closed: number[] = [];
    let changed = 0;
    conn.trade.closed.on((c) => closed.push(c.reason));
    conn.trade.changed.on(() => changed++);

    zone.last.push(TradeRequested, { tradeId: "t-1", fromId: "c-2", fromName: "Bo" });
    zone.last.push(TradeRequested, { tradeId: "t-1", fromId: "c-2", fromName: "Bo" });
    expect(conn.trade.requests.map((r) => r.fromName)).toEqual(["Bo"]);
    expect(conn.respondTrade("t-1", true)).toBe(true);
    expect(conn.trade.requests).toEqual([]);

    const state = {
      tradeId: "t-1",
      partnerId: "c-2",
      partnerName: "Bo",
      version: 2,
      myGold: 0,
      myItems: [],
      myLocked: true,
      myConfirmed: false,
      theirGold: 5,
      theirItems: [{ itemId: 7, count: 2 }],
      theirLocked: true,
      theirConfirmed: false,
    };
    zone.last.push(TradeState, state);
    zone.last.push(TradeState, { ...state, version: 1, theirGold: 99 }); // 오래된 상태는 버린다
    expect([conn.trade.tradeId, conn.trade.current?.theirGold, conn.trade.canConfirm]).toEqual([
      "t-1",
      5,
      true,
    ]);

    conn.requestTrade("Bo");
    conn.offerTrade(10, [{ itemId: 1001, count: 1 }]);
    conn.lockTrade();
    conn.confirmTrade();
    await until(() => zone.received.includes(TradeConfirm.id));
    expect(zone.received.filter((id) => id >= TradeRequest.id && id <= TradeConfirm.id)).toEqual([
      TradeRespond.id,
      TradeRequest.id,
      TradeOffer.id,
      TradeLock.id,
      TradeConfirm.id,
    ]);
    expect(zone.offers[0]).toEqual({ gold: 10, items: [{ itemId: 1001, count: 1 }] });

    zone.last.push(TradeClosed, {
      tradeId: "t-9",
      reason: WorldTradeCloseReasons.expired,
      byMe: false,
    });
    expect(conn.trade.isOpen).toBe(true);
    zone.last.push(TradeClosed, {
      tradeId: "t-1",
      reason: WorldTradeCloseReasons.completed,
      byMe: false,
    });
    expect([conn.trade.isOpen, conn.trade.tradeId]).toEqual([false, ""]);
    expect(closed).toEqual([WorldTradeCloseReasons.expired, WorldTradeCloseReasons.completed]);
    expect(changed).toBe(2);

    // 다시 들어오면 (서버는 끊길 때 닫았다) 비운다
    zone.last.push(TradeState, { ...state, tradeId: "t-2" });
    zone.last.close();
    await until(() => conn.reconnects === 1 && conn.state === "entered");
    expect(conn.trade.isOpen).toBe(false);
    conn.close();
  });

  it("follows the guild state, presence, bank and invites and sends guild actions", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const events: string[] = [];
    conn.guild.changed.on(() => events.push(`changed:${conn.guild.members.length}`));
    conn.guild.presenceChanged.on((p) => events.push(`presence:${p.id}:${p.online}`));
    conn.guild.bankChanged.on((b) => events.push(`bank:${b.gold}:${b.delta}`));
    conn.guild.result.on((r) => events.push(`result:${r.action}:${r.code}`));

    zone.last.push(GuildInvited, { guildId: "g-1", guildName: "사자", fromName: "Pia" });
    zone.last.push(GuildInvited, { guildId: "g-1", guildName: "사자", fromName: "Pia" });
    expect(conn.guild.invites.map((i) => i.guildName)).toEqual(["사자"]);
    expect(conn.respondGuildInvite("g-1", true)).toBe(true);
    expect(conn.guild.invites).toEqual([]);

    zone.last.push(GuildState, {
      guildId: "g-1",
      name: "사자",
      members: [
        { id: "c-1", name: "Pia", rank: WorldGuildRanks.master, online: true },
        { id: "me", name: "나", rank: WorldGuildRanks.member, online: true },
        { id: "c-3", name: "Cy", rank: WorldGuildRanks.officer, online: false },
      ],
      bank: 30,
    });
    expect([
      conn.guild.inGuild,
      conn.guild.name,
      conn.guild.bank,
      conn.guild.rankOf("c-1"),
    ]).toEqual([true, "사자", 30, WorldGuildRanks.master]);
    zone.last.push(GuildPresence, { id: "c-3", online: true });
    expect(conn.guild.member("c-3")?.online).toBe(true);
    zone.last.push(GuildBank, { gold: 20, by: "Pia", delta: -10 });
    expect(conn.guild.bank).toBe(20);
    zone.last.push(GuildResult, {
      action: WorldGuildActions.deposit,
      code: WorldGuildResultCodes.notEnoughGold,
      name: "",
    });

    conn.createGuild("곰");
    conn.inviteToGuild("Bo");
    conn.leaveGuild();
    conn.kickFromGuild("c-3");
    conn.setGuildRank("c-3", WorldGuildRanks.member);
    conn.transferGuild("c-1");
    conn.disbandGuild();
    conn.depositToGuild(5);
    conn.withdrawFromGuild(5);
    await until(() => zone.received.includes(GuildWithdraw.id));
    expect(zone.received.filter((id) => id >= GuildCreate.id && id <= GuildWithdraw.id)).toEqual([
      GuildRespond.id,
      GuildCreate.id,
      GuildInvite.id,
      GuildLeave.id,
      GuildKick.id,
      GuildSetRank.id,
      GuildTransfer.id,
      GuildDisband.id,
      GuildDeposit.id,
      GuildWithdraw.id,
    ]);

    // 빈 GuildState = 길드가 없다
    zone.last.push(GuildState, { guildId: "", name: "", members: [], bank: 0 });
    expect(conn.guild.inGuild).toBe(false);
    expect(events).toEqual([
      "changed:3",
      "presence:c-3:true",
      "bank:20:-10",
      `result:${WorldGuildActions.deposit}:${WorldGuildResultCodes.notEnoughGold}`,
      "changed:0",
    ]);
    conn.close();
  });

  it("opens the account storage, follows its contents and closes it on reconnect", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const results: number[] = [];
    conn.storage.result.on((r) => results.push(r.code));

    zone.last.push(StorageCatalog, {
      npcs: [
        { id: 50, name: "창고지기", mapId: 1, x: 64, z: 66 },
        { id: 51, name: "숲 창고지기", mapId: 2, x: 10, z: 10 },
      ],
      slots: 50,
    });
    expect([
      conn.storage.npcsOn(1).map((n) => n.name),
      conn.storage.slots,
      conn.storage.isOpen,
    ]).toEqual([["창고지기"], 50, false]);
    conn.openStorage(50);
    zone.last.push(StorageContents, {
      npcId: 50,
      gold: 40,
      items: [{ itemId: 7, count: 3 }],
      slots: 50,
    });
    expect([
      conn.storage.openNpcId,
      conn.storage.gold,
      conn.storage.countOf(7),
      conn.storage.countOf(8),
    ]).toEqual([50, 40, 3, 0]);

    conn.depositToStorage(10, [{ itemId: 1001, count: 1 }]);
    conn.withdrawFromStorage(0, [{ itemId: 7, count: 3 }]);
    await until(() => zone.received.includes(StorageWithdraw.id));
    expect(zone.received.filter((id) => id >= StorageOpen.id && id <= StorageWithdraw.id)).toEqual([
      StorageOpen.id,
      StorageDeposit.id,
      StorageWithdraw.id,
    ]);
    expect(zone.deposits[0]).toEqual({ gold: 10, items: [{ itemId: 1001, count: 1 }] });

    // 넣기가 멀어서 거절되면 닫혔다 · 열기 거절은 그대로
    zone.last.push(StorageResult, {
      action: WorldStorageActions.open,
      code: WorldStorageResultCodes.tooFar,
      itemId: 0,
    });
    expect(conn.storage.isOpen).toBe(true);
    zone.last.push(StorageResult, {
      action: WorldStorageActions.deposit,
      code: WorldStorageResultCodes.tooFar,
      itemId: 0,
    });
    expect(conn.storage.isOpen).toBe(false);
    expect(results).toEqual([WorldStorageResultCodes.tooFar, WorldStorageResultCodes.tooFar]);

    // 다시 들어오면 닫힌다 (NPC 목록은 남는다)
    zone.last.push(StorageContents, { npcId: 50, gold: 1, items: [], slots: 50 });
    zone.last.close();
    await until(() => conn.reconnects === 1 && conn.state === "entered");
    expect([conn.storage.isOpen, conn.storage.npcs.length]).toEqual([false, 2]);
    conn.close();
  });

  it("follows the mailbox: catalog, arrivals, list, reading, claiming and deleting", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const events: string[] = [];
    conn.mail.arrived.on((unread) => events.push(`arrived:${unread}`));
    conn.mail.opened.on((c) => events.push(`opened:${c.body}`));
    conn.mail.result.on((r) => events.push(`result:${r.action}:${r.code}`));
    expect(conn.mail.available).toBe(false);
    zone.last.push(MailCatalog, { npcs: [], postage: 1, maxItems: 5, unread: 1 });
    zone.last.push(MailArrived, { unread: 2 });
    expect([conn.mail.available, conn.mail.postage, conn.mail.unread]).toEqual([true, 1, 2]);

    const base = {
      fromName: "Pia",
      subject: "선물",
      ageSeconds: 1,
      expiresInSeconds: 60,
      aboutItemId: 0,
      aboutCount: 0,
      opened: false,
    };
    zone.last.push(MailList, {
      mails: [
        { ...base, id: "m-1", kind: WorldMailKinds.player, gold: 10, claimable: true },
        { ...base, id: "m-2", kind: WorldMailKinds.system, gold: 0, claimable: false },
      ],
      items: [
        { mail: 0, itemId: 7, count: 3 },
        { mail: 0, itemId: 1001, count: 1 },
      ],
      total: 2,
      unread: 2,
    });
    expect(conn.mail.get("m-1")?.items).toEqual([
      { itemId: 7, count: 3 },
      { itemId: 1001, count: 1 },
    ]);
    expect(conn.mail.get("m-2")?.items).toEqual([]);

    conn.openMail("m-2");
    zone.last.push(MailContent, { mailId: "m-2", body: "안녕" });
    expect([conn.mail.unread, conn.mail.get("m-2")?.opened]).toEqual([1, true]);
    const reply = (action: number, code: number, mailId: string) =>
      zone.last.push(MailResult, { action, code, mailId, itemId: 0 });
    reply(WorldMailActions.claim, WorldMailResultCodes.bagFull, "m-1");
    expect(conn.mail.get("m-1")?.claimable).toBe(true);
    reply(WorldMailActions.claim, WorldMailResultCodes.ok, "m-1");
    expect([conn.mail.unread, conn.mail.get("m-1")?.claimable]).toEqual([0, false]);
    reply(WorldMailActions.delete, WorldMailResultCodes.ok, "m-1");
    expect([conn.mail.total, conn.mail.mails.map((m) => m.id)]).toEqual([1, ["m-2"]]);
    expect(events).toEqual(["arrived:2", "opened:안녕", "result:4:9", "result:4:0", "result:5:0"]);

    conn.sendMail("Bo", "제목", "본문", 5, [{ itemId: 7, count: 1 }]);
    await until(() => zone.mailSends.length === 1);
    expect(zone.mailSends[0]).toEqual({
      to: "Bo",
      subject: "제목",
      body: "본문",
      gold: 5,
      items: [{ itemId: 7, count: 1 }],
    });
    conn.close();
  });

  it("searches, lists and bids in the auction house", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const results: number[][] = [];
    conn.auction.result.on((r) => results.push([r.action, r.code, r.price]));
    zone.last.push(AuctionCatalog, {
      npcs: [],
      durations: [7200, 43200],
      listingFee: 1,
      saleFeePercent: 5,
      maxListings: 10,
    });
    expect([conn.auction.available, conn.auction.durations, conn.auction.proceeds(110)]).toEqual([
      true,
      [7200, 43200],
      105,
    ]);

    conn.searchAuctions({ text: "검" });
    conn.createAuction(1001, 1, 100, 500, 1);
    conn.bidAuction("a-1", 105);
    await until(() => zone.received.includes(AuctionBid.id));
    expect(zone.auctionSearches).toEqual([{ scope: 0, itemId: 0, text: "검", sort: 0, page: 0 }]);
    expect(zone.auctionCreates).toEqual([
      { itemId: 1001, count: 1, startPrice: 100, buyout: 500, duration: 1 },
    ]);

    const info = {
      id: "a-1",
      sellerName: "Pia",
      itemId: 1001,
      count: 1,
      price: 100,
      minBid: 105,
      buyout: 0,
      bids: 1,
      endsInSeconds: 60,
      flags: 0,
    };
    zone.last.push(AuctionPage, { scope: 0, page: 2, more: true, auctions: [info] });
    expect([conn.auction.page, conn.auction.more, conn.auction.auctions]).toEqual([
      2,
      true,
      [info],
    ]);
    zone.last.push(AuctionResult, {
      action: WorldAuctionActions.bid,
      code: WorldAuctionResultCodes.bidTooLow,
      auctionId: "a-1",
      price: 110,
    });
    expect(results).toEqual([[3, 9, 110]]);
    conn.close();
  });

  it("builds quest definitions and follows the log, progress, dialog and turn-in", async () => {
    const zone = new FakeZoneServer("a", 1);
    const { world } = setup([zone]);
    const conn = await enter(world);
    const events: string[] = [];
    conn.quests.updated.on((u) => events.push(`updated:${u.id}:${u.state}`));
    conn.quests.dialogOpened.on((d) => events.push(`dialog:${d.npcId}`));
    conn.quests.result.on((r) => events.push(`result:${r.action}:${r.code}`));
    conn.quests.questCompleted.on((c) => events.push(`completed:${c.questId}:${c.gold}`));

    zone.last.push(QuestCatalog, {
      quests: [
        {
          id: 1,
          name: "늑대 사냥",
          giver: 10,
          turnIn: 10,
          minLevel: 1,
          repeatable: false,
          exp: 150,
          gold: 30,
        },
        {
          id: 2,
          name: "보고",
          giver: 10,
          turnIn: 11,
          minLevel: 2,
          repeatable: false,
          exp: 0,
          gold: 5,
        },
      ],
      objectives: [
        { questId: 1, index: 1, kind: WorldQuestObjectiveKinds.collect, target: 7, count: 3 },
        { questId: 1, index: 0, kind: WorldQuestObjectiveKinds.kill, target: 1, count: 5 },
        { questId: 2, index: 0, kind: WorldQuestObjectiveKinds.talk, target: 11, count: 1 },
      ],
      rewards: [{ questId: 1, itemId: 1001, count: 1 }],
      npcs: [
        { id: 10, name: "장로", mapId: 1, x: 64, z: 70 },
        { id: 11, name: "정찰병", mapId: 2, x: 10, z: 10 },
      ],
    });
    expect(conn.quests.find(1)?.objectives.map((o) => o.kind)).toEqual([
      WorldQuestObjectiveKinds.kill,
      WorldQuestObjectiveKinds.collect,
    ]);
    expect(conn.quests.find(1)?.rewards.map((r) => r.itemId)).toEqual([1001]);
    expect(conn.quests.npcsOn(1).map((n) => n.name)).toEqual(["장로"]);
    expect(conn.quests.findNpc(11)?.name).toBe("정찰병");

    zone.last.push(QuestLog, {
      active: [{ id: 1, state: WorldQuestStates.active, p0: 2, p1: 1, p2: 0, p3: 0 }],
      completed: [{ id: 2, times: 1 }],
    });
    expect(conn.quests.active.get(1)?.counts).toEqual([2, 1, 0, 0]);
    expect([conn.quests.stateOf(2), conn.quests.stateOf(3)]).toEqual([
      WorldQuestStates.completed,
      WorldQuestStates.none,
    ]);

    conn.talkToNpc(10);
    conn.acceptQuest(2);
    conn.turnInQuest(1);
    await until(() => zone.received.includes(QuestTurnIn.id));
    expect(zone.received.filter((id) => id >= QuestTalk.id && id <= QuestTurnIn.id)).toEqual([
      QuestTalk.id,
      QuestAccept.id,
      QuestTurnIn.id,
    ]);

    zone.last.push(QuestUpdated, {
      id: 1,
      state: WorldQuestStates.ready,
      p0: 5,
      p1: 3,
      p2: 0,
      p3: 0,
    });
    zone.last.push(QuestDialog, { npcId: 10, offers: [], turnIns: [1] });
    zone.last.push(QuestCompleted, {
      questId: 1,
      exp: 150,
      gold: 30,
      items: [{ itemId: 1001, count: 1 }],
    });
    zone.last.push(QuestUpdated, {
      id: 1,
      state: WorldQuestStates.completed,
      p0: 0,
      p1: 0,
      p2: 0,
      p3: 0,
    });
    zone.last.push(QuestResult, {
      action: WorldQuestActions.turnIn,
      code: WorldQuestResultCodes.ok,
      questId: 1,
    });
    expect(conn.quests.dialog?.turnIns).toEqual([1]);
    expect(conn.quests.active.has(1)).toBe(false);
    expect(conn.quests.timesCompleted(1)).toBe(1);
    zone.last.push(QuestUpdated, {
      id: 2,
      state: WorldQuestStates.active,
      p0: 0,
      p1: 0,
      p2: 0,
      p3: 0,
    });
    zone.last.push(QuestUpdated, {
      id: 2,
      state: WorldQuestStates.none,
      p0: 0,
      p1: 0,
      p2: 0,
      p3: 0,
    });
    expect(conn.quests.active.size).toBe(0);
    expect(events).toEqual([
      "updated:1:2",
      "dialog:10",
      "completed:1:30",
      "updated:1:3",
      `result:${WorldQuestActions.turnIn}:0`,
      "updated:2:1",
      "updated:2:0",
    ]);
    conn.close();
  });

  it("reports a rejected entry", async () => {
    const { world } = setup([new FakeZoneServer("-wrong", 1)]);
    const result = await world.enter("c1");
    expect(result.isFailure).toBe(true);
    expect(result.error?.code).toBe(WorldErrorCodes.enterRejected);
  });
});
