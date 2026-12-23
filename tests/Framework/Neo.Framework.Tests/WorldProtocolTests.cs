using System.Buffers;
using Neo.World.Protocol;

namespace Neo.Framework.Tests;

/// <summary>
/// 월드 패킷 프로토콜 (docs/MMORPG_SERVER_DESIGN.md §5): 프레임 · 읽기/쓰기 · 생성된 메시지 · 할당 0 · C# ↔ TS 골든 바이트.
/// 골든 파일(model/world/golden/*.bin)은 TS 테스트(@neo/world-protocol)도 같은 값으로 확인한다.
/// 스키마를 바꿔 바이트가 달라지면: NEO_UPDATE_GOLDEN=1 dotnet test --filter WorldProtocolTests → 두 테스트를 다시 돌린다.
/// </summary>
public sealed class WorldProtocolTests
{
    [Fact]
    public void Frame_header_is_little_endian_length_then_message_id()
    {
        var buffer = new byte[64];
        var written = WorldFrame.Write(buffer.AsSpan(), new MoveInput { Seq = 0x0102, X = 0x0304, Z = 0x0506, Yaw = 7, Flags = 8 });

        Assert.Equal(4 + 8, written);
        Assert.Equal(new byte[] { 10, 0, 0x01, 0x01, 0x02, 0x01, 0x04, 0x03, 0x06, 0x05, 7, 8 }, buffer[..written]);
    }

    [Fact]
    public void Messages_round_trip_through_frames()
    {
        var snapshot = Samples.EntitySnapshot();
        var frame = Encode(snapshot);

        var span = (ReadOnlySpan<byte>)frame;
        Assert.True(WorldFrame.TryRead(ref span, WorldFrame.MaxLength, out var id, out var body, out var error));
        Assert.Equal(WorldFrameError.None, error);
        Assert.Equal(EntitySnapshot.TypeId, id);
        Assert.True(span.IsEmpty);

        var decoded = new EntitySnapshot();
        var reader = new WorldReader(body);
        decoded.Read(ref reader);
        reader.EnsureEnd();
        Assert.Equal(snapshot.Tick, decoded.Tick);
        Assert.Equal(snapshot.Entities, decoded.Entities);
    }

