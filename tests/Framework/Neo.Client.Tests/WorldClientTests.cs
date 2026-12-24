using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Client.World;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.Client.Tests;

/// <summary>
/// 월드 SDK(Neo.Client.World)를 실제 게이트웨이 + 존 서버(Kestrel · TCP · WebSocket, 메모리 백플레인)에 붙여 본다:
/// 캐릭터 API, 입장 · 이동 확인(예측), 다른 플레이어 보간, WebSocket, 서버 간 존 이동 자동 처리, 끊긴 뒤 유예 안 재입장, 중복 접속 kick, 골드 줍기, 왕복 시간.
/// </summary>
public sealed class WorldClientTests : IAsyncDisposable
{
    private readonly WorldTestHost _host = new();

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Characters_enter_move_and_see_each_other_over_tcp_and_websocket()
    {
        await _host.StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();

        var (alice, aliceWorld) = await _host.SignInAsync("alice");
        Assert.Empty((await aliceWorld.ListCharactersAsync()).Value);
        var created = await aliceWorld.CreateCharacterAsync("Alice");
        Assert.True(created.IsSuccess, created.Error?.ToString());
        Assert.Equal(WorldErrorCodes.NameTaken, (await aliceWorld.CreateCharacterAsync("ALICE")).Error?.Code);
        Assert.Equal(400, (await aliceWorld.CreateCharacterAsync("x")).Error?.Status);
        var character = Assert.Single((await aliceWorld.ListCharactersAsync()).Value);
        Assert.Equal("Alice", character.Name);

        var entered = await aliceWorld.EnterAsync(character.Id);
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        await using var a = entered.Value;
        await _host.WaitUntilAsync(() => a.Zone is not null);
        Assert.Equal(WorldConnectionState.Entered, a.State);
        Assert.Equal(1, a.Zone!.MapId);
        var (sx, sz) = _host.Read(() => (a.Movement.X, a.Movement.Z));
        Assert.Equal(64, sx, 0.01);
        Assert.Equal(64, sz, 0.01);

        // 두 번째 플레이어는 WebSocket 으로
        var (_, bobWorld) = await _host.SignInAsync("bob", o => o.PreferWebSocket = true);
        var bobCharacter = (await bobWorld.CreateCharacterAsync("Bob")).Value;
        var bobEntered = await bobWorld.EnterAsync(bobCharacter.Id);
        Assert.True(bobEntered.IsSuccess, bobEntered.Error?.ToString());
        await using var b = bobEntered.Value;
        await _host.WaitUntilAsync(() => b.Zone is not null);

        // 서로 보인다 (종류 = 플레이어)
        await _host.WaitUntilAsync(() => _host.Read(() => a.Entities.TryGet(b.EntityId, out var e) && e.Kind == WorldEntityKinds.Player));
        await _host.WaitUntilAsync(() => _host.Read(() => b.Entities.TryGet(a.EntityId, out _)));

        // alice 가 걸어간다 (틱마다 0.3m — 최대 속도 7m/s 안) → 서버 확인, 보정 없음 → bob 화면에서 따라온다
        for (var i = 1; i <= 10; i++)
        {
            _host.Read(() => a.Move(64 + i * 0.3f, 64, yaw: 64));
            await Task.Delay(50);
        }

        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.Equal(0, _host.Read(() => a.Movement.Corrections));
        Assert.Equal(67, _host.Read(() => a.Movement.ConfirmedX), 0.01);
        await _host.WaitUntilAsync(() => _host.Read(() => b.Entities.TryGet(a.EntityId, out var e) && Math.Abs(e.X - 67) < 0.01));
        await _host.WaitUntilAsync(() => _host.Read(() => b.Entities.TryGetRenderPosition(a.EntityId, out var x, out _) && Math.Abs(x - 67) < 0.01)); // 보간이 따라잡는다

        // 너무 멀리 뛰면 서버가 고친다 → 예측이 서버 위치로 돌아간다
        _host.Read(() => a.Move(100, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Corrections == 1));
        Assert.Equal(67, _host.Read(() => a.Movement.X), 0.01);

        // 왕복 시간 · 바이트
        await _host.WaitUntilAsync(() => a.RoundTripMilliseconds >= 0 && b.RoundTripMilliseconds >= 0);
        Assert.True(a.BytesReceived > 0 && a.BytesSent > 0);

        // 처리기 (메시지 타입별) — 뗀 뒤에는 불리지 않는다
        var acks = new List<ushort>();
        var subscription = a.On<MoveAck>(m => acks.Add(m.Seq));
        var seq = _host.Read(() => a.Move(67.2f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => acks.Contains(seq)));
        subscription.Dispose();
        var after = _host.Read(() => a.Move(67.4f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.DoesNotContain(after, _host.Read(() => acks.ToList()));
    }

    [Fact]
    public async Task Exit_transfers_to_another_server_automatically()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        await _host.StartZoneAsync("zone-a", [1], exits: [(1, exit)]);
        await _host.StartZoneAsync("zone-b", [2]);
        await _host.StartGatewayAsync();
        var (_, world) = await _host.SignInAsync("finn");
        var character = (await world.CreateCharacterAsync("Finn")).Value;
        await using var finn = (await world.EnterAsync(character.Id)).Value;
        await _host.WaitUntilAsync(() => finn.Zone is not null);
        var transferring = 0;
        var zones = new List<int>();
        finn.Transferring += _ => transferring++;
        finn.ZoneChanged += z => zones.Add(z.MapId);

        _host.Read(() => finn.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => zones.Contains(2)));
        Assert.Equal(1, finn.Transfers);
        Assert.Equal(1, transferring);
        Assert.Equal(WorldConnectionState.Entered, finn.State);
        Assert.Equal(10, _host.Read(() => finn.Movement.X), 0.01);
        Assert.Equal(20, _host.Read(() => finn.Movement.Z), 0.01);
        Assert.True(_host.Host("zone-b").TryGetPlayer("finn", out _));

        // 새 서버에서도 움직인다
        _host.Read(() => finn.Move(10.3f, 20));
        await _host.WaitUntilAsync(() => _host.Read(() => finn.Movement.Pending == 0 && Math.Abs(finn.Movement.ConfirmedX - 10.3f) < 0.01));
    }

