using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo.World;
using Neo.World.Protocol;
using Neo.World.Zones;
using Xunit.Abstractions;

namespace Neo.Framework.Tests;

/// <summary>
/// 존 시뮬레이션 · AOI (docs/MMORPG_SERVER_DESIGN.md §8, M2): 결정적 틱, 서버 권위 이동, 그리드 AOI 입장 · 퇴장 · 델타,
/// 거리별 주기, 송신 예산 · 우선순위, 틱 경로 할당 0, 부하 측정(봇).
/// 존은 틱 워커 없이 <c>RunTick()</c> 을 직접 불러 돌린다 — 같은 입력이면 같은 결과.
/// </summary>
public sealed class WorldZoneTests(ITestOutputHelper output)
{
    private static ZoneDefinition Map(int npcs = 0, int width = 256, float view = 32, bool wall = true) => new()
    {
        MapId = 1, Width = width, Height = width, ViewRadius = view, MaxSpeed = 7, TickRate = 20, Npcs = npcs,
        Obstacles = wall ? [new ZoneRect { X = 60, Z = 0, Width = 2, Height = width }] : [], // x=60~62 세로 벽
    };

    private static Zone NewZone(ZoneDefinition? map = null, Action<WorldOptions>? configure = null, int seed = 7)
    {
        var options = new WorldOptions();
        configure?.Invoke(options);
        return new Zone(new ZoneId(1, 1), map ?? Map(), options, seed);
    }

