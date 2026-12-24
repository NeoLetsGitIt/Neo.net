using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Neo.Client;
using Neo.Client.World;
using Neo.Economy;
using Neo.Economy.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Neo.World.Protocol;
using Neo.Wander.Server;

namespace Neo.Wander.Tests;

/// <summary>샘플 서버를 실제 포트(TCP · HTTP)와 임시 SQLite 파일로 띄운다. <c>split</c> 이면 맵 2 를 같은 프로세스의 두 번째 존 서버로.</summary>
public sealed class WanderTestServer : IAsyncDisposable
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"neo-wander-{Guid.NewGuid():N}.db");
    private WebApplication? _app;

    public Uri BaseAddress { get; private set; } = null!;

    /// <summary>서버 서비스 (원장에 미리 넣어 두기 등).</summary>
    public IServiceProvider Services => _app!.Services;

    public static async Task<WanderTestServer> StartAsync(bool split = false, IDictionary<string, string?>? settings = null)
    {
        var server = new WanderTestServer();
        var http = FreePort();
        var tcp = FreePort();
        var secondHttp = FreePort();
        var values = new Dictionary<string, string?>
        {
            ["Wander:Database"] = server._database,
            ["Wander:SplitMaps"] = split ? "true" : "false",
            ["Wander:SecondTcpPort"] = FreePort().ToString(),
            ["Wander:SecondHttpUrl"] = $"http://127.0.0.1:{secondHttp}",
            ["Neo:World:TcpPort"] = tcp.ToString(),
            ["Neo:World:Entry:PublicHost"] = "127.0.0.1",
            ["Neo:World:Entry:PublicWebSocketUrl"] = $"ws://127.0.0.1:{http}/world",
            ["Neo:World:Persistence:GoldFlushInterval"] = "00:00:01",
            ["Neo:Web:EnableSwagger"] = "false",
        };
        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            values[key] = value;
        }

        server._app = await WanderServer.BuildAsync(["--urls", $"http://127.0.0.1:{http}", "--contentRoot", AppContext.BaseDirectory],
            builder => builder.Configuration.AddInMemoryCollection(values));
        await server._app.StartAsync();
        server.BaseAddress = new Uri($"http://127.0.0.1:{http}/");
        return server;
    }

    /// <summary>새 게스트로 로그인한 플레이어 (기기 자격 · 토큰은 메모리).</summary>
    public async Task<(NeoClient Client, NeoWorld World)> NewPlayerAsync(bool webSocket = false, IMainThreadDispatcher? dispatcher = null)
    {
        var client = new NeoClient(new NeoClientOptions
        {
            BaseUrl = BaseAddress,
            Language = "ko",
            ClientVersion = "wander-tests/1.0",
            DeviceCredentialStore = new MemoryDeviceCredentialStore(),
            TokenStore = new MemoryTokenStore(),
            Dispatcher = dispatcher ?? new SerialDispatcher(),
        });
        var login = await client.Auth.LoginAsGuestAsync();
        Assert.True(login.IsSuccess, login.Error?.ToString());
        return (client, new NeoWorld(client, new WorldConnectionOptions { ClientVersion = "wander-tests/1.0", PreferWebSocket = webSocket }));
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        foreach (var file in new[] { _database, _database + "-wal", _database + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}

/// <summary>SDK 콜백을 잠금 안에서 차례로 (테스트의 "메인 스레드").</summary>
public sealed class SerialDispatcher : IMainThreadDispatcher
{
    public object Gate { get; } = new();

    public void Post(Action action)
    {
        lock (Gate) action();
    }
}

public class WanderSampleTests
{
    private static async Task<bool> WaitAsync(Func<Task<bool>> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (await condition()) return true;
            await Task.Delay(100);
        }

        return await condition();
    }

    private static async Task<bool> WaitAsync(Func<bool> condition, double seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            if (condition()) return true;
            await Task.Delay(50);
        }

        return condition();
    }

    /// <summary>(x, z) 까지 6m/s 로 걷는다 (20Hz).</summary>
    private static async Task<bool> WalkAsync(WorldConnection c, SerialDispatcher gate, float x, float z, Func<bool>? stop = null, double seconds = 20)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            lock (gate.Gate)
            {
                if (stop?.Invoke() == true) return true;
                if (c.State == WorldConnectionState.Entered && c.Zone is not null)
                {
                    var dx = x - c.Movement.X;
                    var dz = z - c.Movement.Z;
                    var d = MathF.Sqrt(dx * dx + dz * dz);
                    if (d < 0.05f && stop is null) return true;
                    if (d >= 0.05f)
                    {
                        var step = MathF.Min(0.3f, d);
                        c.Move(c.Movement.X + dx / d * step, c.Movement.Z + dz / d * step, 0);
                    }
                }
            }

            await Task.Delay(50);
        }

        return stop?.Invoke() ?? false;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Guest_creates_a_character_enters_and_sees_others_npcs_and_gold(bool webSocket)
    {
        await using var server = await WanderTestServer.StartAsync();
        var gateA = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(webSocket, gateA);
        var (clientB, worldB) = await server.NewPlayerAsync(webSocket);
        using var _a = clientA;
        using var _b = clientB;

        Assert.Empty((await worldA.ListCharactersAsync()).Value);
        var ash = await worldA.CreateCharacterAsync("Ash" + Guid.NewGuid().ToString("N")[..6]);
        Assert.True(ash.IsSuccess, ash.Error?.ToString());
        var taken = await worldB.CreateCharacterAsync(ash.Value.Name);
        Assert.Equal(WorldErrorCodes.NameTaken, taken.Error?.Code);
        var birch = await worldB.CreateCharacterAsync("Birch" + Guid.NewGuid().ToString("N")[..6]);
        Assert.True(birch.IsSuccess, birch.Error?.ToString());

        var a = (await worldA.EnterAsync(ash.Value.Id)).Value;
        var b = (await worldB.EnterAsync(birch.Value.Id)).Value;
        await using var _ca = a;
        await using var _cb = b;
        Assert.Equal(1, a.Zone!.MapId);

        Assert.True(await WaitAsync(() => { lock (gateA.Gate) return a.Entities.TryGet(b.EntityId, out _); }), "A 가 B 를 본다");
        Assert.True(await WaitAsync(() => { lock (gateA.Gate) return a.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Npc); }), "NPC");
        Assert.True(await WaitAsync(() => { lock (gateA.Gate) return a.Entities.All.Values.Any(e => e.Kind == WorldEntityKinds.Gold); }), "골드");

        // A 가 걸으면 B 화면에서 A 가 움직인다
        float startX;
        lock (gateA.Gate) startX = a.Movement.X;
        Assert.True(await WalkAsync(a, gateA, startX + 3, a.Movement.Z));
        Assert.True(await WaitAsync(() => b.Entities.TryGet(a.EntityId, out var e) && Math.Abs(e.X - startX) > 2.5f), "B 가 A 의 이동을 받는다");
        Assert.Equal(0, a.Movement.Corrections);
    }

    [Fact]
    public async Task Picked_up_gold_reaches_the_ledger_wallet()
    {
        // 골드를 촘촘히 깔아 바로 줍게 한다
        await using var server = await WanderTestServer.StartAsync(settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:GoldPickups"] = "800", ["Neo:World:Zones:0:GoldPerPickup"] = "3" });
        var gate = new SerialDispatcher();
        var (client, world) = await server.NewPlayerAsync(dispatcher: gate);
        using var _ = client;
        var character = (await world.CreateCharacterAsync("Gold" + Guid.NewGuid().ToString("N")[..6])).Value;
        var c = (await world.EnterAsync(character.Id)).Value;
        await using var _c = c;

        long picked = 0;
        c.GoldPicked += g => Interlocked.Add(ref picked, g.Amount);
        for (var i = 0; i < 5 && Interlocked.Read(ref picked) == 0; i++)
        {
            WorldEntity? gold;
            lock (gate.Gate)
            {
                gold = c.Entities.All.Values.Where(e => e.Kind == WorldEntityKinds.Gold)
                    .OrderBy(e => MathF.Abs(e.X - c.Movement.X) + MathF.Abs(e.Z - c.Movement.Z)).FirstOrDefault();
            }

            if (gold is null)
            {
                await Task.Delay(200);
                continue;
            }

            await WalkAsync(c, gate, gold.X, gold.Z, () => Interlocked.Read(ref picked) > 0, 10);
        }

        Assert.True(Interlocked.Read(ref picked) > 0, "골드를 줍는다");
        Assert.Equal(0, Interlocked.Read(ref picked) % 3);

        // 묶어서 원장에 (GoldFlushInterval 1초)
        long wallet = 0;
        Assert.True(await WaitAsync(() =>
        {
            var w = world.GetWalletAsync(character.Id).GetAwaiter().GetResult();
            wallet = w.IsSuccess ? w.Value.Currencies.FirstOrDefault(x => x.Code == "gold")?.Amount ?? 0 : 0;
            return wallet >= Interlocked.Read(ref picked);
        }, 10), $"지갑 {wallet}, 주움 {picked}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Walking_east_crosses_to_the_second_zone_server_without_a_break(bool webSocket)
    {
        // 숲과의 경계 가까이에서 시작
        await using var server = await WanderTestServer.StartAsync(split: true, settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:SpawnX"] = "184", ["Neo:World:Zones:0:SpawnZ"] = "96" });
        var gate = new SerialDispatcher();
        var (client, world) = await server.NewPlayerAsync(webSocket, gate);
        using var _ = client;
        var character = (await world.CreateCharacterAsync("Fern" + Guid.NewGuid().ToString("N")[..6])).Value;
        var c = (await world.EnterAsync(character.Id)).Value;
        await using var _c = c;
        Assert.Equal(1, c.Zone!.MapId);
        var entity = c.EntityId;

        Assert.True(await WalkAsync(c, gate, 200, 96, () => c.Zone?.MapId == 2, 15), "숲(맵 2)으로");
        Assert.Equal((1, 0), (c.Crossings, c.Transfers)); // 다른 존 서버로 걸어 넘었다 — 존 이동(다시 채우기) 없이
        Assert.True(c.Movement.X is > 192 and < 201, $"대륙 좌표 {c.Movement.X}");
        Assert.Equal(entity, c.EntityId);

        // 다시 걸을 수 있다 (새 서버에서 이동 확인)
        float x;
        lock (gate.Gate) x = c.Movement.X;
        Assert.True(await WalkAsync(c, gate, x + 2, c.Movement.Z));
        Assert.Equal(0, c.Movement.Corrections);

        // 나갈 때 맵 2 로 저장 → 다시 들어오면 두 번째 서버로
        await c.DisposeAsync();
        Assert.True(await WaitAsync(() => world.ListCharactersAsync().GetAwaiter().GetResult().Value.Single().MapId == 2, 10));
        var again = (await world.EnterAsync(character.Id)).Value;
        await using var _again = again;
        Assert.Equal(2, again.Zone!.MapId);
    }

    [Fact]
    public async Task Chat_is_filtered_and_whispers_reach_the_second_zone_server()
    {
        // 출구 옆에서 시작 — B 만 숲(두 번째 존 서버)으로 건너간다
        await using var server = await WanderTestServer.StartAsync(split: true, settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:SpawnX"] = "184", ["Neo:World:Zones:0:SpawnZ"] = "96" });
        var gate = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(dispatcher: gate);
        var (clientB, worldB) = await server.NewPlayerAsync(dispatcher: gate);
        using var _a = clientA;
        using var _b = clientB;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var a = (await worldA.EnterAsync((await worldA.CreateCharacterAsync("Ash" + suffix)).Value.Id)).Value;
        var b = (await worldB.EnterAsync((await worldB.CreateCharacterAsync("Bay" + suffix)).Value.Id)).Value;
        await using var _ca = a;
        await using var _cb = b;
        var gotA = new List<ChatMessage>();
        var gotB = new List<ChatMessage>();
        var rejectedA = new List<ChatResult>();
        lock (gate.Gate)
        {
            a.ChatReceived += gotA.Add;
            a.ChatRejected += rejectedA.Add;
            b.ChatReceived += gotB.Add;
        }

        bool Seen(List<ChatMessage> list, Func<ChatMessage, bool> match)
        {
            lock (gate.Gate) return list.Any(match);
        }

        // 주변 채팅 — 샘플 필터가 가린다 (appsettings Wander:Chat)
        lock (gate.Gate) a.Say("안녕 바보야");
        Assert.True(await WaitAsync(() => Seen(gotB, m => m.Text == "안녕 **야" && m.From == "Ash" + suffix), 5), "B 가 가린 본문을 받는다");

        // 막는 낱말은 거절
        lock (gate.Gate) a.Say("광고문구 입니다");
        Assert.True(await WaitAsync(() => { lock (gate.Gate) return rejectedA.Any(r => r.Code == WorldChatResultCodes.Blocked); }, 5));

        // B 가 숲(다른 존 서버)으로 → 존 채팅은 닿지 않고, 귓속말은 서버를 넘어 닿는다
        Assert.True(await WalkAsync(b, gate, 200, 96, () => b.Zone?.MapId == 2, 15), "숲(맵 2)으로");
        lock (gate.Gate) a.SayToZone("초원 사람들");
        lock (gate.Gate) a.Whisper("bay" + suffix, "숲은 어때?"); // 이름은 대소문자를 가리지 않는다
        Assert.True(await WaitAsync(() => Seen(gotB, m => m.Channel == WorldChatChannels.Whisper && m.Text == "숲은 어때?" && m.To == "Bay" + suffix), 5), "다른 존 서버로 귓속말");
        Assert.True(await WaitAsync(() => Seen(gotA, m => m.Channel == WorldChatChannels.Zone && m.Text == "초원 사람들"), 5));
        Assert.False(Seen(gotB, m => m.Text == "초원 사람들"));
    }

    [Fact]
    public async Task Party_goes_into_the_cave_dungeon_together_and_leaving_saves_outside()
    {
        // 출구 옆에서 시작 → 숲(두 번째 존 서버) 서쪽 → 바로 남쪽의 동굴 입구 (파티 던전)
        await using var server = await WanderTestServer.StartAsync(split: true, settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:SpawnX"] = "184", ["Neo:World:Zones:0:SpawnZ"] = "96" });
        var gate = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(dispatcher: gate);
        var (clientB, worldB) = await server.NewPlayerAsync(dispatcher: gate);
        using var _a = clientA;
        using var _b = clientB;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var characterA = (await worldA.CreateCharacterAsync("Lead" + suffix)).Value;
        var a = (await worldA.EnterAsync(characterA.Id)).Value;
        var b = (await worldB.EnterAsync((await worldB.CreateCharacterAsync("Mate" + suffix)).Value.Id)).Value;
        await using var _cb = b;
        var results = new List<PartyResult>();
        lock (gate.Gate)
        {
            b.Party.Result += results.Add;
            a.InviteToParty("mate" + suffix);
        }

        Assert.True(await WaitAsync(() => { lock (gate.Gate) return b.Party.Invites.Count == 1; }, 5), "초대가 온다");
        lock (gate.Gate) b.RespondPartyInvite(b.Party.Invites[0].FromId, accept: true);
        Assert.True(await WaitAsync(() => { lock (gate.Gate) return a.Party.Members.Count == 2 && b.Party.Members.Count == 2; }, 5), "파티");

        Assert.True(await WalkAsync(a, gate, 200, 96, () => a.Zone?.MapId == 2, 15), "A 숲으로");
        Assert.True(await WalkAsync(b, gate, 200, 96, () => b.Zone?.MapId == 2, 15), "B 숲으로");

        // 파티원이 먼저 — 파티장이 먼저 열어야 한다
        Assert.True(await WalkAsync(b, gate, 203, 60, () => { lock (gate.Gate) return results.Any(r => r.Action == WorldPartyActions.Instance); }, 15), "B 동굴 입구로");
        lock (gate.Gate) Assert.Equal(WorldPartyResultCodes.LeaderFirst, results.Last(r => r.Action == WorldPartyActions.Instance).Code);
        Assert.Equal(2, b.Zone!.MapId);

        Assert.True(await WalkAsync(a, gate, 203, 60, () => a.Zone?.MapId == 3, 15), "A 동굴(던전)로");
        Assert.NotEqual(0u, a.Zone!.Instance);
        Assert.True(await WalkAsync(b, gate, 203, 64), "입구 바깥에서 한 발 물러섰다가");
        Assert.True(await WalkAsync(b, gate, 203, 60, () => b.Zone?.MapId == 3, 15), "B 도 동굴로");
        Assert.Equal(a.Zone.Instance, b.Zone!.Instance);

        // 던전에서 나가면 동굴 입구 앞(숲)으로 저장된다
        await a.DisposeAsync();
        Assert.True(await WaitAsync(() => worldA.ListCharactersAsync().GetAwaiter().GetResult().Value.Single().MapId == 2, 10), "숲으로 저장");
    }

    [Fact]
    public async Task Stats_endpoint_reports_tick_percentiles()
    {
        await using var server = await WanderTestServer.StartAsync();
        using var http = new HttpClient { BaseAddress = server.BaseAddress };

        // 플레이어가 있는 존만 틱 시간을 남긴다 — 한 명 들여보낸다
        var (client, world) = await server.NewPlayerAsync();
        using var _ = client;
        var character = (await world.CreateCharacterAsync("Stat" + Guid.NewGuid().ToString("N")[..6])).Value;
        var c = (await world.EnterAsync(character.Id)).Value;
        await using var _c = c;
        await Task.Delay(1000);

        var stats = await http.GetFromJsonAsync<WanderStatsDto>(WanderStatsEndpoints.Route + "?seconds=5");
        Assert.NotNull(stats);
        Assert.Equal(1, stats.Players);
        Assert.True(stats.Ticks > 0, $"틱 {stats.Ticks}");
        Assert.True(stats.TickP99Ms >= stats.TickP50Ms);
        Assert.True(stats.BytesSent > 0);
    }

    [Fact]
    public async Task Quest_from_the_elder_and_a_trade_between_two_players_settle_through_the_ledger()
    {
        // 골드를 정확히 비교한다 — 걷다가 바닥의 골드를 주우면 어긋나므로 놓지 않는다 (자리는 실행마다 다르다)
        await using var server = await WanderTestServer.StartAsync(settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:GoldPickups"] = "0" });
        var gate = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(dispatcher: gate);
        var (clientB, worldB) = await server.NewPlayerAsync(dispatcher: gate);
        using var _a = clientA;
        using var _b = clientB;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var ash = (await worldA.CreateCharacterAsync("Ash" + suffix)).Value;
        var bay = (await worldB.CreateCharacterAsync("Bay" + suffix)).Value;

        // 원장에 미리: Ash 골드 50 · 젤리 6, Bay 나무 검 하나
        var ledger = server.Services.GetRequiredService<ILedgerService>();
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(ash.Id, "test.seed", "seed-a", [AssetChange.Currency("gold", 50), AssetChange.Item("item.2001", 6)]))).IsSuccess);
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(bay.Id, "test.seed", "seed-b", [AssetChange.Item("item.1001", 1)]))).IsSuccess);

        var a = (await worldA.EnterAsync(ash.Id)).Value;
        var b = (await worldB.EnterAsync(bay.Id)).Value;
        await using var _ca = a;
        await using var _cb = b;
        T Read<T>(Func<T> check)
        {
            lock (gate.Gate) return check();
        }

        // 퀘스트: 입장하면 정의 · 목록이 온다 → 장로(시작점 바로 남쪽)에게 말하면 받을 수 있는 것
        Assert.True(await WaitAsync(() => Read(() => a.Quests.Definitions.Count == 4 && a.Combat.Items.ContainsKey(2001)), 10), "퀘스트 정의 · 가방");
        Assert.Equal("장로 하나", Read(() => a.Quests.NpcsOn(1).Single().Name));
        lock (gate.Gate) a.TalkToNpc(1);
        Assert.True(await WaitAsync(() => Read(() => a.Quests.Dialog is { NpcId: 1 }), 5), "장로 대화");
        Assert.Equal([(ushort)1, (ushort)2], Read(() => a.Quests.Dialog!.Offers.ToArray())); // 3 은 레벨 · 선행이 모자란다

        // 젤리 모으기: 이미 6개 — 받자마자 반납할 수 있다 → 반납하면 골드 15 · 젤리 −5
        var completed = new List<QuestCompleted>();
        lock (gate.Gate)
        {
            a.Quests.QuestCompleted += completed.Add;
            a.AcceptQuest(2);
        }

        Assert.True(await WaitAsync(() => Read(() => a.Quests.Active.TryGetValue(2, out var p) && p.IsReady && p.Count(0) == 5), 5), "젤리 모으기 반납 가능");
        lock (gate.Gate) a.TurnInQuest(2);
        Assert.True(await WaitAsync(() => Read(() => completed.Count == 1 && a.Quests.TimesCompleted(2) == 1 && a.Combat.Items.GetValueOrDefault((ushort)2001) == 1), 5), "반납");
        Assert.Equal(15u, completed[0].Gold);
        Assert.Equal(65, await ledger.GetBalanceAsync(ash.Id, AssetKinds.Currency, "gold"));

        // 거래: Ash 가 Bay 에게 신청 → 수락 → 골드 20 + 젤리 1 ↔ 나무 검 → 둘 다 잠금 · 확정
        var closedA = new List<TradeClosed>();
        var closedB = new List<TradeClosed>();
        lock (gate.Gate)
        {
            a.Trade.Closed += closedA.Add;
            b.Trade.Closed += closedB.Add;
            a.RequestTrade("bay" + suffix);
        }

        Assert.True(await WaitAsync(() => Read(() => b.Trade.Requests.Count == 1), 5), "신청이 온다");
        lock (gate.Gate) b.RespondTrade(b.Trade.Requests[0].TradeId, accept: true);
        Assert.True(await WaitAsync(() => Read(() => a.Trade.IsOpen && b.Trade.IsOpen), 5), "창이 열린다");
        lock (gate.Gate) a.OfferTrade(20, [new KeyValuePair<ushort, uint>(2001, 1)]);
        Assert.True(await WaitAsync(() => Read(() => b.Trade.Current!.TheirGold == 20), 5));
        lock (gate.Gate) b.OfferTrade(0, [new KeyValuePair<ushort, uint>(1001, 1)]);
        Assert.True(await WaitAsync(() => Read(() => a.Trade.Current!.TheirItems.Count == 1), 5));
        lock (gate.Gate)
        {
            a.LockTrade();
            b.LockTrade();
        }

        Assert.True(await WaitAsync(() => Read(() => a.Trade.CanConfirm && b.Trade.CanConfirm), 5), "둘 다 잠갔다");
        lock (gate.Gate)
        {
            a.ConfirmTrade();
            b.ConfirmTrade();
        }

        Assert.True(await WaitAsync(() => Read(() => closedA.Count == 1 && closedB.Count == 1), 5), "닫힌다");
        Assert.Equal(WorldTradeCloseReasons.Completed, closedA[0].Reason);
        Assert.True(await WaitAsync(() => Read(() => a.Combat.Items.GetValueOrDefault((ushort)1001) == 1 && b.Combat.Items.GetValueOrDefault((ushort)2001) == 1), 5), "가방이 바뀐다");
        Assert.False(Read(() => a.Trade.IsOpen));
        Assert.Equal(45, await ledger.GetBalanceAsync(ash.Id, AssetKinds.Currency, "gold"));
        Assert.Equal(20, await ledger.GetBalanceAsync(bay.Id, AssetKinds.Currency, "gold"));
        Assert.Equal(0, await ledger.GetBalanceAsync(bay.Id, AssetKinds.Item, "item.1001"));

        // 서버 수치: 거래 반영 시간 · 퀘스트 완료
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var stats = await http.GetFromJsonAsync<WanderStatsDto>(WanderStatsEndpoints.Route + "?seconds=60");
        Assert.Equal((1, 1L), (stats!.TradesSettled, stats.QuestsCompleted));
        Assert.True(stats.TradeSettleP99Ms > 0);
        Assert.Equal(1, stats.TradesClosed!["1"]);
    }

    [Fact]
    public async Task Guild_spans_both_zone_servers_and_account_storage_moves_items_between_characters()
    {
        // 출구 옆에서 시작 — B 는 숲(두 번째 존 서버)으로 건너가 길드 · 창고를 쓴다
        // 골드를 정확히 비교한다 — 걷다가 바닥의 골드를 주우면 어긋나므로 놓지 않는다 (자리는 실행마다 다르다)
        await using var server = await WanderTestServer.StartAsync(split: true, settings: new Dictionary<string, string?> { ["Neo:World:Zones:0:SpawnX"] = "184", ["Neo:World:Zones:0:SpawnZ"] = "96", ["Neo:World:Zones:0:GoldPickups"] = "0", ["Neo:World:Zones:1:GoldPickups"] = "0" });
        var gate = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(dispatcher: gate);
        var (clientB, worldB) = await server.NewPlayerAsync(dispatcher: gate);
        using var _a = clientA;
        using var _b = clientB;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var ash = (await worldA.CreateCharacterAsync("Ash" + suffix)).Value;
        var bay = (await worldB.CreateCharacterAsync("Bay" + suffix)).Value;
        var bay2 = (await worldB.CreateCharacterAsync("Bea" + suffix)).Value; // B 계정의 두 번째 캐릭터

        // 원장에 미리: Ash 골드 30, Bay 골드 8 · 늑대 송곳니 2(계정 귀속) · 장로의 부적 1(캐릭터 귀속)
        var ledger = server.Services.GetRequiredService<ILedgerService>();
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(ash.Id, "test.seed", "seed-a", [AssetChange.Currency("gold", 30)]))).IsSuccess);
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(bay.Id, "test.seed", "seed-b", [AssetChange.Currency("gold", 8), AssetChange.Item("item.2002", 2), AssetChange.Item("item.1003", 1)]))).IsSuccess);

        var a = (await worldA.EnterAsync(ash.Id)).Value;
        var b = (await worldB.EnterAsync(bay.Id)).Value;
        await using var _ca = a;
        T Read<T>(Func<T> check)
        {
            lock (gate.Gate) return check();
        }

        // 길드: Ash 가 만든다 (5 골드 — 원장) → Bay 를 이름으로 초대 → 수락
        Assert.True(await WaitAsync(() => Read(() => a.Combat.Gold == 30 && b.Combat.Items.ContainsKey(2002)), 10), "지갑 · 가방");
        var resultsA = new List<GuildResult>();
        var banks = new List<GuildBank>();
        var chatA = new List<ChatMessage>();
        lock (gate.Gate)
        {
            a.Guild.Result += resultsA.Add;
            a.Guild.BankChanged += banks.Add;
            a.ChatReceived += chatA.Add;
            a.CreateGuild("들판" + suffix[..3]);
        }

        Assert.True(await WaitAsync(() => Read(() => a.Guild.InGuild && a.Guild.RankOf(ash.Id) == WorldGuildRanks.Master), 5), string.Join(",", resultsA.Select(r => $"{r.Action}:{r.Code}")));
        Assert.True(await WaitAsync(async () => await ledger.GetBalanceAsync(ash.Id, AssetKinds.Currency, "gold") == 25, 5), "만들기 비용");
        lock (gate.Gate) a.InviteToGuild("bay" + suffix);
        Assert.True(await WaitAsync(() => Read(() => b.Guild.Invites.Count == 1), 5), "초대가 온다");
        lock (gate.Gate) b.RespondGuildInvite(b.Guild.Invites[0].GuildId, accept: true);
        Assert.True(await WaitAsync(() => Read(() => a.Guild.Members.Count == 2 && b.Guild.Members.Count == 2 && b.Guild.GuildId == a.Guild.GuildId), 5), "둘 다 길드원");

        // B 가 숲(다른 존 서버)으로 → 길드 채팅 · 금고 알림은 서버를 넘는다, 접속 상태는 그대로
        var arrived = 0;
        using (b.On<GuildState>(_ => arrived++))
        {
            Assert.True(await WalkAsync(b, gate, 200, 96, () => b.Zone?.MapId == 2, 15), "숲(맵 2)으로");
            Assert.True(await WaitAsync(() => Read(() => arrived > 0), 10), "새 서버가 길드를 읽었다"); // 그 전의 길드 채팅은 NoGuild
        }

        Assert.True(Read(() => a.Guild.TryGetMember(bay.Id, out var m) && m.Online));
        lock (gate.Gate) b.SayToGuild("숲에서 인사");
        Assert.True(await WaitAsync(() => Read(() => chatA.Any(m => m.Channel == WorldChatChannels.Guild && m.Text == "숲에서 인사" && m.From == "Bay" + suffix)), 5), "길드 채팅");
        lock (gate.Gate) b.DepositToGuild(5);
        Assert.True(await WaitAsync(() => Read(() => banks.Any(x => x.Gold == 5 && x.Delta == 5 && x.By == "Bay" + suffix)), 5), "금고 알림이 초원의 A 에게");
        var resultsB = new List<GuildResult>();
        lock (gate.Gate)
        {
            b.Guild.Result += resultsB.Add;
            b.WithdrawFromGuild(1); // 길드원은 꺼낼 수 없다 (간부 이상)
        }

        Assert.True(await WaitAsync(() => Read(() => resultsB.Any(r => r.Action == WorldGuildActions.Withdraw && r.Code == WorldGuildResultCodes.NoPermission)), 5));
        Assert.Equal(5, await ledger.GetBalanceAsync("guild:" + a.Guild.GuildId, AssetKinds.Currency, "gold"));

        // 계정 창고: 숲의 창고지기 솔 옆에서 연다 → 송곳니 2 · 골드 3 을 넣는다, 부적(캐릭터 귀속)은 거절
        var store = Read(() => b.Storage.Npcs.Single(n => n.MapId == 2));
        Assert.True(await WalkAsync(b, gate, store.X - 1, store.Z - 1), "창고지기에게");
        var storageResults = new List<StorageResult>();
        lock (gate.Gate)
        {
            b.Storage.Result += storageResults.Add;
            b.OpenStorage(store.Id);
        }

        Assert.True(await WaitAsync(() => Read(() => b.Storage.IsOpen && b.Storage.Slots == 50), 5), "창고가 열린다");
        lock (gate.Gate) b.DepositToStorage(0, [new KeyValuePair<ushort, uint>(1003, 1)]);
        Assert.True(await WaitAsync(() => Read(() => storageResults.Any(r => r.Code == WorldStorageResultCodes.CharacterBound && r.ItemId == 1003)), 5), "캐릭터 귀속은 거절");
        lock (gate.Gate) b.DepositToStorage(2, [new KeyValuePair<ushort, uint>(2002, 2)]);
        Assert.True(await WaitAsync(() => Read(() => b.Storage.CountOf(2002) == 2 && b.Storage.Gold == 2 && !b.Combat.Items.ContainsKey(2002)), 5), "넣었다");
        var account = clientB.Auth.User!.Id;

        // 같은 계정의 다른 캐릭터로 다시 들어가 꺼낸다 (B 의 연결은 닫는다 — 계정마다 월드 세션 하나)
        await b.DisposeAsync();
        var b2 = (await worldB.EnterAsync(bay2.Id)).Value;
        await using var _cb2 = b2;
        Assert.True(await WalkAsync(b2, gate, 200, 96, () => b2.Zone?.MapId == 2, 15), "두 번째 캐릭터도 숲으로");
        Assert.True(await WalkAsync(b2, gate, store.X - 1, store.Z - 1), "창고지기에게");
        lock (gate.Gate) b2.OpenStorage(store.Id);
        Assert.True(await WaitAsync(() => Read(() => b2.Storage.IsOpen && b2.Storage.CountOf(2002) == 2 && b2.Storage.Gold == 2), 5), "같은 계정 창고");
        lock (gate.Gate) b2.WithdrawFromStorage(2, [new KeyValuePair<ushort, uint>(2002, 2)]);
        Assert.True(await WaitAsync(() => Read(() => b2.Combat.Items.GetValueOrDefault((ushort)2002) == 2 && b2.Storage.CountOf(2002) == 0), 5), "꺼냈다");
        Assert.Equal(2, await ledger.GetBalanceAsync(bay2.Id, AssetKinds.Item, "item.2002"));
        Assert.Equal(0, await ledger.GetBalanceAsync("account:" + account, AssetKinds.Item, "item.2002"));
        Assert.True(await WaitAsync(async () => await ledger.GetBalanceAsync(bay2.Id, AssetKinds.Currency, "gold") == 2, 5), "창고 골드가 두 번째 캐릭터 지갑으로");

        // 서버 수치: 길드 쓰기 · 금고 · 창고 반영 시간 (서버 두 대 합)
        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var stats = await http.GetFromJsonAsync<WanderStatsDto>(WanderStatsEndpoints.Route + "?seconds=120");
        Assert.Equal(1, stats!.GuildActions![WorldGuildActions.Create.ToString()]);
        Assert.Equal(1, stats.GuildBankMoves);
        Assert.Equal(2, stats.StorageMoves);
        Assert.True(stats.StorageP99Ms > 0);
    }

    [Fact]
    public async Task Mail_and_auctions_cross_zone_servers_and_settle_through_the_ledger()
    {
        // 초원의 우편함 · 경매인을 출구 옆으로 옮겨 걷기를 줄이고, 기간을 짧게 — B 는 숲(두 번째 존 서버)에서 같은 경매장을 쓴다
        await using var server = await WanderTestServer.StartAsync(split: true, settings: new Dictionary<string, string?>
        {
            ["Neo:World:Zones:0:SpawnX"] = "184",
            ["Neo:World:Zones:0:SpawnZ"] = "96",
            // 골드를 정확히 비교한다 — 바닥의 골드를 주우면 어긋난다
            ["Neo:World:Zones:0:GoldPickups"] = "0",
            ["Neo:World:Zones:1:GoldPickups"] = "0",
            ["Neo:World:Mail:Npcs:0:X"] = "182",
            ["Neo:World:Mail:Npcs:0:Z"] = "94",
            ["Neo:World:Auction:Npcs:0:X"] = "182",
            ["Neo:World:Auction:Npcs:0:Z"] = "98",
            ["Neo:World:Auction:Durations:0"] = "00:00:06",
            ["Neo:World:Auction:SweepInterval"] = "00:00:01",
        });
        var gate = new SerialDispatcher();
        var (clientA, worldA) = await server.NewPlayerAsync(dispatcher: gate);
        var (clientB, worldB) = await server.NewPlayerAsync(dispatcher: gate);
        using var _a = clientA;
        using var _b = clientB;
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var ash = (await worldA.CreateCharacterAsync("Ash" + suffix)).Value;
        var bay = (await worldB.CreateCharacterAsync("Bay" + suffix)).Value;
        var ledger = server.Services.GetRequiredService<ILedgerService>();
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(ash.Id, "test.seed", "seed-a", [AssetChange.Currency("gold", 20), AssetChange.Item("item.2001", 5), AssetChange.Item("item.1001", 1)]))).IsSuccess);
        Assert.True((await ledger.ApplyAsync(new LedgerOperation(bay.Id, "test.seed", "seed-b", [AssetChange.Currency("gold", 50)]))).IsSuccess);

        var a = (await worldA.EnterAsync(ash.Id)).Value;
        var b = (await worldB.EnterAsync(bay.Id)).Value;
        await using var _ca = a;
        await using var _cb = b;
        T Read<T>(Func<T> check)
        {
            lock (gate.Gate) return check();
        }

        Assert.True(await WaitAsync(() => Read(() => a.Combat.Gold == 20 && b.Combat.Gold == 50 && a.Mail.Available && a.Auction.Available), 10), "지갑 · 안내");
        var mailResults = new List<MailResult>();
        var auctionResults = new List<AuctionResult>();
        var arrivedB = 0;
        lock (gate.Gate)
        {
            a.Mail.Result += mailResults.Add;
            b.Mail.Result += mailResults.Add;
            a.Auction.Result += auctionResults.Add;
            b.Auction.Result += auctionResults.Add;
            b.Mail.Arrived += _ => arrivedB++;
        }

        string Codes() => Read(() => "우편 " + string.Join(",", mailResults.Select(r => $"{r.Action}:{r.Code}")) + " 경매 " + string.Join(",", auctionResults.Select(r => $"{r.Action}:{r.Code}")));

        // B 는 숲으로 → 초원의 A 가 보낸 우편이 다른 존 서버의 B 에게
        Assert.True(await WalkAsync(b, gate, 200, 96, () => b.Zone?.MapId == 2, 15), "숲(맵 2)으로");
        Assert.True(await WalkAsync(b, gate, 208, 90), "숲 우편함 · 경매인 옆으로");
        lock (gate.Gate) a.SendMail("bay" + suffix, "선물", "젤리 두 개", 3, [new KeyValuePair<ushort, uint>(2001, 2)]);
        Assert.True(await WaitAsync(() => Read(() => arrivedB == 1), 5), "새 우편 알림 " + Codes());
        lock (gate.Gate) b.RequestMail();
        Assert.True(await WaitAsync(() => Read(() => b.Mail.Mails.Count == 1), 5), "목록");
        var gift = Read(() => b.Mail.Mails[0]);
        Assert.Equal(("선물", 3u, true), (gift.Subject, gift.Gold, gift.Claimable));
        lock (gate.Gate) b.ClaimMail(gift.Id);
        Assert.True(await WaitAsync(() => Read(() => b.Combat.Gold == 53 && b.Combat.Items.GetValueOrDefault((ushort)2001) == 2), 5), $"첨부 골드 {Read(() => b.Combat.Gold)} {Codes()}");

        // A 가 나무 검(6초 · 시작가 10)과 젤리(즉시 구매 5)를 올린다 → 숲의 B 가 찾아 입찰 · 구매
        lock (gate.Gate)
        {
            a.CreateAuction(1001, 1, 10);
            a.CreateAuction(2001, 3, 2, buyout: 5, duration: 1);
        }

        Assert.True(await WaitAsync(() => Read(() => auctionResults.Count(r => r.Action == WorldAuctionActions.Create && r.Code == WorldAuctionResultCodes.Ok) == 2), 5), Codes());
        lock (gate.Gate) b.SearchAuctions();
        Assert.True(await WaitAsync(() => Read(() => b.Auction.Auctions.Count == 2), 5), "숲에서도 같은 경매장");
        var (sword, jelly) = Read(() => (b.Auction.Auctions.Single(x => x.ItemId == 1001), b.Auction.Auctions.Single(x => x.ItemId == 2001)));
        lock (gate.Gate)
        {
            b.BidAuction(sword.Id, 10);
            b.BuyoutAuction(jelly.Id);
        }

        Assert.True(await WaitAsync(() => Read(() => b.Combat.Gold == 53 - 10 - 5), 5), "입찰 · 구매한 골드가 빠졌다 " + Codes());

        // 6초 뒤 정산 (어느 존 서버가 하든 한 번) — 물건은 B, 대금(수수료 5%는 내림 0)은 A 에게 우편으로.
        // 목록은 0.5초마다 — 더 자주 부르면 밀린 요청이 16개를 넘어 뒤의 받기까지 Busy 가 된다
        var polls = 0;
        Assert.True(await WaitAsync(() =>
        {
            lock (gate.Gate)
            {
                if (polls++ % 10 == 0)
                {
                    a.RequestMail();
                    b.RequestMail();
                }

                return a.Mail.Mails.Count(m => m.Kind == WorldMailKinds.AuctionSold) == 2 && b.Mail.Mails.Count(m => m.Kind == WorldMailKinds.AuctionWon) == 2;
            }
        }, 20), "정산 우편");
        lock (gate.Gate)
        {
            foreach (var m in b.Mail.Mails.Where(m => m.Claimable)) b.ClaimMail(m.Id);
            foreach (var m in a.Mail.Mails.Where(m => m.Claimable)) a.ClaimMail(m.Id);
        }

        Assert.True(await WaitAsync(() => Read(() => b.Combat.Items.GetValueOrDefault((ushort)1001) == 1 && b.Combat.Items.GetValueOrDefault((ushort)2001) == 5), 5), "산 물건 " + Codes());
        // A: 20 − 우편(1 + 3) − 올리는 값 2 + 대금 15 = 29
        Assert.True(await WaitAsync(async () => await ledger.GetBalanceAsync(ash.Id, AssetKinds.Currency, "gold") == 29, 5), "대금 " + Codes());
        Assert.Equal(38, await ledger.GetBalanceAsync(bay.Id, AssetKinds.Currency, "gold"));
        foreach (var owner in new[] { "mail:" + ash.Id, "mail:" + bay.Id, "auction:" + ash.Id })
        {
            Assert.Equal(0, await ledger.GetBalanceAsync(owner, AssetKinds.Currency, "gold"));
        }

        using var http = new HttpClient { BaseAddress = server.BaseAddress };
        var stats = await http.GetFromJsonAsync<WanderStatsDto>(WanderStatsEndpoints.Route + "?seconds=120");
        Assert.Equal((1 + 5, 4, 1L), (stats!.MailMoves, stats.AuctionMoves, stats.AuctionsSettled)); // 보내기 1 · 받기 5, 올리기 2 · 입찰 · 구매, 기간 정산 1
    }
}