    [Fact]
    public async Task Enter_and_transfer_finish_only_after_the_zone_is_applied_on_the_main_thread()
    {
        // 메인 스레드가 늦게 돌아도 EnterAsync · 존 이동이 끝난 순간 Zone · 위치가 있다
        _host.Dispatcher.Lag = TimeSpan.FromMilliseconds(30);
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        await _host.StartZoneAsync("zone-a", [1], exits: [(1, exit)]);
        await _host.StartZoneAsync("zone-b", [2]);
        await _host.StartGatewayAsync();
        var (_, world) = await _host.SignInAsync("ivy");
        var character = (await world.CreateCharacterAsync("Ivy")).Value;
        var entered = await world.EnterAsync(character.Id);
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        await using var ivy = entered.Value;
        Assert.Equal((ushort?)1, _host.Read(() => ivy.Zone?.MapId)); // 기다리지 않고 바로
        Assert.Equal(64, _host.Read(() => ivy.Movement.X), 0.01);

        _host.Read(() => ivy.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => ivy.Transfers == 1 && ivy.State == WorldConnectionState.Entered);
        Assert.Equal((ushort?)2, _host.Read(() => ivy.Zone?.MapId)); // 새 서버의 ZoneInfo 까지 적용한 뒤에 Entered
        Assert.Equal(10, _host.Read(() => ivy.Movement.X), 0.01);
    }