    private static FakeSession Join(Zone zone, float x, float z)
    {
        var session = new FakeSession();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session });
        zone.RunTick();
        zone.Teleport(session.Id, x, z);
        zone.RunTick();
        session.Clear();
        return session;
    }

    private static void Move(Zone zone, FakeSession s, ushort seq, float x, float z, byte yaw = 0)
    {
        zone.TryEnqueue(ZoneCommand.Move(s, new MoveInput
        {
            Seq = seq, X = Q16.Encode(x, 0, zone.Definition.Width), Z = Q16.Encode(z, 0, zone.Definition.Height), Yaw = yaw,
        }));
    }

    private static (float X, float Z) Position(Zone zone, FakeSession s)
    {
        Assert.True(zone.TryGetPlayer(s.Id, out var slot));
        return (zone.Store.X[slot], zone.Store.Z[slot]);
    }

    private static uint EntityId(Zone zone, FakeSession s)
    {
        Assert.True(zone.TryGetPlayer(s.Id, out var slot));
        return zone.Store.Ids[slot];
    }

    [Fact]
    public void Join_sends_enter_result_and_zone_info()
    {
        var zone = NewZone();
        var session = new FakeSession();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session });
        zone.RunTick();

        var result = session.Single<EnterResult>();
        Assert.True(result.Ok);
        Assert.Equal(EntityId(zone, session), result.EntityId);
        var info = session.Single<ZoneInfo>();
        Assert.Equal(256, info.Width);
        Assert.Equal(20, info.TickRate);
        Assert.Equal(700, info.MaxSpeed);
        Assert.Equal(1, zone.PlayerCount);
        Assert.Equal(1, session.Flushes);
    }

    [Fact]
    public void Same_inputs_give_the_same_state_deterministic_ticks()
    {
        float[] Run()
        {
            var zone = NewZone(Map(npcs: 50));
            var a = Join(zone, 20, 20);
            var b = Join(zone, 30, 30);
            for (ushort i = 1; i <= 40; i++)
            {
                Move(zone, a, i, 20 + i * 0.3f, 20);
                Move(zone, b, i, 30, 30 + i * 0.3f);
                zone.RunTick();
            }

            return Enumerable.Range(0, zone.Store.High).SelectMany(s => new[] { zone.Store.X[s], zone.Store.Z[s] }).ToArray();
        }

        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void Movement_within_max_speed_is_accepted_and_acked()
    {
        var zone = NewZone();
        var s = Join(zone, 20, 20);

        Move(zone, s, 1, 20.3f, 20); // 7m/s × 50ms = 0.35m
        zone.RunTick();

        var ack = s.Single<MoveAck>();
        Assert.Equal(1, ack.Seq);
        Assert.False(ack.Corrected);
        Assert.Equal(20.3f, Position(zone, s).X, 0.01f);
    }

    [Fact]
    public void Walking_right_after_entering_survives_a_late_tick()
    {
        // 입장 틱 바로 다음 틱이 밀려(틱 초과 — 따라잡지 않는다) 6m/s 걸음 두 입력이 한 틱에 들어온다.
        // 예산이 0 에서 시작하면 0.6m > 0.4m 로 보정됐다 (존 이동 직후 샘플 테스트가 드물게 보정 1).
        var zone = NewZone();
        var s = new FakeSession();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = s });
        zone.RunTick();
        zone.Teleport(s.Id, 20, 20); // 벽(x=60)에서 먼 곳 — 틱은 돌리지 않는다
        var (x, z) = Position(zone, s);
        s.Clear();

        Move(zone, s, 1, x + 0.3f, z);
        Move(zone, s, 2, x + 0.6f, z);
        zone.RunTick();

        Assert.All(s.Of<MoveAck>(), ack => Assert.False(ack.Corrected));
        Assert.Equal(x + 0.6f, Position(zone, s).X, 0.01f);
    }

    [Fact]
    public void Speed_hack_is_rejected_and_corrected_to_the_server_position()
    {
        var zone = NewZone();
        var s = Join(zone, 20, 20);

        Move(zone, s, 1, 45, 20); // 25m 를 한 틱에
        zone.RunTick();

        var ack = s.Single<MoveAck>();
        Assert.True(ack.Corrected);
        Assert.Equal(Q16.Encode(20, 0, 256), ack.X);
        Assert.Equal((20f, 20f), Position(zone, s));

        // 예산은 쌓이지만 0.5초분(3.5m)까지만 — 오래 서 있다가 순간이동하는 것도 막는다
        for (var i = 0; i < 40; i++)
        {
            zone.RunTick();
        }

        s.Clear();
        Move(zone, s, 2, 25, 20);
        zone.RunTick();
        Assert.True(s.Single<MoveAck>().Corrected);
        Move(zone, s, 3, 23.4f, 20);
        zone.RunTick();
        Assert.False(s.Last<MoveAck>().Corrected);
    }

    [Fact]
    public void Walls_and_out_of_order_inputs_are_rejected()
    {
        var zone = NewZone();
        var s = Join(zone, 59.9f, 20);
        for (var i = 0; i < 40; i++)
        {
            zone.RunTick(); // 예산을 채워 둔다 — 거절 이유가 속도가 아니라 벽이 되도록
        }

        s.Clear();

        Move(zone, s, 5, 62.2f, 20); // x=60~62 벽 너머로
        zone.RunTick();
        Assert.True(s.Single<MoveAck>().Corrected);
        Assert.Equal(59.9f, Position(zone, s).X, 0.01f);

        s.Clear();
        Move(zone, s, 4, 59.8f, 20); // 오래된 번호 — 무시 (확인도 없음)
        zone.RunTick();
        Assert.Empty(s.Of<MoveAck>());
        Assert.Equal(59.9f, Position(zone, s).X, 0.01f);
    }

    [Fact]
    public void Aoi_appear_and_disappear_when_crossing_cell_boundaries()
    {
        // 셀 32m: A 는 (40, 40) = 셀 (1,1) → 셀 0~2 (x < 96) 를 본다
        var zone = NewZone();
        var a = Join(zone, 40, 40);
        var b = Join(zone, 100, 40); // 셀 3 — 안 보인다
        zone.RunTick();
        Assert.DoesNotContain(a.Of<AoiUpdate>().SelectMany(u => u.Appear), e => e.Id == EntityId(zone, b));

        zone.Teleport(b.Id, 95.5f, 40); // 셀 2 로 경계를 넘는다
        a.Clear();
        zone.RunTick();
        var appear = Assert.Single(a.Single<AoiUpdate>().Appear);
        Assert.Equal(EntityId(zone, b), appear.Id);
        Assert.Equal(Q16.Encode(95.5f, 0, 256), appear.X);

        // B 쪽에서도 A 가 들어왔다 (셀 2 는 셀 1 을 본다)
        Assert.Contains(b.Of<AoiUpdate>().SelectMany(u => u.Appear), e => e.Id == EntityId(zone, a));

        zone.Teleport(b.Id, 96.5f, 40); // 다시 셀 3
        a.Clear();
        zone.RunTick();
        Assert.Equal([EntityId(zone, b)], a.Single<AoiUpdate>().Disappear);

        // 나간 플레이어는 퇴장으로
        zone.Teleport(b.Id, 50, 40);
        zone.RunTick();
        var bId = EntityId(zone, b);
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Leave, Session = b });
        a.Clear();
        zone.RunTick();
        Assert.Equal([bId], a.Single<AoiUpdate>().Disappear);
        Assert.Equal(1, zone.PlayerCount);
    }

    [Fact]
    public void Delta_carries_only_the_fields_that_changed()
    {
        var zone = NewZone();
        var a = Join(zone, 40, 40);
        var b = Join(zone, 45, 40);
        zone.RunTick();
        a.Clear();

        Move(zone, b, 1, 45, 40, yaw: 77); // 제자리에서 방향만
        zone.RunTick();

        var delta = Assert.Single(a.Single<AoiUpdate>().Updates);
        Assert.Equal(EntityId(zone, b), delta.Id);
        Assert.Equal((byte)77, delta.Yaw);
        Assert.Null(delta.X);
        Assert.Null(delta.Z);
        Assert.Null(delta.HpPct);

        // 아무것도 안 바뀌면 보내지 않는다
        a.Clear();
        zone.RunTick();
        Assert.Empty(a.Of<AoiUpdate>());
    }

    [Fact]
    public void Far_entities_are_sent_less_often_than_near_ones()
    {
        var zone = NewZone(Map(view: 32));
        var a = Join(zone, 40, 40);
        var near = Join(zone, 45, 40);   // 5m — 매 틱
        var far = Join(zone, 90, 90);    // 70m — 3×3 안이지만 반경 밖 → 4틱마다
        zone.RunTick();
        a.Clear();

        for (ushort i = 1; i <= 8; i++)
        {
            Move(zone, near, i, 45, 40 + i * 0.3f);
            Move(zone, far, i, 90, 90 - i * 0.3f);
            zone.RunTick();
        }

        var updates = a.Of<AoiUpdate>().SelectMany(u => u.Updates).ToList();
        Assert.Equal(8, updates.Count(d => d.Id == EntityId(zone, near)));
        Assert.Equal(2, updates.Count(d => d.Id == EntityId(zone, far)));
    }

    [Fact]
    public void Budget_sends_nearest_first_and_defers_the_rest()
    {
        // 관찰자는 멀리 있다가 무리 한가운데로 순간이동한다 — 12명이 한꺼번에 시야에 들어온다
        var zone = NewZone(configure: o => o.Aoi.TickBudgetBytes = 60); // 헤더 등 11 + 엔터티 ~9바이트 × 5
        var observer = Join(zone, 200, 200);
        var others = Enumerable.Range(1, 12).Select(i => Join(zone, 32 + i, 32)).ToList();
        zone.Teleport(observer.Id, 32, 32);
        observer.Clear();

        zone.RunTick();
        var first = observer.Single<AoiUpdate>().Appear;
        Assert.InRange(first.Count, 1, 6);
        var distances = first.Select(e => Math.Abs(Q16.Decode(e.X, 0, 256) - 32)).ToList();
        Assert.Equal(distances.Order().ToList(), distances);
        Assert.Equal(1, distances[0], 0.01f); // 가장 가까운 것부터

        for (var i = 0; i < 5; i++)
        {
            zone.RunTick();
        }

        var all = observer.Of<AoiUpdate>().SelectMany(u => u.Appear).Select(e => e.Id).ToHashSet();
        Assert.Equal(others.Select(o => EntityId(zone, o)).ToHashSet(), all);
        Assert.All(observer.Of<AoiUpdate>(), u => Assert.True(WorldFrame.HeaderSize + u.GetSize() <= 60));
    }

    [Fact]
    public void Party_members_come_before_closer_strangers()
    {
        var zone = NewZone(configure: o => o.Aoi.TickBudgetBytes = 30); // 엔터티 하나만 들어간다
        var observer = Join(zone, 200, 200);
        Join(zone, 33, 32);
        var friend = Join(zone, 50, 32);
        var link = new PartyLink(7);
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = observer, Payload = link });
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = friend, Payload = new PartyLink(7) });
        zone.Teleport(observer.Id, 32, 32);
        observer.Clear();

        zone.RunTick();
        Assert.Equal(EntityId(zone, friend), observer.Single<AoiUpdate>().Appear[0].Id);

        // 존 틱이 파티 연결에 위치 · HP 를 적어 둔다 (다른 존 · 서버의 파티원에게 보낼 것)
        Assert.Equal((EntityId(zone, observer), 32f, 32f, (byte)100, false), (link.EntityId, link.X, link.Z, link.HpPct, link.Dead));
    }

    [Fact]
    public void Party_members_get_updates_every_tick_even_far_away()
    {
        var zone = NewZone(configure: o => o.Aoi.FarInterval = 8);
        var observer = Join(zone, 32, 32);
        var friend = Join(zone, 32 + 55, 32); // 시야 반경 밖 (3×3 셀 모서리) — 남이면 8틱마다
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = observer, Payload = new PartyLink(3) });
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = friend, Payload = new PartyLink(3) });
        zone.RunTick();
        Assert.Contains(observer.Of<AoiUpdate>(), u => u.Appear.Any(e => e.Id == EntityId(zone, friend)));
        observer.Clear();

        for (var i = 0; i < 4; i++)
        {
            zone.TryEnqueue(ZoneCommand.Move(friend, new MoveInput { Seq = (ushort)(i + 1), X = Q16.Encode(32 + 55 - (i + 1) * 0.3f, 0, 256), Z = Q16.Encode(32, 0, 256) }));
            zone.RunTick();
        }

        Assert.Equal(4, observer.Of<AoiUpdate>().Count(u => u.Updates.Any(d => d.Id == EntityId(zone, friend))));
    }

    [Fact]
    public void Say_reaches_players_within_view_radius_and_zone_chat_reaches_everyone()
    {
        var zone = NewZone(Map(width: 256, view: 32, wall: false));
        var speaker = Join(zone, 100, 100);
        var near = Join(zone, 110, 100);    // 10m
        var outside = Join(zone, 140, 100); // 이웃 셀이지만 40m — 시야 밖
        var far = Join(zone, 220, 220);
        var everyone = new[] { speaker, near, outside, far };

        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Chat, Session = speaker, Payload = new ZoneChat(Neo.World.Chat.ChatChannels.Say, "말하는이", "안녕") });
        zone.RunTick();
        var said = speaker.Single<ChatMessage>();
        Assert.Equal(("말하는이", "안녕", Neo.World.Chat.ChatChannels.Say, EntityId(zone, speaker)), (said.From, said.Text, said.Channel, said.SpeakerId));
        Assert.Equal("안녕", near.Single<ChatMessage>().Text);
        Assert.Empty(outside.Of<ChatMessage>());
        Assert.Empty(far.Of<ChatMessage>());

        foreach (var s in everyone)
        {
            s.Clear();
        }

        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Chat, Session = far, Payload = new ZoneChat(Neo.World.Chat.ChatChannels.Zone, "멀리", "모두 안녕") });
        zone.RunTick();
        Assert.All(everyone, s => Assert.Equal("모두 안녕", s.Single<ChatMessage>().Text));
    }

    [Fact]
    public void Steady_state_tick_does_not_allocate()
    {
        // NPC 가 모두 시야 안에서 돌아다닌다 (구성원은 그대로, 델타는 계속)
        var zone = NewZone(Map(npcs: 100, width: 64, view: 64, wall: false));
        var players = Enumerable.Range(0, 20).Select(i => Join(zone, 10 + i, 30)).ToList();
        foreach (var p in players)
        {
            p.Record = false;
        }

        ushort seq = 0;
        ZoneCommand[] Inputs()
        {
            seq++;
            var step = seq % 40 < 20 ? seq % 20 : 20 - seq % 20; // 왕복
            return players.Select((p, i) => ZoneCommand.Move(p, new MoveInput
            {
                Seq = seq, X = Q16.Encode(10 + i, 0, zone.Definition.Width), Z = Q16.Encode(30 + step * 0.2f, 0, zone.Definition.Height), Yaw = (byte)seq,
            })).ToArray();
        }

        void Tick(ZoneCommand[] inputs)
        {
            foreach (var input in inputs)
            {
                zone.TryEnqueue(input);
            }

            zone.RunTick();
        }

        for (var t = 0; t < 200; t++)
        {
            Tick(Inputs()); // 준비 (사전 · 목록 · 정렬 버퍼 용량)
        }

        // 입력(MoveInput)은 미리 만들어 두고, 큐에 넣기 + 틱만 할당 없는 새 스레드에서 잰다 (Allocations 설명 참고)
        var ticks = Enumerable.Range(0, 100).Select(_ => Inputs()).ToArray();
        var allocated = Allocations.OnFreshThread(() =>
        {
            foreach (var inputs in ticks)
            {
                Tick(inputs);
            }
        });
        Assert.True(allocated == 0, $"틱 경로에서 {allocated}바이트를 할당했습니다.");
        Assert.True(players[0].BytesSent > 0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(17)]
    [InlineData(500)]
    public void Priority_sort_orders_candidates_without_allocating(int count)
    {
        var random = new Random(count);
        var items = Enumerable.Range(0, count).Select(i => new AoiCandidate { Slot = i, Priority = random.Next(50) }).ToArray();
        var expected = items.Select(c => c.Priority).Order().ToArray();
        AoiSystem.SortByPriority(items.ToArray()); // JIT 준비
        Assert.Equal(0, Allocations.OnFreshThread(() => AoiSystem.SortByPriority(items)));
        Assert.Equal(expected, items.Select(c => c.Priority).ToArray());
        Assert.Equal(count, items.Select(c => c.Slot).Distinct().Count());
    }

    [Theory]
    [InlineData("dev:1:2", true, 1, 2, 0u)]
    [InlineData("dev:7:1:99", true, 7, 1, 99u)]
    [InlineData("dev:1", false, 0, 0, 0u)]
    [InlineData("prod:1:2", false, 0, 0, 0u)]
    [InlineData("dev:x:2", false, 0, 0, 0u)]
    public void Dev_tickets_name_map_channel_and_instance(string ticket, bool ok, int map, int channel, uint instance)
    {
        Assert.Equal(ok, ZoneMessageHandler.TryParseDevTicket(ticket, out var id));
        if (ok)
        {
            Assert.Equal(new ZoneId((ushort)map, (ushort)channel, instance), id);
        }
    }

    [Fact]
    public void Dev_tickets_cannot_be_enabled_in_production()
    {
        var options = Options.Create(new WorldOptions { AllowDevTickets = true });
        var env = new HostingEnvironment { EnvironmentName = Environments.Production };
        using var metrics = new WorldMetrics(new TestMeterFactory());
        Assert.Throws<InvalidOperationException>(() => new WorldZones(options, metrics, NullLogger<WorldZones>.Instance, env));
    }

    /// <summary>부하 측정 (CI 기준 아님 — 숫자를 출력만 한다). NPC 400 + 플레이어 100, 300틱.</summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public void Benchmark_tick_time_with_hundreds_of_entities()
    {
        var zone = NewZone(new ZoneDefinition { MapId = 1, Width = 512, Height = 512, ViewRadius = 32, Npcs = 400, MaxPlayers = 200 });
        var random = new Random(3);
        var players = Enumerable.Range(0, 100).Select(_ => Join(zone, 100 + random.Next(300), 100 + random.Next(300))).ToList();
        foreach (var p in players)
        {
            p.Record = false;
        }

        var samples = new List<double>();
        for (ushort t = 1; t <= 300; t++)
        {
            foreach (var p in players)
            {
                var (x, z) = Position(zone, p);
                Move(zone, p, t, Math.Clamp(x + 0.3f, 0, 511), z);
            }

            var start = Stopwatch.GetTimestamp();
            zone.RunTick();
            samples.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        var steady = samples.Skip(50).Order().ToList();
        double P(double q) => steady[(int)Math.Min(steady.Count - 1, Math.Round(q * (steady.Count - 1)))];
        var line = $"[벤치마크] 엔터티 {zone.EntityCount} (NPC 400 + 플레이어 100), 틱 {steady.Count}: p50 {P(0.5):F3}ms · p99 {P(0.99):F3}ms · 최대 {steady[^1]:F3}ms, 마지막 틱 송신 {zone.LastTickBytes}B ({zone.LastTickBytes / players.Count}B/플레이어)";
        output.WriteLine(line);
        Console.WriteLine(line);
        Assert.True(P(0.5) < 50, line); // 20Hz 틱(50ms) 안에는 들어와야 한다 — 그 밖은 측정만
    }

    // ── 도우미 ───────────────────────────────────────────────────

    private sealed class TestMeterFactory : System.Diagnostics.Metrics.IMeterFactory
    {
        public System.Diagnostics.Metrics.Meter Create(System.Diagnostics.Metrics.MeterOptions options) => new(options);

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 받은 메시지를 기록하는 세션 (전송 없음). <see cref="Record"/> 를 끄면 고정 버퍼에 쓰기만 한다 (할당 0 측정용).
    /// </summary>
    internal sealed class FakeSession : IWorldSession
    {
        private static long s_id = 1_000_000;
        private readonly byte[] _buffer = new byte[1 << 20];
        private readonly List<object> _received = [];
        private int _position;

        public long Id { get; } = Interlocked.Increment(ref s_id);

        public string Transport => "fake";

        public System.Net.EndPoint? RemoteEndPoint => null;

        public bool IsConnected => true;

        public int PendingOutboundBytes => 0;

        public object? State { get; set; }

        public bool Record { get; set; } = true;

        public long BytesSent { get; private set; }

        public int Flushes { get; private set; }

        public bool Send<T>(T message) where T : IWorldMessage
        {
            var size = WorldFrame.HeaderSize + message.GetSize();
            if (_position + size > _buffer.Length)
            {
                _position = 0;
            }

            WorldFrame.Write(_buffer.AsSpan(_position, size), message);
            BytesSent += size;
            if (Record)
            {
                var body = _buffer.AsSpan(_position + WorldFrame.HeaderSize, size - WorldFrame.HeaderSize);
                IWorldMessage copy = message.MessageId switch
                {
                    MoveAck.TypeId => new MoveAck(),
                    AoiUpdate.TypeId => new AoiUpdate(),
                    EntityInfos.TypeId => new EntityInfos(),
                    EnterResult.TypeId => new EnterResult(),
                    ZoneInfo.TypeId => new ZoneInfo(),
                    ChatMessage.TypeId => new ChatMessage(),
                    GoldPickup.TypeId => new GoldPickup(),
                    Vitals.TypeId => new Vitals(),
                    TargetInfo.TypeId => new TargetInfo(),
                    SkillResult.TypeId => new SkillResult(),
                    CombatEvent.TypeId => new CombatEvent(),
                    Died.TypeId => new Died(),
                    Respawned.TypeId => new Respawned(),
                    ZoneCrossed.TypeId => new ZoneCrossed(),
                    _ => throw new InvalidOperationException($"모르는 메시지 0x{message.MessageId:X4}"),
                };
                var reader = new WorldReader(body);
                copy.Read(ref reader);
                reader.EnsureEnd();
                _received.Add(copy);
            }

            _position += size;
            return true;
        }

        public bool SendRaw(ushort messageId, ReadOnlySpan<byte> body) => true;

        public void Flush() => Flushes++;

        public void Close(WorldDisconnectReason reason)
        {
        }

        public void Clear() => _received.Clear();

        /// <summary>지금까지 받은 것을 꺼내며 비운다.</summary>
        public List<object> Take()
        {
            var taken = _received.ToList();
            _received.Clear();
            return taken;
        }

        public IEnumerable<T> Of<T>() => _received.OfType<T>();

        public T Single<T>() => Assert.Single(_received.OfType<T>());

        public T Last<T>() => _received.OfType<T>().Last();
    }
}
