using Neo.World;
using Neo.World.Protocol;
using Neo.World.Zones;
using FakeSession = Neo.Framework.Tests.WorldZoneTests.FakeSession;

namespace Neo.Framework.Tests;

/// <summary>
/// 심리스 대륙 (docs/MMORPG_SERVER_DESIGN.md §13) — 같은 서버: 경계 너머가 보이고, 걸어서 넘어도 클라이언트에는 끊김이 없고(ID · 틱 · HP · 쿨다운 · 타깃),
/// 전투 · 채팅 · 파티가 경계를 넘는다. 존은 틱 워커 없이 <c>RunTick()</c> 을 직접 부른다.
/// </summary>
public sealed class WorldContinentTests
{
    private const int Size = 128;

    private static WorldOptions Options(int columns = 2, int rows = 1, Action<WorldOptions>? configure = null)
    {
        var options = new WorldOptions();
        options.Combat.CritChance = 0;
        options.Combat.Monsters.Add(new MonsterDefinition { Id = 1, Name = "늑대", MaxHp = 30, DamageMin = 3, DamageMax = 3, AttackRange = 2, AttackCooldownMs = 500, Speed = 4, AggroRadius = 0, LeashRadius = 40, RespawnSeconds = 600 });
        var continent = new WorldContinentDefinition { Id = 7, Overlap = 8 };
        for (var i = 0; i < columns * rows; i++)
        {
            var map = (ushort)(i + 1);
            options.Zones.Add(new ZoneDefinition { MapId = map, Width = Size, Height = Size, ViewRadius = 32, MaxSpeed = 7, TickRate = 20, SpawnX = 64, SpawnZ = 64 });
            continent.Zones.Add(new ContinentZone { MapId = map, X = i % columns * Size, Z = i / columns * Size });
        }

        options.Continents.Add(continent);
        configure?.Invoke(options);
        options.Validate();
        return options;
    }

    /// <summary>대륙 하나를 손으로 돌린다. 존마다 틱 번호가 다르다 (뒤 존일수록 앞서 있다).</summary>
    private sealed class Land
    {
        private readonly Dictionary<long, Zone> _sessions = [];

        /// <param name="remote">존마다 다른 서버라고 치고 이진 묶음(<c>BorderPacket</c>)으로 잇는다 — 넘어가기는 입장 서버의 일이라 <c>WorldEntryTests</c> 에서.</param>
        public Land(WorldOptions options, bool remote = false)
        {
            Zones = [.. options.Zones.Select((z, i) => new Zone(new ZoneId(z.MapId, 1), z, options, seed: i + 1))];
            for (var i = 0; i < Zones.Length; i++)
            {
                Zones[i].SessionCrossed = (id, _, to) => _sessions[id] = to;
                for (var t = 0; t < i * 137; t++)
                {
                    Zones[i].RunTick();
                }
            }

            foreach (var a in Zones)
            {
                foreach (var b in Zones)
                {
                    if (a == b)
                    {
                        continue;
                    }

                    if (!remote)
                    {
                        Zone.Link(a, b);
                    }
                    else if (a.BorderOf(b.Id.MapId) is { } border)
                    {
                        border.Peer = new RemoteBorderPeer("s" + a.Id.MapId, "s" + b.Id.MapId, a.Id, b.Id.MapId, 20, packet =>
                        {
                            BorderPacket.Receive(packet.Memory.Span, id => Array.Find(Zones, z => z.Id == id));
                            packet.Return();
                            return true;
                        });
                    }
                }
            }

            Tick(2);
        }

        public Zone[] Zones { get; }

        public Zone ZoneOf(Walker w) => _sessions[w.Session.Id];

        public void Tick(int count = 1)
        {
            for (var i = 0; i < count; i++)
            {
                foreach (var zone in Zones)
                {
                    zone.RunTick();
                }
            }
        }