    [Fact]
    public async Task Dropped_connection_reconnects_within_grace_to_the_same_entity()
    {
        await _host.StartZoneAsync("zone-a", [1], grace: TimeSpan.FromSeconds(5));
        await _host.StartGatewayAsync();
        var transports = new List<IWorldTransport>();
        var (_, world) = await _host.SignInAsync("hana", o => o.TransportFactory = _ =>
        {
            var t = new TcpWorldTransport();
            lock (transports)
            {
                transports.Add(t);
            }

            return t;
        });
        var character = (await world.CreateCharacterAsync("Hana")).Value;
        await using var hana = (await world.EnterAsync(character.Id)).Value;
        await _host.WaitUntilAsync(() => hana.Zone is not null);
        var entity = hana.EntityId;
        var reconnecting = 0;
        hana.Reconnecting += () => reconnecting++;

        lock (transports)
        {
            transports[^1].Dispose(); // 네트워크가 끊긴 것처럼
        }

        await _host.WaitUntilAsync(() => hana.Reconnects == 1 && hana.State == WorldConnectionState.Entered);
        Assert.Equal(1, reconnecting);
        Assert.Equal(entity, hana.EntityId); // 유예 안 — 같은 캐릭터 엔터티
        Assert.Equal(2, transports.Count);
        _host.Read(() => hana.Move(64.2f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => hana.Movement.Pending == 0));
    }

    [Fact]
    public async Task Single_threaded_mode_waits_through_the_given_delay_and_still_reconnects()
    {
        // Unity WebGL 설정 (NeoWorldUnity.Options): Task.Run · 비동기 이어짐 없이, 기다림은 주어진 Delay 로 (WebGL 에는 타이머가 없다)
        await _host.StartZoneAsync("zone-a", [1], grace: TimeSpan.FromSeconds(5));
        await _host.StartGatewayAsync();
        var delays = new List<TimeSpan>();
        var transports = new List<IWorldTransport>();
        var (_, world) = await _host.SignInAsync("mina", o =>
        {
            o.SingleThreaded = true;
            o.Delay = (delay, token) =>
            {
                lock (delays)
                {
                    delays.Add(delay);
                }

                return Task.Delay(delay, token);
            };
            o.TransportFactory = _ =>
            {
                var t = new WebSocketWorldTransport();
                lock (transports)
                {
                    transports.Add(t);
                }

                return t;
            };
        });
        var character = (await world.CreateCharacterAsync("Mina")).Value;
        await using var mina = (await world.EnterAsync(character.Id)).Value;
        await _host.WaitUntilAsync(() => mina.Zone is not null && mina.RoundTripMilliseconds >= 0);
        lock (delays)
        {
            Assert.Contains(TimeSpan.FromSeconds(10), delays); // 연결 시간 초과도 Delay 로 (CancelAfter 대신)
            Assert.Contains(TimeSpan.FromMilliseconds(100), delays); // Ping 간격
        }

        var entity = mina.EntityId;
        lock (transports)
        {
            transports[^1].Dispose();
        }

        await _host.WaitUntilAsync(() => mina.Reconnects == 1 && mina.State == WorldConnectionState.Entered);
        Assert.Equal(entity, mina.EntityId);
        _host.Read(() => mina.Move(64.2f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => mina.Movement.Pending == 0));
        await mina.DisposeAsync();
        Assert.Equal(WorldConnectionState.Closed, mina.State);
    }

    [Fact]
    public async Task Duplicate_login_kicks_the_first_connection_without_reconnecting()
    {
        await _host.StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        var (_, first) = await _host.SignInAsync("dana");
        var character = (await first.CreateCharacterAsync("Dana")).Value;
        await using var one = (await first.EnterAsync(character.Id)).Value;
        await _host.WaitUntilAsync(() => one.Zone is not null);
        string? kicked = null;
        WorldDisconnectInfo? ended = null;
        one.Kicked += r => kicked = r;
        one.Disconnected += d => ended = d;

        var (_, second) = await _host.SignInAsync("dana");
        var entered = await second.EnterAsync(character.Id);
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        await using var two = entered.Value;

        await _host.WaitUntilAsync(() => ended is not null);
        Assert.Equal("duplicate", kicked);
        Assert.Equal(WorldDisconnectReasons.Duplicate, ended!.Reason);
        Assert.False(ended.WillReconnect);
        Assert.Equal(WorldConnectionState.Closed, one.State);
        Assert.Equal(0, one.Reconnects);
        Assert.True(one.Completion.IsCompleted);
        Assert.Equal(WorldConnectionState.Entered, two.State);
    }