    [Theory]
    [InlineData(0u, new byte[] { 0x00 })]
    [InlineData(127u, new byte[] { 0x7F })]
    [InlineData(128u, new byte[] { 0x80, 0x01 })]
    [InlineData(16384u, new byte[] { 0x80, 0x80, 0x01 })]
    [InlineData(uint.MaxValue, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF, 0x0F })]
    public void Varint_is_unsigned_leb128(uint value, byte[] expected)
    {
        var buffer = new byte[5];
        var writer = new WorldWriter(buffer);
        writer.WriteVarUInt(value);
        Assert.Equal(expected, writer.Written.ToArray());
        Assert.Equal(expected.Length, WorldEncoding.VarUIntSize(value));

        var reader = new WorldReader(expected);
        Assert.Equal(value, reader.ReadVarUInt());
    }

    [Fact]
    public void Optional_fields_round_trip_and_unknown_mask_bits_are_rejected()
    {
        var delta = new EntityDelta { Id = 9, Z = 77, Anim = 2 };
        var buffer = new byte[delta.GetSize()];
        var writer = new WorldWriter(buffer);
        delta.Write(ref writer);
        Assert.Equal([0x09, 0x12, 77, 0, 2], buffer); // 마스크 0b10010 = z, anim

        var reader = new WorldReader(buffer);
        var decoded = default(EntityDelta);
        decoded.Read(ref reader);
        Assert.Equal(delta, decoded);
        Assert.Null(decoded.X);

        Assert.Throws<WorldProtocolException>(() =>
        {
            var bad = new WorldReader([0x09, 0x20]); // 6번째 비트 — 선택 필드는 5개
            default(EntityDelta).Read(ref bad);
        });
    }

    [Fact]
    public void Reader_rejects_truncated_and_invalid_bodies()
    {
        Assert.Throws<WorldProtocolException>(() => new WorldReader([1, 2]).ReadU32());
        Assert.Throws<WorldProtocolException>(() => new WorldReader([0xFF, 0xFF, 0xFF, 0xFF, 0x1F]).ReadVarUInt()); // 32비트 초과
        Assert.Throws<WorldProtocolException>(() => new WorldReader([2]).ReadBool());
        Assert.Throws<WorldProtocolException>(() => new WorldReader([3, 0xC3, 0x28, 0x41]).ReadString()); // 잘못된 UTF-8
        Assert.Throws<WorldProtocolException>(() => new WorldReader([0xE8, 0x07]).ReadCount()); // 1000개라는데 본문이 없다

        // 목록 개수로 큰 메모리를 잡게 하지 못한다
        var snapshot = new EntitySnapshot();
        Assert.Throws<WorldProtocolException>(() =>
        {
            var reader = new WorldReader([0, 0, 0, 0, 0xFF, 0xFF, 0x03]);
            snapshot.Read(ref reader);
        });
    }

    [Fact]
    public void Frames_split_across_segments_and_coalesced_in_one_read_are_parsed()
    {
        var a = Encode(new Ping { ClientTime = 1 });
        var b = Encode(Samples.Chat());
        var c = Encode(new MoveInput { Seq = 3 });
        var all = a.Concat(b).Concat(c).ToArray();

        // 한 번에 붙어서 온 경우
        var coalesced = new ReadOnlySequence<byte>(all);
        Assert.Equal([Ping.TypeId, ChatMessage.TypeId, MoveInput.TypeId], ReadIds(ref coalesced));
        Assert.True(coalesced.IsEmpty);

        // 바이트 하나씩 조각난 경우 (세그먼트마다 1바이트)
        var split = Segments(all.Select(x => new[] { x }).ToArray());
        Assert.Equal([Ping.TypeId, ChatMessage.TypeId, MoveInput.TypeId], ReadIds(ref split));

        // 프레임 중간까지만 온 경우: 아직 꺼내지 않는다
        var partial = new ReadOnlySequence<byte>(all, 0, a.Length + 3);
        Assert.Equal([Ping.TypeId], ReadIds(ref partial));
        Assert.Equal(3, partial.Length);
    }

    [Fact]
    public void Oversize_or_malformed_header_is_reported_before_the_body_arrives()
    {
        var tooLarge = new ReadOnlySequence<byte>(new byte[] { 0x00, 0x10, 0x01, 0x00 }); // 길이 4096, 본문은 아직 없음
        Assert.False(WorldFrame.TryRead(ref tooLarge, 1024, out _, out _, out var error));
        Assert.Equal(WorldFrameError.TooLarge, error);

        var malformed = new ReadOnlySequence<byte>(new byte[] { 0x01, 0x00, 0x01, 0x00 });
        Assert.False(WorldFrame.TryRead(ref malformed, 1024, out _, out _, out error));
        Assert.Equal(WorldFrameError.Malformed, error);
    }

    [Fact]
    public void Writing_a_body_larger_than_the_frame_limit_fails()
    {
        var chat = new ChatMessage { Text = new string('a', WorldFrame.MaxBodySize) };
        Assert.Throws<WorldProtocolException>(() => WorldFrame.Write(new byte[70_000].AsSpan(), chat));
    }

    [Fact]
    public void Encode_and_decode_do_not_allocate_when_messages_are_reused()
    {
        var buffer = new byte[WorldFrame.MaxLength + 2];
        var move = new MoveInput { Seq = 1, X = 100, Z = 200, Yaw = 3, Flags = 1 };
        var snapshot = Samples.EntitySnapshot(count: 50);
        var moveIn = new MoveInput();
        var snapshotIn = new EntitySnapshot();
        var segmented = Segments(Encode(snapshot).Chunk(97).ToArray());

        void Run()
        {
            for (var i = 0; i < 200; i++)
            {
                move.Seq = (ushort)i;
                var n = WorldFrame.Write(buffer.AsSpan(), move);
                var reader = new WorldReader(buffer.AsSpan(WorldFrame.HeaderSize, n - WorldFrame.HeaderSize));
                moveIn.Read(ref reader);

                n = WorldFrame.Write(buffer.AsSpan(), snapshot);
                reader = new WorldReader(buffer.AsSpan(WorldFrame.HeaderSize, n - WorldFrame.HeaderSize));
                snapshotIn.Read(ref reader);

                var sequence = segmented;
                WorldFrame.TryRead(ref sequence, WorldFrame.MaxLength, out _, out var body, out _);
                body.CopyTo(buffer);
            }
        }

        Run(); // 준비 (JIT · 목록 용량)
        Assert.Equal(0, Allocations.OnFreshThread(Run));
        Assert.Equal(snapshot.Entities, snapshotIn.Entities);
    }

    [Fact]
    public void Generated_ids_and_schema_hash_are_exposed()
    {
        Assert.Equal(0x0101, WorldMessageIds.MoveInput);
        Assert.Equal(MoveInput.TypeId, new MoveInput().MessageId);
        Assert.NotEqual(0u, WorldProtocolInfo.SchemaHash);
    }

    [Fact]
    public void Q16_maps_the_range_onto_sixteen_bits()
    {
        Assert.Equal(0, Q16.Encode(-5, 0, 1000));
        Assert.Equal(ushort.MaxValue, Q16.Encode(2000, 0, 1000));
        Assert.Equal(32768, Q16.Encode(500, 0, 1000));
        Assert.InRange(Q16.Decode(Q16.Encode(123.4f, 0, 1000), 0, 1000), 123.38f, 123.42f);
    }

    /// <summary>C# 와 TS 가 같은 값에서 같은 바이트를 만든다 (TS: clients/packages/neo-world-protocol/src/golden.test.ts).</summary>
    [Fact]
    public void Encoding_matches_golden_bytes_shared_with_typescript()
    {
        var dir = Path.Combine(RepoRoot(), "model", "world", "golden");
        var update = Environment.GetEnvironmentVariable("NEO_UPDATE_GOLDEN") == "1";
        foreach (var (name, message, fresh) in Samples.All())
        {
            var bytes = Encode(message);
            var path = Path.Combine(dir, name + ".bin");
            if (update)
            {
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(path, bytes);
                continue;
            }

            Assert.True(File.Exists(path), $"{path} 가 없습니다 — NEO_UPDATE_GOLDEN=1 로 만드세요.");
            var golden = File.ReadAllBytes(path);
            Assert.True(golden.AsSpan().SequenceEqual(bytes), $"{name}: 인코딩이 골든 파일과 다릅니다.\n  기대 {Convert.ToHexString(golden)}\n  실제 {Convert.ToHexString(bytes)}");

            // 골든 → 읽기 → 다시 쓰기 = 같은 바이트
            var span = (ReadOnlySpan<byte>)golden;
            Assert.True(WorldFrame.TryRead(ref span, WorldFrame.MaxLength, out var id, out var body, out _));
            Assert.Equal(message.MessageId, id);
            var decoded = fresh();
            var reader = new WorldReader(body);
            decoded.Read(ref reader);
            reader.EnsureEnd();
            Assert.Equal(golden, Encode(decoded));
        }
    }

    internal static byte[] Encode<T>(T message) where T : IWorldMessage
    {
        var buffer = new byte[WorldFrame.HeaderSize + message.GetSize()];
        WorldFrame.Write(buffer.AsSpan(), message);
        return buffer;
    }

    private static List<ushort> ReadIds(ref ReadOnlySequence<byte> buffer)
    {
        var ids = new List<ushort>();
        while (WorldFrame.TryRead(ref buffer, WorldFrame.MaxLength, out var id, out _, out var error))
        {
            Assert.Equal(WorldFrameError.None, error);
            ids.Add(id);
        }

        return ids;
    }

    internal static ReadOnlySequence<byte> Segments(byte[][] parts)
    {
        var first = new Segment(parts[0], 0);
        var last = first;
        foreach (var part in parts.Skip(1))
        {
            last = last.Append(part);
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Neo.net.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Neo.net.sln 을 찾을 수 없습니다.");
    }

    /// <summary>골든 값 — TS 테스트(golden.test.ts)에 같은 값이 있다. 바꾸면 둘 다 바꾼다.</summary>
    internal static class Samples
    {
        public static EntityState State(uint id, ushort x, ushort z, byte yaw, byte hp, byte anim) =>
            new() { Id = id, X = x, Z = z, Yaw = yaw, HpPct = hp, Anim = anim };

        public static EntitySnapshot EntitySnapshot(int count = 0)
        {
            var snapshot = new EntitySnapshot { Tick = 1000 };
            if (count == 0)
            {
                snapshot.Entities.Add(State(1, 0, 0, 0, 100, 0));
                snapshot.Entities.Add(State(16384, 32768, 12345, 64, 50, 2));
                snapshot.Entities.Add(State(uint.MaxValue, 65535, 65535, 255, 0, 255));
            }

            for (var i = 0; i < count; i++)
            {
                snapshot.Entities.Add(State((uint)(i * 37), (ushort)(i * 1000), (ushort)(i * 7), (byte)i, 100, 1));
            }

            return snapshot;
        }

        public static ChatMessage Chat() => new() { Channel = 3, SpeakerId = 2097152, From = "앨리스", To = "Bob", Text = "안녕 👋 world" };

        public static IEnumerable<(string Name, IWorldMessage Message, Func<IWorldMessage> Fresh)> All()
        {
            yield return ("Ping", new Ping { ClientTime = 123456789 }, () => new Ping());
            yield return ("Pong", new Pong { ClientTime = 123456789, ServerTime = 4000000000 }, () => new Pong());
            yield return ("Disconnect", new Disconnect { Reason = 3, RetryAfterMs = -1 }, () => new Disconnect());
            yield return ("Enter", new Enter { Ticket = "tkt-ABC_123", SchemaHash = 0xDEADBEEF, ClientVersion = "1.2.3-한글" }, () => new Enter());
            yield return ("EnterResult", new EnterResult { Ok = true, Code = 0, EntityId = 300, Zone = 12, Channel = 2, Tick = 77, Spawn = State(300, 32768, 65535, 128, 100, 1) }, () => new EnterResult());
            yield return ("MoveInput", new MoveInput { Seq = 65535, X = 1, Z = 2, Yaw = 255, Flags = 5 }, () => new MoveInput());
            yield return ("EntitySnapshot", EntitySnapshot(), () => new EntitySnapshot());
            yield return ("ChatSend", new ChatSend { Channel = 3, Target = "Bob", Text = "귓속말 ✉" }, () => new ChatSend());
            yield return ("ChatMessage", Chat(), () => new ChatMessage());
            yield return ("ChatResult", new ChatResult { Channel = 3, Code = 5 }, () => new ChatResult());
            yield return ("UdpOffer", new UdpOffer { Port = 7777, ChannelId = 4000000000, Key = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=" }, () => new UdpOffer());
            yield return ("ZoneInfo", new ZoneInfo { MapId = 7, Channel = 3, Instance = 70000, Width = 512, Height = 256, ViewRadius = 32, TickRate = 20, MaxSpeed = 700, Continent = 1, OriginX = 192, OriginZ = 0, ZoneWidth = 320, ZoneHeight = 256 }, () => new ZoneInfo());
            yield return ("ZoneCrossed", new ZoneCrossed { MapId = 2, Channel = 3, OriginX = 192, OriginZ = 64, ZoneWidth = 192, ZoneHeight = 300 }, () => new ZoneCrossed());
            yield return ("BorderPrepare", new BorderPrepare { Host = "zone-2.example.com", Port = 7777, WsUrl = "", Ticket = "AbC-_123", MapId = 2, Channel = 3, Tls = true }, () => new BorderPrepare());
            yield return ("BorderCancel", new BorderCancel { MapId = 2 }, () => new BorderCancel());
            yield return ("MoveAck", new MoveAck { Seq = 513, X = 40000, Z = 7, Corrected = true }, () => new MoveAck());
            yield return ("AoiUpdate", AoiUpdate(), () => new AoiUpdate());
            yield return ("EntityInfos", EntityInfos(), () => new EntityInfos());
            yield return ("Kicked", new Kicked { Reason = "duplicate" }, () => new Kicked());
            yield return ("Transfer", new Transfer { Host = "zone-2.example.com", Port = 7777, WsUrl = "wss://zone-2.example.com/world", Ticket = "AbC-_123", MapId = 2, Channel = 3, Instance = 0, Tls = true }, () => new Transfer());
            yield return ("GoldPickup", new GoldPickup { EntityId = 4097, Amount = 25 }, () => new GoldPickup());
            yield return ("TargetSelect", new TargetSelect { TargetId = 128 }, () => new TargetSelect());
            yield return ("TargetInfo", new TargetInfo { TargetId = 128, Kind = 4, Hp = 350, MaxHp = 70000 }, () => new TargetInfo());
            yield return ("UseSkill", new UseSkill { Seq = 300, SkillId = 2, TargetId = 0 }, () => new UseSkill());
            yield return ("SkillResult", new SkillResult { Seq = 300, SkillId = 2, Code = 5, CooldownMs = 1500, GlobalCooldownMs = 0 }, () => new SkillResult());
            yield return ("CombatEvent", new CombatEvent { SourceId = 9, TargetId = 16384, SkillId = 0, Amount = 123456, Flags = 3, TargetHpPct = 0 }, () => new CombatEvent());
            yield return ("Vitals", new Vitals { Hp = 0, MaxHp = 4000000000 }, () => new Vitals());
            yield return ("Died", new Died { KillerId = 77, RespawnMs = 5000 }, () => new Died());
            yield return ("Respawn", new Respawn { Point = 0 }, () => new Respawn());
            yield return ("Respawned", new Respawned { X = 32768, Z = 1, Hp = 100, MaxHp = 100 }, () => new Respawned());
            yield return ("Progress", new Progress { Level = 12, Exp = 340, ExpToNext = 1000, Gained = 25 }, () => new Progress());
            yield return ("LootReceived", Loot(), () => new LootReceived());
            yield return ("Inventory", Inventory(), () => new Inventory());
            yield return ("Equip", new Equip { ItemId = 1001 }, () => new Equip());
            yield return ("Unequip", new Unequip { Slot = 2 }, () => new Unequip());
            yield return ("EquipResult", new EquipResult { Code = 3, Slot = 1, ItemId = 1001 }, () => new EquipResult());
            yield return ("Stats", new Stats { MaxHp = 250, Attack = 18, Defense = 65535 }, () => new Stats());
            yield return ("PartyInvite", new PartyInvite { Target = "밥" }, () => new PartyInvite());
            yield return ("PartyInvited", new PartyInvited { FromId = "c-1", FromName = "앨리스" }, () => new PartyInvited());
            yield return ("PartyRespond", new PartyRespond { From = "c-1", Accept = true }, () => new PartyRespond());
            yield return ("PartyLeave", new PartyLeave(), () => new PartyLeave());
            yield return ("PartyKick", new PartyKick { MemberId = "c-2" }, () => new PartyKick());
            yield return ("PartyPromote", new PartyPromote { MemberId = "c-2" }, () => new PartyPromote());
            yield return ("PartySetLoot", new PartySetLoot { Rule = 2 }, () => new PartySetLoot());
            yield return ("PartyResult", new PartyResult { Action = 1, Code = 7, Name = "dana" }, () => new PartyResult());
            var state = new PartyState { PartyId = "p-9", LeaderId = "c-1", LootRule = 1 };
            state.Members.Add(new PartyMember { Id = "c-1", Name = "앨리스" });
            state.Members.Add(new PartyMember { Id = "c-2", Name = "Bob" });
            yield return ("PartyState", state, () => new PartyState());
            var vitals = new PartyVitals();
            vitals.Members.Add(new PartyMemberVitals { Id = "c-2", Level = 12, MapId = 3, Channel = 0, Instance = 70000, EntityId = 16384, X = 512, Z = 65535, HpPct = 40, Dead = false });
            vitals.Members.Add(new PartyMemberVitals { Id = "c-3", Level = 1, MapId = 1, Channel = 2, Instance = 0, EntityId = 5, X = 0, Z = 1, HpPct = 0, Dead = true });
            yield return ("PartyVitals", vitals, () => new PartyVitals());
            yield return ("TradeRequest", new TradeRequest { Target = "밥" }, () => new TradeRequest());
            yield return ("TradeRequested", new TradeRequested { TradeId = "t-1", FromId = "c-1", FromName = "앨리스" }, () => new TradeRequested());
            yield return ("TradeRespond", new TradeRespond { TradeId = "t-1", Accept = true }, () => new TradeRespond());
            var offer = new TradeOffer { Gold = 1500 };
            offer.Items.Add(new ItemStack { ItemId = 1001, Count = 1 });
            offer.Items.Add(new ItemStack { ItemId = 7, Count = 300 });
            yield return ("TradeOffer", offer, () => new TradeOffer());
            yield return ("TradeLock", new TradeLock(), () => new TradeLock());
            yield return ("TradeConfirm", new TradeConfirm(), () => new TradeConfirm());
            yield return ("TradeCancel", new TradeCancel(), () => new TradeCancel());
            var trade = new TradeState { TradeId = "t-1", PartnerId = "c-2", PartnerName = "Bob", Version = 4, MyGold = 1500, MyLocked = true, MyConfirmed = false, TheirGold = 0, TheirLocked = true, TheirConfirmed = true };
            trade.MyItems.Add(new ItemStack { ItemId = 1001, Count = 1 });
            trade.TheirItems.Add(new ItemStack { ItemId = 7, Count = 3 });
            trade.TheirItems.Add(new ItemStack { ItemId = 8, Count = 70000 });
            yield return ("TradeState", trade, () => new TradeState());
            yield return ("TradeResult", new TradeResult { Action = 1, Code = 4, Name = "dana" }, () => new TradeResult());
            yield return ("TradeClosed", new TradeClosed { TradeId = "t-1", Reason = 5, ByMe = true }, () => new TradeClosed());
            var catalog = new QuestCatalog();
            catalog.Quests.Add(new QuestInfo { Id = 1, Name = "늑대 사냥", Giver = 10, TurnIn = 11, MinLevel = 2, Repeatable = true, Exp = 150, Gold = 30 });
            catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = 1, Index = 0, Kind = 1, Target = 3, Count = 5 });
            catalog.Objectives.Add(new QuestObjectiveInfo { QuestId = 1, Index = 1, Kind = 2, Target = 7, Count = 300 });
            catalog.Rewards.Add(new QuestRewardInfo { QuestId = 1, ItemId = 1001, Count = 1 });
            catalog.Npcs.Add(new QuestNpcInfo { Id = 10, Name = "장로", MapId = 1, X = 64, Z = 70 });
            yield return ("QuestCatalog", catalog, () => new QuestCatalog());
            var log = new QuestLog();
            log.Active.Add(new QuestEntry { Id = 1, State = 1, P0 = 3, P1 = 300, P2 = 0, P3 = 0 });
            log.Completed.Add(new QuestDone { Id = 2, Times = 4 });
            yield return ("QuestLog", log, () => new QuestLog());
            yield return ("QuestTalk", new QuestTalk { NpcId = 10 }, () => new QuestTalk());
            var dialog = new QuestDialog { NpcId = 10 };
            dialog.Offers.Add(1);
            dialog.Offers.Add(3);
            dialog.TurnIns.Add(2);
            yield return ("QuestDialog", dialog, () => new QuestDialog());
            yield return ("QuestAccept", new QuestAccept { QuestId = 1 }, () => new QuestAccept());
            yield return ("QuestAbandon", new QuestAbandon { QuestId = 1 }, () => new QuestAbandon());
            yield return ("QuestTurnIn", new QuestTurnIn { QuestId = 1 }, () => new QuestTurnIn());
            yield return ("QuestUpdated", new QuestUpdated { Id = 1, State = 2, P0 = 5, P1 = 300, P2 = 0, P3 = 0 }, () => new QuestUpdated());
            yield return ("QuestResult", new QuestResult { Action = 3, Code = 9, QuestId = 1 }, () => new QuestResult());
            var completed = new QuestCompleted { QuestId = 1, Exp = 150, Gold = 30 };
            completed.Items.Add(new ItemStack { ItemId = 1001, Count = 1 });
            yield return ("QuestCompleted", completed, () => new QuestCompleted());
            yield return ("GuildCreate", new GuildCreate { Name = "사자 길드" }, () => new GuildCreate());
            yield return ("GuildInvite", new GuildInvite { Target = "밥" }, () => new GuildInvite());
            yield return ("GuildInvited", new GuildInvited { GuildId = "g-1", GuildName = "사자 길드", FromName = "앨리스" }, () => new GuildInvited());
            yield return ("GuildRespond", new GuildRespond { GuildId = "g-1", Accept = true }, () => new GuildRespond());
            yield return ("GuildLeave", new GuildLeave(), () => new GuildLeave());
            yield return ("GuildKick", new GuildKick { MemberId = "c-2" }, () => new GuildKick());
            yield return ("GuildSetRank", new GuildSetRank { MemberId = "c-2", Rank = 2 }, () => new GuildSetRank());
            yield return ("GuildTransfer", new GuildTransfer { MemberId = "c-2" }, () => new GuildTransfer());
            yield return ("GuildDisband", new GuildDisband(), () => new GuildDisband());
            yield return ("GuildDeposit", new GuildDeposit { Gold = 300 }, () => new GuildDeposit());
            yield return ("GuildWithdraw", new GuildWithdraw { Gold = 70000 }, () => new GuildWithdraw());
            var guild = new GuildState { GuildId = "g-1", Name = "사자 길드", Bank = 1500 };
            guild.Members.Add(new GuildMemberInfo { Id = "c-1", Name = "앨리스", Rank = 1, Online = true });
            guild.Members.Add(new GuildMemberInfo { Id = "c-2", Name = "Bob", Rank = 3, Online = false });
            yield return ("GuildState", guild, () => new GuildState());
            yield return ("GuildPresence", new GuildPresence { Id = "c-2", Online = true }, () => new GuildPresence());
            yield return ("GuildBank", new GuildBank { Gold = 1200, By = "Bob", Delta = -300 }, () => new GuildBank());
            yield return ("GuildResult", new GuildResult { Action = 10, Code = 12, Name = "사자 길드" }, () => new GuildResult());
            var storageCatalog = new StorageCatalog { Slots = 50 };
            storageCatalog.Npcs.Add(new QuestNpcInfo { Id = 50, Name = "창고지기", MapId = 1, X = 64, Z = 66 });
            yield return ("StorageCatalog", storageCatalog, () => new StorageCatalog());
            yield return ("StorageOpen", new StorageOpen { NpcId = 50 }, () => new StorageOpen());
            var contents = new StorageContents { NpcId = 50, Gold = 70000, Slots = 50 };
            contents.Items.Add(new ItemStack { ItemId = 1001, Count = 1 });
            contents.Items.Add(new ItemStack { ItemId = 7, Count = 300 });
            yield return ("StorageContents", contents, () => new StorageContents());
            var deposit = new StorageDeposit { Gold = 40 };
            deposit.Items.Add(new ItemStack { ItemId = 20, Count = 1 });
            yield return ("StorageDeposit", deposit, () => new StorageDeposit());
            var withdraw = new StorageWithdraw { Gold = 0 };
            withdraw.Items.Add(new ItemStack { ItemId = 7, Count = 3 });
            yield return ("StorageWithdraw", withdraw, () => new StorageWithdraw());
            yield return ("StorageResult", new StorageResult { Action = 2, Code = 7, ItemId = 21 }, () => new StorageResult());
            var mailCatalog = new MailCatalog { Postage = 1, MaxItems = 5, Unread = 3 };
            mailCatalog.Npcs.Add(new QuestNpcInfo { Id = 60, Name = "우편함", MapId = 1, X = 60, Z = 62 });
            yield return ("MailCatalog", mailCatalog, () => new MailCatalog());
            yield return ("MailListRequest", new MailListRequest(), () => new MailListRequest());
            var mailList = new MailList { Total = 300, Unread = 1 };
            mailList.Mails.Add(new MailInfo { Id = "m-1", Kind = 1, FromName = "앨리스", Subject = "선물", Gold = 100, Claimable = true, Opened = false, AgeSeconds = 60, ExpiresInSeconds = 86400 });
            mailList.Mails.Add(new MailInfo { Id = "m-2", Kind = 5, FromName = "", Subject = "", Gold = 70000, Claimable = false, Opened = true, AgeSeconds = 300, ExpiresInSeconds = 0, AboutItemId = 1001, AboutCount = 1 });
            mailList.Items.Add(new MailItem { Mail = 0, ItemId = 7, Count = 300 });
            yield return ("MailList", mailList, () => new MailList());
            yield return ("MailOpen", new MailOpen { MailId = "m-1" }, () => new MailOpen());
            yield return ("MailContent", new MailContent { MailId = "m-1", Body = "잘 써\n— 앨리스" }, () => new MailContent());
            var mailSend = new MailSend { To = "밥", Subject = "선물", Body = "잘 써", Gold = 100 };
            mailSend.Items.Add(new ItemStack { ItemId = 7, Count = 3 });
            yield return ("MailSend", mailSend, () => new MailSend());
            yield return ("MailClaim", new MailClaim { MailId = "m-1" }, () => new MailClaim());
            yield return ("MailDelete", new MailDelete { MailId = "m-1" }, () => new MailDelete());
            yield return ("MailArrived", new MailArrived { Unread = 4 }, () => new MailArrived());
            yield return ("MailResult", new MailResult { Action = 1, Code = 7, MailId = "", ItemId = 21 }, () => new MailResult());
            var auctionCatalog = new AuctionCatalog { ListingFee = 1, SaleFeePercent = 5, MaxListings = 10 };
            auctionCatalog.Npcs.Add(new QuestNpcInfo { Id = 70, Name = "경매인", MapId = 1, X = 68, Z = 62 });
            auctionCatalog.Durations.AddRange([7200u, 43200u, 86400u]);
            yield return ("AuctionCatalog", auctionCatalog, () => new AuctionCatalog());
            yield return ("AuctionSearch", new AuctionSearch { Scope = 0, ItemId = 0, Text = "검", Sort = 1, Page = 2 }, () => new AuctionSearch());
            var auctionPage = new AuctionPage { Scope = 0, Page = 2, More = true };
            auctionPage.Auctions.Add(new AuctionInfo { Id = "a-1", SellerName = "앨리스", ItemId = 1001, Count = 1, Price = 100, MinBid = 105, Buyout = 70000, Bids = 3, EndsInSeconds = 7200, Flags = 2 });
            yield return ("AuctionPage", auctionPage, () => new AuctionPage());
            yield return ("AuctionCreate", new AuctionCreate { ItemId = 1001, Count = 1, StartPrice = 100, Buyout = 500, Duration = 2 }, () => new AuctionCreate());
            yield return ("AuctionBid", new AuctionBid { AuctionId = "a-1", Amount = 105 }, () => new AuctionBid());
            yield return ("AuctionBuyout", new AuctionBuyout { AuctionId = "a-1" }, () => new AuctionBuyout());
            yield return ("AuctionCancel", new AuctionCancel { AuctionId = "a-1" }, () => new AuctionCancel());
            yield return ("AuctionResult", new AuctionResult { Action = 3, Code = 9, AuctionId = "a-1", Price = 105 }, () => new AuctionResult());
        }

        public static LootReceived Loot()
        {
            var loot = new LootReceived { SourceId = 77, Gold = 15 };
            loot.Items.Add(new ItemStack { ItemId = 1001, Count = 1 });
            loot.Items.Add(new ItemStack { ItemId = 7, Count = 300 });
            return loot;
        }

        public static Inventory Inventory()
        {
            var inventory = new Inventory { Gold = 123456 };
            inventory.Items.Add(new ItemStack { ItemId = 1001, Count = 2 });
            inventory.Equipped.Add(new EquippedItem { Slot = 1, ItemId = 1001 });
            return inventory;
        }

        public static EntityInfos EntityInfos()
        {
            var infos = new EntityInfos();
            infos.Entities.Add(new EntityInfo { Id = 5, Level = 12, Name = "하나", Weapon = 1001, Armor = 1002 });
            infos.Entities.Add(new EntityInfo { Id = 300, Type = 2, Name = "늑대" });
            return infos;
        }

        /// <summary>선택 필드: 하나만 · 여럿 · 하나도 없음.</summary>
        public static AoiUpdate AoiUpdate()
        {
            var update = new AoiUpdate { Tick = 4000 };
            update.Appear.Add(State(5, 100, 200, 10, 90, 1));
            update.Disappear.AddRange([7u, 300u]);
            update.Updates.Add(new EntityDelta { Id = 5, X = 1234 });
            update.Updates.Add(new EntityDelta { Id = 600, Yaw = 9, HpPct = 0, Anim = 3 });
            update.Updates.Add(new EntityDelta { Id = 1 });
            return update;
        }
    }
}