        /// <summary>대륙 좌표에 들인다.</summary>
        public Walker Join(float x, float z)
        {
            var zone = Array.Find(Zones, q => q.Place!.Contains(x, z))!;
            var session = new FakeSession();
            _sessions[session.Id] = zone;
            zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session, Payload = new ZoneJoinRequest(x - zone.Place!.OriginX, z - zone.Place.OriginZ) });
            Tick();
            var walker = new Walker(this, session, x, z);
            walker.Read();
            return walker;
        }
    }

    /// <summary>클라이언트처럼 받은 것을 적용한다. 대륙 좌표로 걷는다.</summary>
    private sealed class Walker
    {
        private readonly Land _land;
        private uint _tick;

        public Walker(Land land, FakeSession session, float x, float z)
        {
            _land = land;
            Session = session;
            (X, Z) = (x, z);
            Id = session.Of<EnterResult>().Single().EntityId;
            Info = session.Of<ZoneInfo>().Single();
        }

        public FakeSession Session { get; }

        public uint Id { get; }

        public ZoneInfo Info { get; }

        public float X { get; private set; }

        public float Z { get; private set; }

        public ushort Seq { get; private set; }

        public Dictionary<uint, (float X, float Z, byte Hp)> Seen { get; } = [];

        public int Corrections { get; private set; }

        public List<uint> Vanished { get; } = [];

        public List<ZoneCrossed> Crossings { get; } = [];

        public void Send(ZoneCommand command, Zone? to = null) => (to ?? _land.ZoneOf(this)).TryEnqueue(command);

        public void Step(float dx, float dz, Zone? to = null)
        {
            (X, Z) = (X + dx, Z + dz);
            Send(ZoneCommand.Move(Session, new MoveInput { Seq = ++Seq, X = Q16.Encode(X, 0, Info.Width), Z = Q16.Encode(Z, 0, Info.Height) }), to);
        }

        /// <summary>한 틱에 0.3m 씩 걷는다.</summary>
        public void Walk(float x, float z, Action? each = null)
        {
            while (MathF.Abs(x - X) + MathF.Abs(z - Z) > 0.01f)
            {
                Step(Math.Clamp(x - X, -0.3f, 0.3f), Math.Clamp(z - Z, -0.15f, 0.15f));
                _land.Tick();
                Read();
                each?.Invoke();
            }
        }

        public void Skill(ushort skill, uint target, ushort seq = 1)
            => Send(new ZoneCommand { Kind = ZoneCommandKind.UseSkill, Session = Session, Seq = seq, Skill = skill, Target = target });

        public List<object> Read()
        {
            var messages = Session.Take();
            foreach (var message in messages)
            {
                switch (message)
                {
                    case AoiUpdate update:
                        Assert.True(update.Tick > _tick, $"틱이 되돌아갔다: {_tick} → {update.Tick}");
                        _tick = update.Tick;
                        foreach (var id in update.Disappear)
                        {
                            Assert.True(Seen.Remove(id));
                            Vanished.Add(id);
                        }

                        foreach (var e in update.Appear)
                        {
                            Assert.True(Seen.TryAdd(e.Id, (Q16.Decode(e.X, 0, Info.Width), Q16.Decode(e.Z, 0, Info.Height), e.HpPct)), "이미 아는 엔터티가 또 나타났다");
                        }

                        foreach (var d in update.Updates)
                        {
                            var (x, z, hp) = Seen[d.Id];
                            Seen[d.Id] = (d.X is { } qx ? Q16.Decode(qx, 0, Info.Width) : x, d.Z is { } qz ? Q16.Decode(qz, 0, Info.Height) : z, d.HpPct ?? hp);
                        }

                        break;
                    case MoveAck { Corrected: true } ack:
                        Corrections++;
                        (X, Z) = (Q16.Decode(ack.X, 0, Info.Width), Q16.Decode(ack.Z, 0, Info.Height));
                        break;
                    case ZoneCrossed crossed:
                        Crossings.Add(crossed);
                        break;
                }
            }

            return messages;
        }

        public int Slot(Zone zone)
        {
            Assert.True(zone.TryGetPlayer(Session.Id, out var slot));
            return slot;
        }
    }

    private static uint Monster(Zone zone) => zone.Store.Ids[Enumerable.Range(0, zone.Store.High).Single(s => zone.Store.Alive[s] && zone.Store.Kind[s] == EntityKind.Monster && zone.Store.Ghost[s] == 0)];

    private static WorldOptions WithMonster(float x, Action<WorldOptions>? configure = null) => Options(configure: o =>
    {
        o.Zones[1].Monsters.Add(new ZoneMonsterSpawn { Type = 1, Count = 1, X = x, Z = 64, Radius = 0 });
        configure?.Invoke(o);
    });

    [Fact]
    public void Enter_tells_the_continent_and_uses_continent_coordinates()
    {
        var land = new Land(Options());
        var b = land.Join(150, 64);
        Assert.Equal((7, 256, 128, 128, 0, 128, 128, 2), (b.Info.Continent, b.Info.Width, b.Info.Height, b.Info.OriginX, b.Info.OriginZ, b.Info.ZoneWidth, b.Info.ZoneHeight, b.Info.MapId));
        b.Step(0.3f, 0);
        land.Tick();
        var ack = b.Read().OfType<MoveAck>().Single();
        Assert.False(ack.Corrected);
        Assert.Equal(150.3f, Q16.Decode(ack.X, 0, 256), 0.01f);
        Assert.Equal(22.3f, land.Zones[1].Store.X[b.Slot(land.Zones[1])], 0.01f); // 존 안은 맵 좌표
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Entities_across_the_border_are_visible_with_unique_ids(bool remote)
    {
        var land = new Land(WithMonster(10), remote);
        var a = land.Join(120, 64);
        var b = land.Join(136, 64);
        land.Tick(6);
        a.Read();
        b.Read();
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(136, a.Seen[b.Id].X, 0.1f);
        Assert.Equal(120, b.Seen[a.Id].X, 0.1f);
        Assert.Equal(138, a.Seen[Monster(land.Zones[1])].X, 0.1f);

        b.Walk(140, 64);
        land.Tick(6);
        a.Read();
        Assert.Equal(140, a.Seen[b.Id].X, 0.1f);

        land.Zones[1].TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Leave, Session = b.Session });
        land.Tick(8);
        a.Read();
        Assert.DoesNotContain(b.Id, a.Seen.Keys);
    }

    [Fact]
    public void Walking_across_keeps_everything_and_nobody_blinks()
    {
        var land = new Land(WithMonster(12));
        var monster = Monster(land.Zones[1]);
        var walker = land.Join(120, 64);
        var west = land.Join(110, 64);
        var east = land.Join(146, 64);
        land.Tick(6);
        west.Read();
        east.Read();

        var slot = walker.Slot(land.Zones[0]);
        land.Zones[0].Store.Hp[slot] = 61;
        land.Zones[0].Store.CombatTick[slot] = land.Zones[0].Tick;
        walker.Send(new ZoneCommand { Kind = ZoneCommandKind.SelectTarget, Session = walker.Session, Target = monster });
        land.Tick();
        Assert.Equal(monster, walker.Read().OfType<TargetInfo>().Single().TargetId);

        walker.Walk(136, 64, () =>
        {
            west.Read();
            east.Read();
        });

        Assert.Same(land.Zones[1], land.ZoneOf(walker));
        Assert.Equal(0, land.Zones[0].PlayerCount - 1); // west 만
        Assert.Equal(2, land.Zones[1].PlayerCount);
        var crossed = Assert.Single(walker.Crossings);
        Assert.Equal((2, 1, 128, 0), (crossed.MapId, crossed.Channel, crossed.OriginX, crossed.OriginZ));
        Assert.Equal(0, walker.Corrections);

        var store = land.Zones[1].Store;
        slot = walker.Slot(land.Zones[1]);
        Assert.Equal(walker.Id, store.Ids[slot]);
        Assert.Equal(61, store.Hp[slot]);
        Assert.Equal(monster, store.TargetId[slot]);
        Assert.True(store.Is(store.TargetSlot[slot], monster));

        // 아무도 사라졌다 나타나지 않았다
        Assert.Empty(walker.Vanished);
        Assert.DoesNotContain(walker.Id, west.Vanished);
        Assert.DoesNotContain(walker.Id, east.Vanished);
        land.Tick(6);
        west.Read();
        east.Read();
        Assert.Equal(136, west.Seen[walker.Id].X, 0.1f);
        Assert.Equal(136, east.Seen[walker.Id].X, 0.1f);

        // 되돌아와도 같다
        walker.Walk(122, 64);
        Assert.Same(land.Zones[0], land.ZoneOf(walker));
        Assert.Equal(2, walker.Crossings.Count);
        Assert.Equal(0, walker.Corrections);
        Assert.Equal(walker.Id, land.Zones[0].Store.Ids[walker.Slot(land.Zones[0])]);
    }

    [Fact]
    public void Standing_on_the_line_does_not_flip_zones()
    {
        var land = new Land(Options());
        var w = land.Join(127.5f, 64);
        for (var i = 0; i < 20; i++)
        {
            w.Walk(i % 2 == 0 ? 128.6f : 127.4f, 64);
        }

        Assert.Empty(w.Crossings);
        Assert.Same(land.Zones[0], land.ZoneOf(w));
    }

    [Fact]
    public void Cooldowns_continue_after_crossing()
    {
        var land = new Land(WithMonster(1, o => o.Combat.Monsters[0].MaxHp = 5000));
        var monster = Monster(land.Zones[1]);
        var skill = land.Zones[0].Skills.First(s => s.CooldownMs >= 2000);
        var w = land.Join(127.8f, 64);
        land.Tick(6);
        w.Read();
        w.Skill(skill.Id, monster);
        land.Tick();
        var used = w.Read().OfType<SkillResult>().Single();
        Assert.Equal(SkillResultCodes.Ok, used.Code);
        w.Walk(129.6f, 64);
        Assert.Single(w.Crossings);
        w.Skill(skill.Id, monster, 2);
        land.Tick();
        var again = w.Read().OfType<SkillResult>().Single();
        Assert.Contains(again.Code, new[] { SkillResultCodes.Cooldown, SkillResultCodes.GlobalCooldown });
        Assert.InRange(again.CooldownMs, 1u, used.CooldownMs - 200);
    }

    [Fact]
    public async Task Commands_that_reach_the_old_zone_late_are_forwarded()
    {
        var land = new Land(Options());
        var w = land.Join(127, 64);
        w.Walk(129.3f, 64);
        Assert.Same(land.Zones[1], land.ZoneOf(w));

        w.Step(0.3f, 0, to: land.Zones[0]); // 옛 존의 큐로 들어간 입력
        land.Tick(2);
        Assert.Equal(w.Seq, w.Read().OfType<MoveAck>().Last().Seq);

        var left = new TaskCompletionSource<ZonePosition?>();
        w.Send(new ZoneCommand { Kind = ZoneCommandKind.Leave, Session = w.Session, Payload = left }, land.Zones[0]);
        land.Tick(2);
        Assert.True(left.Task.IsCompletedSuccessfully);
        var at = (await left.Task)!.Value;
        Assert.Equal(new ZoneId(2, 1), at.Zone);
        Assert.Equal(1.6f, at.X, 0.05f);
        Assert.Equal((7, 129.6f), (at.Continent, MathF.Round(at.WorldX, 1)));
        Assert.Equal(0, land.Zones[1].PlayerCount);
    }

    [Fact]
    public async Task Position_inside_the_overlap_is_saved_inside_the_own_map()
    {
        var land = new Land(Options());
        var w = land.Join(127, 64);
        w.Walk(128.6f, 64); // 아직 1번 존의 것
        var asked = new TaskCompletionSource<ZonePosition?>();
        w.Send(new ZoneCommand { Kind = ZoneCommandKind.Position, Session = w.Session, Payload = asked });
        land.Tick();
        var at = (await asked.Task)!.Value;
        Assert.Equal(new ZoneId(1, 1), at.Zone);
        Assert.InRange(at.X, 127.9f, 127.9999f);
        Assert.Equal(128.6f, at.WorldX, 0.05f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Monster_across_the_border_can_be_killed_and_the_killer_zone_gives_the_reward(bool remote)
    {
        var land = new Land(WithMonster(1), remote);
        var monster = Monster(land.Zones[1]);
        var rewards = new List<(ushort Map, long Session, uint Monster, long[] Shares)>();
        foreach (var zone in land.Zones)
        {
            zone.MonsterKilled = (z, session, _, entity, shares) => rewards.Add((z.Id.MapId, session, entity, [.. shares]));
        }

        var hunter = land.Join(127.8f, 64);
        var mate = land.Join(140, 64);  // 이웃 존의 파티원
        var stranger = land.Join(133, 60);
        hunter.Send(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = hunter.Session, Payload = new PartyLink(9) });
        mate.Send(new ZoneCommand { Kind = ZoneCommandKind.Party, Session = mate.Session, Payload = new PartyLink(9) });
        land.Tick(6);
        hunter.Read();
        stranger.Read();

        var events = new List<CombatEvent>();
        var seenByStranger = new List<CombatEvent>();
        ushort seq = 0;
        for (var i = 0; i < 400 && rewards.Count == 0; i++)
        {
            if (i % 40 == 0)
            {
                hunter.Skill(land.Zones[0].Skills[0].Id, monster, ++seq);
            }

            land.Tick();
            events.AddRange(hunter.Read().OfType<CombatEvent>());
            seenByStranger.AddRange(stranger.Read().OfType<CombatEvent>());
        }

        var reward = Assert.Single(rewards);
        Assert.Equal((1, hunter.Session.Id, monster), (reward.Map, reward.Session, reward.Monster));
        Assert.Equal(remote ? [hunter.Session.Id] : [hunter.Session.Id, mate.Session.Id], reward.Shares); // 다른 서버의 파티원과는 나누지 않는다

        land.Tick(3);
        events.AddRange(hunter.Read().OfType<CombatEvent>());
        seenByStranger.AddRange(stranger.Read().OfType<CombatEvent>());
        Assert.Contains(events, e => e.TargetId == monster && e.SourceId == hunter.Id && (e.Flags & CombatFlags.Killed) != 0);
        Assert.Equal(events.Count, seenByStranger.Count);

        // 몬스터도 경계 너머의 플레이어를 때렸다 (같은 길의 반대 방향)
        Assert.Contains(events, e => e.SourceId == monster && e.TargetId == hunter.Id);
        Assert.True(land.Zones[0].Store.Hp[hunter.Slot(land.Zones[0])] < land.Zones[0].Store.MaxHp[hunter.Slot(land.Zones[0])]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Say_reaches_players_across_the_border_but_zone_chat_does_not(bool remote)
    {
        var land = new Land(Options(), remote);
        var a = land.Join(120, 64);
        var b = land.Join(136, 64);
        var far = land.Join(200, 64);
        a.Send(new ZoneCommand { Kind = ZoneCommandKind.Chat, Session = a.Session, Payload = new ZoneChat(Neo.World.Chat.ChatChannels.Say, "가", "안녕") });
        a.Send(new ZoneCommand { Kind = ZoneCommandKind.Chat, Session = a.Session, Payload = new ZoneChat(Neo.World.Chat.ChatChannels.Zone, "가", "모두") });
        land.Tick(2);
        var heard = Assert.Single(b.Read().OfType<ChatMessage>());
        Assert.Equal(("안녕", a.Id, "가"), (heard.Text, heard.SpeakerId, heard.From));
        Assert.Empty(far.Read().OfType<ChatMessage>());
        Assert.Equal(2, a.Read().OfType<ChatMessage>().Count());
    }

    [Fact]
    public void A_stopped_neighbor_becomes_a_wall_and_its_ghosts_go_away()
    {
        var land = new Land(WithMonster(6));
        var w = land.Join(127, 64);
        land.Tick(6);
        w.Read();
        Assert.Single(w.Seen);
        for (var i = 0; i < 60; i++)
        {
            land.Zones[0].RunTick(); // 이웃은 멈춰 있다
        }

        w.Read();
        Assert.Empty(w.Seen);
        for (var i = 0; i < 12; i++)
        {
            w.Step(0.3f, 0);
            land.Zones[0].RunTick();
            w.Read();
        }

        Assert.True(w.Corrections > 0);
        Assert.InRange(land.Zones[0].Store.X[w.Slot(land.Zones[0])], 126f, 128f);

        land.Tick(3); // 살아나면 다시 열린다
        w.Walk(131, 64);
        Assert.Same(land.Zones[1], land.ZoneOf(w));
    }

    [Fact]
    public void Edges_without_a_neighbor_and_neighbor_obstacles_block()
    {
        var land = new Land(Options(configure: o => o.Zones[1].Obstacles.Add(new ZoneRect { X = 0, Z = 60, Width = 2, Height = 8 })));
        var w = land.Join(127, 64);
        for (var i = 0; i < 10; i++)
        {
            w.Step(0.3f, 0);
            land.Tick();
            w.Read();
        }

        Assert.True(w.Corrections > 0);
        Assert.InRange(land.Zones[0].Store.X[w.Slot(land.Zones[0])], 126f, 128f);
    }

    /// <summary>2×2 대륙을 마구 돌아다녀도: 틱은 늘 앞으로, 이미 아는 것이 또 나타나지 않고, 멈추면 모두가 서로를 바른 자리에서 본다.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Random_walks_over_four_zones_stay_consistent(int seed)
    {
        var land = new Land(Options(2, 2, o => o.Zones.ForEach(z => z.Npcs = 10)));
        var random = new Random(seed);
        var walkers = Enumerable.Range(0, 24).Select(_ => land.Join(108 + random.NextSingle() * 40, 108 + random.NextSingle() * 40)).ToList();
        var heading = walkers.Select(_ => random.NextSingle() * MathF.Tau).ToArray();
        for (var t = 0; t < 1500; t++)
        {
            for (var i = 0; i < walkers.Count; i++)
            {
                if (random.Next(40) == 0 || MathF.Abs(walkers[i].X - 128) > 30 || MathF.Abs(walkers[i].Z - 128) > 30)
                {
                    heading[i] = MathF.Atan2(128 - walkers[i].Z, 128 - walkers[i].X) + random.NextSingle() - 0.5f;
                }

                walkers[i].Step(MathF.Cos(heading[i]) * 0.3f, MathF.Sin(heading[i]) * 0.3f);
            }

            land.Tick();
            foreach (var w in walkers)
            {
                w.Read();
            }
        }

        land.Tick(10);
        Assert.True(walkers.Sum(w => w.Crossings.Count) > 100);
        Assert.Equal(0, walkers.Sum(w => w.Corrections));
        Assert.Equal(walkers.Count, land.Zones.Sum(z => z.PlayerCount));
        foreach (var w in walkers)
        {
            w.Read();
            foreach (var other in walkers)
            {
                var d = MathF.Sqrt((w.X - other.X) * (w.X - other.X) + (w.Z - other.Z) * (w.Z - other.Z));
                if (other != w && d <= 32)
                {
                    Assert.True(w.Seen.TryGetValue(other.Id, out var at), $"{d:0.0}m 앞의 플레이어가 안 보인다");
                    Assert.Equal((other.X, other.Z), (MathF.Round(at.X * 100) / 100, MathF.Round(at.Z * 100) / 100), new Near(0.05f));
                }
            }
        }
    }

    private sealed class Near(float tolerance) : IEqualityComparer<(float X, float Z)>
    {
        public bool Equals((float X, float Z) a, (float X, float Z) b) => MathF.Abs(a.X - b.X) <= tolerance && MathF.Abs(a.Z - b.Z) <= tolerance;

        public int GetHashCode((float X, float Z) value) => 0;
    }

    [Fact]
    public void Border_ticks_do_not_allocate()
    {
        var land = new Land(Options(configure: o => o.Zones.ForEach(z => z.Npcs = 200)));
        var walkers = Enumerable.Range(0, 20).Select(i => land.Join(118 + i, 40 + i)).ToList();
        walkers.ForEach(w => w.Session.Record = false);
        land.Tick(400);

        // NPC 가 몰리면 셀 · 목록 버퍼가 가끔 자란다 — 틱마다 할당하면 모든 구간이 0 보다 크다
        var least = long.MaxValue;
        for (var window = 0; window < 8; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            land.Tick(50);
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.Equal(0, least);
    }

    [Fact]
    public void Bad_continents_are_rejected()
    {
        void Reject(Action<WorldOptions> configure) => Assert.Throws<InvalidOperationException>(() => Options(configure: configure));
        Reject(o => o.Continents[0].Zones[1].X = 100);           // 겹친다
        Reject(o => o.Zones[1].TickRate = 10);
        Reject(o => o.Zones[1].ViewRadius = 40);
        Reject(o => o.Continents[0].Zones[1].MapId = 9);         // 정의가 없다
        Reject(o => o.Continents[0].Id = 0);
        Reject(o => { o.Zones[1].InstanceOnly = true; o.Zones[1].ReturnMapId = 1; });
        Reject(o => o.Maps.Add(9));
    }
}