    [Fact]
    public async Task Party_invite_chat_vitals_and_dungeon_follow_the_party_across_servers()
    {
        var dungeon = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3, TargetX = 10, TargetZ = 10, Instance = ZoneInstanceMode.Party };
        await _host.StartZoneAsync("zone-a", [1], exits: [(1, dungeon)]);
        await _host.StartZoneAsync("zone-b", [3], configure: z =>
        {
            z.InstanceOnly = true;
            z.ReturnMapId = 1;
        });
        await _host.StartGatewayAsync();
        var (_, aliceWorld) = await _host.SignInAsync("alice");
        var (_, bobWorld) = await _host.SignInAsync("bob");
        await using var alice = (await aliceWorld.EnterAsync((await aliceWorld.CreateCharacterAsync("Alice")).Value.Id)).Value;
        await using var bob = (await bobWorld.EnterAsync((await bobWorld.CreateCharacterAsync("Bob")).Value.Id)).Value;
        var results = new List<PartyResult>();
        var chat = new List<ChatMessage>();
        var invited = 0;
        bob.Party.Invited += _ => invited++;
        bob.Party.Result += results.Add;
        alice.ChatReceived += chat.Add;
        await _host.WaitUntilAsync(() => alice.Zone is not null && bob.Zone is not null);

        // 초대 → 초대함 → 수락 → 둘 다 파티 (파티장 alice)
        Assert.True(_host.Read(() => alice.InviteToParty("bob")));
        await _host.WaitUntilAsync(() => _host.Read(() => bob.Party.Invites.Count == 1));
        Assert.Equal(1, invited);
        var from = _host.Read(() => bob.Party.Invites[0]);
        Assert.Equal("Alice", from.FromName);
        _host.Read(() => bob.RespondPartyInvite(from.FromId, accept: true));
        await _host.WaitUntilAsync(() => _host.Read(() => alice.Party.Members.Count == 2 && bob.Party.Members.Count == 2));
        Assert.True(_host.Read(() => alice.Party.IsLeader(alice.CharacterId)));
        Assert.False(_host.Read(() => bob.Party.IsLeader(bob.CharacterId)));
        Assert.Empty(_host.Read(() => bob.Party.Invites));

        // 파티 채팅 · 파티원 위치/HP
        _host.Read(() => bob.SayToParty("가자"));
        await _host.WaitUntilAsync(() => _host.Read(() => chat.Any(m => m.Channel == WorldChatChannels.Party && m.Text == "가자" && m.From == "Bob")));
        await _host.WaitUntilAsync(() => _host.Read(() => alice.Party.TryGetVitals(bob.CharacterId, out var v) && v.HpPct == 100 && v.MapId == 1));

