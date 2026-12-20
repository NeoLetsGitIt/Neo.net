/**
 * 가짜 게이트웨이(HTTP 전송) + 가짜 존 서버(WebSocket 흉내)로 연결의 흐름을 본다:
 * 입장 · 이동 확인(예측) · 보정, 다른 엔터티 보간, 처리기, 존 이동(Transfer) 자동, 끊긴 뒤 재입장, kick 은 끝, 골드 줍기, 왕복 시간.
 * 실제 서버는 server.it.test.ts.
 */
import { NeoClient, type TransportRequest } from "@neo/game-client";
import {
  AoiUpdate,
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
  Inventory,
  Kicked,
  LootReceived,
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
  q16,
  SkillResult,
  Stats,
  TargetInfo,
  TargetSelect,
  Transfer,
  UseSkill,
  Vitals,
  type WorldMessageCodec,
  ZoneInfo,
} from "@neo/world-protocol";
import { describe, expect, it } from "vitest";
import {
  WorldCombatFlags,
  WorldEquipResultCodes,
  WorldEquipSlots,
  WorldSkillResultCodes,
} from "./combat";
import { WorldEntityKinds } from "./entities";
import { WorldPartyActions, WorldPartyLootRules } from "./party";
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

/** 티켓 "{서버}:{사용자}:{n}" 만 받는 존 서버. 엔터티 ID 는 사용자마다 고정 (유예 안 재입장 흉내). */
class FakeZoneServer {
  readonly sockets: FakeSocket[] = [];
  readonly tickets: string[] = [];
  readonly moves: { seq: number; x: number; z: number }[] = [];
  tick = 100;
  skillUses = 0;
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

  receive(socket: FakeSocket, id: number, body: Uint8Array): void {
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
      const info = {
        mapId: this.mapId,
        channel: 1,
        instance: 0,
        width: size,
        height: size,
        viewRadius: 32,
        tickRate: 20,
        maxSpeed: 700,
      };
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
    });
    a.last.push(Disconnect, { reason: WorldDisconnectReasons.transferred, retryAfterMs: 0 });
    a.last.close();
    await until(() => zones.includes(2));
    expect(conn.transfers).toBe(1);
    expect(conn.state).toBe("entered");
    expect(b.tickets).toEqual(["b:me:t"]);
    conn.close();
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

  it("reports a rejected entry", async () => {
    const { world } = setup([new FakeZoneServer("-wrong", 1)]);
    const result = await world.enter("c1");
    expect(result.isFailure).toBe(true);
    expect(result.error?.code).toBe(WorldErrorCodes.enterRejected);
  });
});
