import { readFileSync } from "node:fs";
import { describe, expect, it } from "vitest";
import {
  AoiUpdate,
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
  EntitySnapshot,
  type EntityState,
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
  Respawn,
  Respawned,
  SkillResult,
  Stats,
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
  ZoneInfo,
} from "./index";

// C# 와 같은 바이트를 만드는지 — model/world/golden/*.bin 은 C# 테스트(WorldProtocolTests)가 만들고 둘 다 확인한다.
// 값은 WorldProtocolTests.Samples 와 같다. 바꾸면 둘 다 바꾼다.
const goldenDir = new URL("../../../../model/world/golden/", import.meta.url);

const state = (
  id: number,
  x: number,
  z: number,
  yaw: number,
  hpPct: number,
  anim: number,
): EntityState => ({ id, x, z, yaw, hpPct, anim, kind: 0 });

// biome-ignore lint/suspicious/noExplicitAny: 코덱마다 타입이 다른 표
const samples: [string, WorldMessageCodec<any>, unknown][] = [
  ["Ping", Ping, { clientTime: 123456789 }],
  ["Pong", Pong, { clientTime: 123456789, serverTime: 4000000000 }],
  ["Disconnect", Disconnect, { reason: 3, retryAfterMs: -1 }],
  ["Enter", Enter, { ticket: "tkt-ABC_123", schemaHash: 0xdeadbeef, clientVersion: "1.2.3-한글" }],
  [
    "EnterResult",
    EnterResult,
    {
      ok: true,
      code: 0,
      entityId: 300,
      zone: 12,
      channel: 2,
      tick: 77,
      spawn: state(300, 32768, 65535, 128, 100, 1),
    },
  ],
  ["MoveInput", MoveInput, { seq: 65535, x: 1, z: 2, yaw: 255, flags: 5 }],
  [
    "EntitySnapshot",
    EntitySnapshot,
    {
      tick: 1000,
      entities: [
        state(1, 0, 0, 0, 100, 0),
        state(16384, 32768, 12345, 64, 50, 2),
        state(4294967295, 65535, 65535, 255, 0, 255),
      ],
    },
  ],
  ["ChatSend", ChatSend, { channel: 3, target: "Bob", text: "귓속말 ✉" }],
  [
    "ChatMessage",
    ChatMessage,
    { channel: 3, speakerId: 2097152, from: "앨리스", to: "Bob", text: "안녕 👋 world" },
  ],
  ["ChatResult", ChatResult, { channel: 3, code: 5 }],
  [
    "ZoneInfo",
    ZoneInfo,
    {
      mapId: 7,
      channel: 3,
      instance: 70000,
      width: 512,
      height: 256,
      viewRadius: 32,
      tickRate: 20,
      maxSpeed: 700,
    },
  ],
  ["MoveAck", MoveAck, { seq: 513, x: 40000, z: 7, corrected: true }],
  [
    "AoiUpdate",
    AoiUpdate,
    {
      tick: 4000,
      appear: [state(5, 100, 200, 10, 90, 1)],
      disappear: [7, 300],
      // 선택 필드: 하나만 · 여럿 · 하나도 없음
      updates: [{ id: 5, x: 1234 }, { id: 600, yaw: 9, hpPct: 0, anim: 3 }, { id: 1 }],
    },
  ],
  ["Kicked", Kicked, { reason: "duplicate" }],
  [
    "Transfer",
    Transfer,
    {
      host: "zone-2.example.com",
      port: 7777,
      wsUrl: "wss://zone-2.example.com/world",
      ticket: "AbC-_123",
      mapId: 2,
      channel: 3,
      instance: 0,
    },
  ],
  ["GoldPickup", GoldPickup, { entityId: 4097, amount: 25 }],
  ["TargetSelect", TargetSelect, { targetId: 128 }],
  ["TargetInfo", TargetInfo, { targetId: 128, kind: 4, hp: 350, maxHp: 70000 }],
  ["UseSkill", UseSkill, { seq: 300, skillId: 2, targetId: 0 }],
  [
    "SkillResult",
    SkillResult,
    { seq: 300, skillId: 2, code: 5, cooldownMs: 1500, globalCooldownMs: 0 },
  ],
  [
    "CombatEvent",
    CombatEvent,
    { sourceId: 9, targetId: 16384, skillId: 0, amount: 123456, flags: 3, targetHpPct: 0 },
  ],
  ["Vitals", Vitals, { hp: 0, maxHp: 4000000000 }],
  ["Died", Died, { killerId: 77, respawnMs: 5000 }],
  ["Respawn", Respawn, { point: 0 }],
  ["Respawned", Respawned, { x: 32768, z: 1, hp: 100, maxHp: 100 }],
  ["Progress", Progress, { level: 12, exp: 340, expToNext: 1000, gained: 25 }],
  [
    "LootReceived",
    LootReceived,
    {
      sourceId: 77,
      gold: 15,
      items: [
        { itemId: 1001, count: 1 },
        { itemId: 7, count: 300 },
      ],
    },
  ],
  [
    "Inventory",
    Inventory,
    { gold: 123456, items: [{ itemId: 1001, count: 2 }], equipped: [{ slot: 1, itemId: 1001 }] },
  ],
  ["Equip", Equip, { itemId: 1001 }],
  ["Unequip", Unequip, { slot: 2 }],
  ["EquipResult", EquipResult, { code: 3, slot: 1, itemId: 1001 }],
  ["Stats", Stats, { maxHp: 250, attack: 18, defense: 65535 }],
  ["PartyInvite", PartyInvite, { target: "밥" }],
  ["PartyInvited", PartyInvited, { fromId: "c-1", fromName: "앨리스" }],
  ["PartyRespond", PartyRespond, { from: "c-1", accept: true }],
  ["PartyLeave", PartyLeave, {}],
  ["PartyKick", PartyKick, { memberId: "c-2" }],
  ["PartyPromote", PartyPromote, { memberId: "c-2" }],
  ["PartySetLoot", PartySetLoot, { rule: 2 }],
  ["PartyResult", PartyResult, { action: 1, code: 7, name: "dana" }],
  [
    "PartyState",
    PartyState,
    {
      partyId: "p-9",
      leaderId: "c-1",
      lootRule: 1,
      members: [
        { id: "c-1", name: "앨리스" },
        { id: "c-2", name: "Bob" },
      ],
    },
  ],
  [
    "PartyVitals",
    PartyVitals,
    {
      members: [
        {
          id: "c-2",
          level: 12,
          mapId: 3,
          channel: 0,
          instance: 70000,
          entityId: 16384,
          x: 512,
          z: 65535,
          hpPct: 40,
          dead: false,
        },
        {
          id: "c-3",
          level: 1,
          mapId: 1,
          channel: 2,
          instance: 0,
          entityId: 5,
          x: 0,
          z: 1,
          hpPct: 0,
          dead: true,
        },
      ],
    },
  ],
  ["TradeRequest", TradeRequest, { target: "밥" }],
  ["TradeRequested", TradeRequested, { tradeId: "t-1", fromId: "c-1", fromName: "앨리스" }],
  ["TradeRespond", TradeRespond, { tradeId: "t-1", accept: true }],
  [
    "TradeOffer",
    TradeOffer,
    {
      gold: 1500,
      items: [
        { itemId: 1001, count: 1 },
        { itemId: 7, count: 300 },
      ],
    },
  ],
  ["TradeLock", TradeLock, {}],
  ["TradeConfirm", TradeConfirm, {}],
  ["TradeCancel", TradeCancel, {}],
  [
    "TradeState",
    TradeState,
    {
      tradeId: "t-1",
      partnerId: "c-2",
      partnerName: "Bob",
      version: 4,
      myGold: 1500,
      myItems: [{ itemId: 1001, count: 1 }],
      myLocked: true,
      myConfirmed: false,
      theirGold: 0,
      theirItems: [
        { itemId: 7, count: 3 },
        { itemId: 8, count: 70000 },
      ],
      theirLocked: true,
      theirConfirmed: true,
    },
  ],
  ["TradeResult", TradeResult, { action: 1, code: 4, name: "dana" }],
  ["TradeClosed", TradeClosed, { tradeId: "t-1", reason: 5, byMe: true }],
  [
    "QuestCatalog",
    QuestCatalog,
    {
      quests: [
        {
          id: 1,
          name: "늑대 사냥",
          giver: 10,
          turnIn: 11,
          minLevel: 2,
          repeatable: true,
          exp: 150,
          gold: 30,
        },
      ],
      objectives: [
        { questId: 1, index: 0, kind: 1, target: 3, count: 5 },
        { questId: 1, index: 1, kind: 2, target: 7, count: 300 },
      ],
      rewards: [{ questId: 1, itemId: 1001, count: 1 }],
      npcs: [{ id: 10, name: "장로", mapId: 1, x: 64, z: 70 }],
    },
  ],
  [
    "QuestLog",
    QuestLog,
    {
      active: [{ id: 1, state: 1, p0: 3, p1: 300, p2: 0, p3: 0 }],
      completed: [{ id: 2, times: 4 }],
    },
  ],
  ["QuestTalk", QuestTalk, { npcId: 10 }],
  ["QuestDialog", QuestDialog, { npcId: 10, offers: [1, 3], turnIns: [2] }],
  ["QuestAccept", QuestAccept, { questId: 1 }],
  ["QuestAbandon", QuestAbandon, { questId: 1 }],
  ["QuestTurnIn", QuestTurnIn, { questId: 1 }],
  ["QuestUpdated", QuestUpdated, { id: 1, state: 2, p0: 5, p1: 300, p2: 0, p3: 0 }],
  ["QuestResult", QuestResult, { action: 3, code: 9, questId: 1 }],
  [
    "QuestCompleted",
    QuestCompleted,
    { questId: 1, exp: 150, gold: 30, items: [{ itemId: 1001, count: 1 }] },
  ],
];

describe("골든 바이트 (C# 와 같음)", () => {
  for (const [name, codec, value] of samples) {
    it(name, () => {
      const golden = new Uint8Array(readFileSync(new URL(`${name}.bin`, goldenDir)));
      expect(Buffer.from(encodeFrame(codec, value)).toString("hex")).toBe(
        Buffer.from(golden).toString("hex"),
      );

      const [frame] = new FrameDecoder().push(golden);
      expect(frame?.id).toBe(codec.id);
      expect(codecsById.get(codec.id)).toBe(codec);
      expect(decodeBody(codec, frame?.body ?? new Uint8Array())).toEqual(value);
    });
  }
});