        // 파티원이 먼저 던전에 — LeaderFirst, 제자리(맵 1)
        _host.Read(() => bob.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => results.Any(r => r.Action == WorldPartyActions.Instance && r.Code == WorldPartyResultCodes.LeaderFirst)));
        Assert.Equal(0, bob.Transfers);

        // 파티장이 열고 (다른 서버 B — 자동 이동), 파티원이 따라 들어가면 같은 인스턴스
        _host.Read(() => alice.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => alice.Transfers == 1 && alice.State == WorldConnectionState.Entered && alice.Zone?.MapId == 3);
        _host.Read(() => bob.Move(63.3f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => bob.Movement.Pending == 0));
        _host.Read(() => bob.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => bob.Transfers == 1 && bob.State == WorldConnectionState.Entered && bob.Zone?.MapId == 3);
        Assert.Equal(alice.Zone!.Instance, bob.Zone!.Instance);
        Assert.NotEqual(0u, alice.Zone.Instance);
        await _host.WaitUntilAsync(() => _host.Read(() => alice.Party.Members.Count == 2)); // 옮겨 간 서버에서도 파티 그대로

        // 떠나면 둘이라 해산
        _host.Read(() => bob.LeaveParty());
        await _host.WaitUntilAsync(() => _host.Read(() => !alice.Party.InParty && !bob.Party.InParty));
        Assert.Contains(results, r => r.Action == WorldPartyActions.Leave && r.Code == WorldPartyResultCodes.Ok);

        // 클라이언트 상수는 서버와 같은 값
        Assert.Equal(
            [Neo.World.Party.PartyActions.Instance, Neo.World.Party.PartyResultCodes.LeaderFirst, Neo.World.Party.PartyResultCodes.NoServer, Neo.World.Party.PartyLootRules.RoundRobin],
            new[] { WorldPartyActions.Instance, WorldPartyResultCodes.LeaderFirst, WorldPartyResultCodes.NoServer, WorldPartyLootRules.RoundRobin });
    }

    [Fact]
    public async Task Say_whisper_and_rejections_arrive_as_events()
    {
        await _host.StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        var (_, aliceWorld) = await _host.SignInAsync("alice");
        var (_, bobWorld) = await _host.SignInAsync("bob");
        await using var alice = (await aliceWorld.EnterAsync((await aliceWorld.CreateCharacterAsync("Alice")).Value.Id)).Value;
        await using var bob = (await bobWorld.EnterAsync((await bobWorld.CreateCharacterAsync("Bob")).Value.Id)).Value;
        var aliceGot = new List<ChatMessage>();
        var bobGot = new List<ChatMessage>();
        var rejected = new List<ChatResult>();
        alice.ChatReceived += aliceGot.Add;
        alice.ChatRejected += rejected.Add;
        bob.ChatReceived += bobGot.Add;
        await _host.WaitUntilAsync(() => alice.Zone is not null && bob.Zone is not null);

        Assert.True(_host.Read(() => alice.Say("안녕 밥")));
        await _host.WaitUntilAsync(() => _host.Read(() => bobGot.Any(m => m.Text == "안녕 밥" && m.From == "Alice" && m.Channel == WorldChatChannels.Say)));
        await _host.WaitUntilAsync(() => _host.Read(() => aliceGot.Any(m => m.Text == "안녕 밥"))); // 내 말도 돌아온다

        _host.Read(() => bob.Whisper("alice", "귓속말")); // 이름은 대소문자를 가리지 않는다
        await _host.WaitUntilAsync(() => _host.Read(() => aliceGot.Any(m => m.Channel == WorldChatChannels.Whisper && m.From == "Bob" && m.To == "Alice")));

        _host.Read(() => alice.Whisper("Nobody", "?"));
        _host.Read(() => alice.Chat(WorldChatChannels.Party, "파티"));
        await _host.WaitUntilAsync(() => _host.Read(() => rejected.Count == 2));
        Assert.Equal(
            [(WorldChatChannels.Whisper, WorldChatResultCodes.TargetNotFound), (WorldChatChannels.Party, WorldChatResultCodes.NoParty)],
            _host.Read(() => rejected.Select(r => (r.Channel, r.Code)).OrderBy(r => r.Channel).ToList()));

        // 클라이언트 상수는 서버와 같은 값
        Assert.Equal(
            [Neo.World.Chat.ChatChannels.Say, Neo.World.Chat.ChatChannels.Zone, Neo.World.Chat.ChatChannels.Whisper, Neo.World.Chat.ChatChannels.Party, Neo.World.Chat.ChatResultCodes.NotInZone, Neo.World.Chat.ChatResultCodes.NoParty],
            new[] { WorldChatChannels.Say, WorldChatChannels.Zone, WorldChatChannels.Whisper, WorldChatChannels.Party, WorldChatResultCodes.NotInZone, WorldChatResultCodes.NoParty });
    }

    [Fact]
    public async Task Walking_onto_gold_picks_it_up()
    {
        await _host.StartZoneAsync("zone-a", [1], configure: z => { z.Width = 32; z.Height = 32; z.GoldPickups = 1; z.GoldPerPickup = 5; z.ViewRadius = 32; });
        await _host.StartGatewayAsync();
        var (_, world) = await _host.SignInAsync("gus");
        var character = (await world.CreateCharacterAsync("Gus")).Value;
        await using var gus = (await world.EnterAsync(character.Id)).Value;
        var picked = new List<GoldPickup>();
        gus.GoldPicked += picked.Add;
        await _host.WaitUntilAsync(() => _host.Read(() => gus.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Gold)));
        var gold = _host.Read(() => gus.Entities.All.Values.First(e => e.Kind == WorldEntityKinds.Gold));

        // 틱마다 0.3m 씩 골드 쪽으로
        for (var i = 0; i < 200 && _host.Read(() => picked.Count) == 0; i++)
        {
            _host.Read(() =>
            {
                var dx = gold.X - gus.Movement.X;
                var dz = gold.Z - gus.Movement.Z;
                var distance = MathF.Sqrt(dx * dx + dz * dz);
                var step = Math.Min(0.3f, distance);
                return distance < 0.001f ? 0 : gus.Move(gus.Movement.X + dx / distance * step, gus.Movement.Z + dz / distance * step);
            });
            await Task.Delay(50);
        }

        await _host.WaitUntilAsync(() => _host.Read(() => picked.Count == 1));
        Assert.Equal(gold.Id, picked[0].EntityId);
        Assert.Equal(5u, picked[0].Amount);
        await _host.WaitUntilAsync(() => _host.Read(() => !gus.Entities.TryGet(gold.Id, out _))); // 주운 골드는 사라지고
        await _host.WaitUntilAsync(() => _host.Read(() => gus.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Gold))); // 다른 곳에 새로
    }

    [Fact]
    public async Task Target_skill_cooldowns_and_a_kill_arrive_through_the_combat_state()
    {
        await _host.StartZoneAsync("zone-a", [1], world: o =>
        {
            o.Combat.Monsters.Add(new MonsterDefinition { Id = 1, MaxHp = 25, AggroRadius = 0, RespawnSeconds = 600 });
            o.Zones[0].Monsters.Add(new ZoneMonsterSpawn { Type = 1, X = 65, Z = 64, Radius = 0 });
        });
        await _host.StartGatewayAsync();
        var (_, world) = await _host.SignInAsync("ivy");
        var character = (await world.CreateCharacterAsync("Ivy")).Value;
        await using var ivy = (await world.EnterAsync(character.Id)).Value;
        var results = new List<SkillResult>();
        var hits = new List<CombatEvent>();
        _host.Read(() =>
        {
            ivy.Combat.SkillResult += results.Add;
            ivy.Combat.CombatEvent += hits.Add;
            return 0;
        });

        await _host.WaitUntilAsync(() => _host.Read(() => ivy.Combat.MaxHp == 100 && ivy.Combat.Hp == 100));
        await _host.WaitUntilAsync(() => _host.Read(() => ivy.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Monster)));
        var monster = _host.Read(() => ivy.Entities.All.Values.First(e => e.Kind == WorldEntityKinds.Monster));

        // 타깃 → 서버가 HP 를 알려 준다
        _host.Read(() => ivy.SelectTarget(monster.Id));
        await _host.WaitUntilAsync(() => _host.Read(() => ivy.Combat.TargetId == monster.Id && ivy.Combat.TargetMaxHp == 25));

        // 치고 바로 또 치면 글로벌 쿨다운 (한 번에는 죽지 않는다 — 치명타도 18)
        var first = _host.Read(() => ivy.UseSkill(1));
        var second = _host.Read(() => ivy.UseSkill(1));
        await _host.WaitUntilAsync(() => _host.Read(() => results.Count == 2));
        Assert.Equal((first, WorldSkillResultCodes.Ok), (results[0].Seq, results[0].Code));
        Assert.Equal((second, WorldSkillResultCodes.GlobalCooldown), (results[1].Seq, results[1].Code));
        Assert.True(_host.Read(() => ivy.Combat.CooldownOf(1)) > TimeSpan.Zero);
        await _host.WaitUntilAsync(() => _host.Read(() => hits.Count >= 1 && ivy.Combat.TargetHp < 25));
        Assert.Equal((ivy.EntityId, monster.Id), (hits[0].SourceId, hits[0].TargetId));

        // 쿨다운이 끝날 때마다 다시 — 죽을 때까지 (25 HP: 많아야 세 번 더)
        for (var i = 0; i < 4 && !_host.Read(() => hits.Any(h => (h.Flags & (byte)WorldCombatFlags.Killed) != 0)); i++)
        {
            await _host.WaitUntilAsync(() => _host.Read(() => ivy.Combat.CooldownOf(1) == TimeSpan.Zero));
            var count = _host.Read(() => hits.Count);
            _host.Read(() => ivy.UseSkill(1));
            await _host.WaitUntilAsync(() => _host.Read(() => hits.Count > count));
        }

        Assert.Contains(hits, h => (h.Flags & (byte)WorldCombatFlags.Killed) != 0);
    }
}

/// <summary>
/// 메시지를 한 번에 하나씩 (잠금 안에서) — 테스트는 같은 잠금으로 읽는다 (게임의 메인 스레드 대신).
/// <see cref="Lag"/> 를 주면 받은 순서대로 늦게 실행한다 (다음 프레임에야 도는 게임 메인 스레드처럼).
/// </summary>
internal sealed class SerialDispatcher : IMainThreadDispatcher
{
    private readonly System.Threading.Channels.Channel<Action> _queue = System.Threading.Channels.Channel.CreateUnbounded<Action>();
    private Task? _worker;

    public object Gate { get; } = new();

    public TimeSpan Lag { get; set; }

    public void Post(Action action)
    {
        if (Lag <= TimeSpan.Zero)
        {
            lock (Gate)
            {
                action();
            }

            return;
        }

        _worker ??= Task.Run(async () =>
        {
            await foreach (var next in _queue.Reader.ReadAllAsync())
            {
                await Task.Delay(Lag);
                lock (Gate)
                {
                    next();
                }
            }
        });
        _queue.Writer.TryWrite(action);
    }
}

/// <summary>게이트웨이 + 존 서버들 (Kestrel, 메모리 백플레인 · 캐릭터 저장소 공유). 인증은 <c>Bearer test:{사용자}</c>.</summary>
internal sealed class WorldTestHost : IAsyncDisposable
{
    private readonly InMemoryWorldBackplane _backplane = new();
    private readonly InMemoryCharacterStore _characters = new();
    private readonly Dictionary<string, WebApplication> _zones = [];
    private readonly List<NeoClient> _clients = [];
    private WebApplication? _gateway;

    public SerialDispatcher Dispatcher { get; } = new();

    public T Read<T>(Func<T> read)
    {
        lock (Dispatcher.Gate)
        {
            return read();
        }
    }

    public WorldEntryHost Host(string serverId) => _zones[serverId].Services.GetRequiredService<WorldEntryHost>();

    private static Dictionary<string, string?> EntrySettings(string? serverId = null) => new()
    {
        ["Neo:World:Entry:ServerId"] = serverId,
        ["Neo:World:Entry:PublicHost"] = "127.0.0.1",
        ["Neo:World:Entry:RefreshInterval"] = "00:00:00.200",
        ["Neo:World:Entry:ServerLease"] = "00:00:02",
        ["Neo:World:Entry:SessionLease"] = "00:00:05",
        ["Neo:World:Entry:KickTimeout"] = "00:00:05",
    };

    public async Task StartGatewayAsync()
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(EntrySettings());
        builder.Services.AddNeoWorldGateway(builder.Configuration);
        builder.Services.UseWorldBackplane(_backplane);
        builder.Services.UseWorldCharacterStore(_characters);
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, BearerTestAuthentication>("test", null);
        builder.Services.AddAuthorization();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapNeoWorldCharacterEndpoints();
        app.MapNeoWorldEndpoints();
        await app.StartAsync();
        _gateway = app;
    }

    public async Task StartZoneAsync(string serverId, ushort[] maps, TimeSpan? grace = null, (ushort Map, ZoneExit Exit)[]? exits = null, Action<ZoneDefinition>? configure = null, Action<WorldOptions>? world = null)
    {
        var tcp = FreePort();
        var http = FreePort();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://127.0.0.1:{http}");
        var settings = EntrySettings(serverId);
        settings["Neo:World:TcpAddress"] = "127.0.0.1";
        settings["Neo:World:TcpPort"] = tcp.ToString(CultureInfo.InvariantCulture);
        settings["Neo:World:WebSocketPath"] = "/world";
        settings["Neo:World:Entry:PublicWebSocketUrl"] = $"ws://127.0.0.1:{http}/world";
        settings["Neo:World:Entry:ReconnectGrace"] = (grace ?? TimeSpan.FromSeconds(2)).ToString();
        settings["Neo:World:Workers"] = "1";
        for (var i = 0; i < maps.Length; i++)
        {
            settings[$"Neo:World:Zones:{i}:MapId"] = maps[i].ToString(CultureInfo.InvariantCulture);
            settings[$"Neo:World:Zones:{i}:Width"] = "128";
            settings[$"Neo:World:Zones:{i}:Height"] = "128";
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddNeoWorld(builder.Configuration).AddEntry();
        builder.Services.PostConfigure<WorldOptions>(o =>
        {
            foreach (var zone in o.Zones)
            {
                configure?.Invoke(zone);
            }

            foreach (var (map, exit) in exits ?? [])
            {
                o.Zones.First(z => z.MapId == map).Exits.Add(exit);
            }

            world?.Invoke(o);
        });
        builder.Services.UseWorldBackplane(_backplane);
        var app = builder.Build();
        app.UseNeoWorld();
        await app.StartAsync();
        _zones[serverId] = app;
    }

    /// <summary>로그인한 클라이언트 (토큰 = test:{사용자}).</summary>
    public async Task<(NeoClient Client, NeoWorld World)> SignInAsync(string userId, Action<WorldConnectionOptions>? options = null)
    {
        var tokens = new MemoryTokenStore();
        await tokens.SaveAsync(new StoredTokens { AccessToken = "test:" + userId, AccessExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
        var client = new NeoClient(new NeoClientOptions
        {
            BaseUrl = new Uri(_gateway!.Urls.First()),
            TokenStore = tokens,
            Dispatcher = Dispatcher,
            Language = "ko",
        });
        _clients.Add(client);
        Assert.True(await client.Auth.RestoreAsync());
        var connection = new WorldConnectionOptions { ClientVersion = "world-client-tests", PingInterval = TimeSpan.FromMilliseconds(100) };
        options?.Invoke(connection);
        return (client, new NeoWorld(client, connection));
    }

    public async Task WaitUntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var until = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "조건이 제때 맞지 않았습니다.");
            await Task.Delay(20);
        }
    }

    private static int _lastPort = Random.Shared.Next(20_000, 30_000);

    /// <summary>
    /// 빈 포트. OS 가 고르게 하면(포트 0) 서버가 열기 전에 다른 테스트의 나가는 연결이 그 번호를 가져갈 수 있어,
    /// 나가는 연결이 쓰지 않는 범위(Linux 32768 · Windows 49152 아래)에서 차례로 고른다.
    /// </summary>
    private static int FreePort()
    {
        while (true)
        {
            var port = Interlocked.Increment(ref _lastPort);
            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return port;
            }
            catch (SocketException) when (port < 32_000)
            {
                // 쓰는 중 — 다음 번호로
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            client.Dispose();
        }

        foreach (var app in _zones.Values.Append(_gateway).OfType<WebApplication>())
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private sealed class BearerTestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer test:", StringComparison.Ordinal))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, header["Bearer test:".Length..])], "test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "test")));
        }
    }
}
