using Neo.Core.Configuration;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Neo.Client;
using Neo.Client.Realtime;
using Neo.Drop.Server;

namespace Neo.Drop.Tests;

/// <summary>손으로 움직이는 시계 — 플레이 시간 검사 · 일간 순위를 확인한다.</summary>
public sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>샘플 서버를 파일 SQLite(임시 파일)와 손 시계로 띄운다.</summary>
public sealed class DropHost : WebApplicationFactory<Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"neo-drop-{Guid.NewGuid():N}.db");

    /// <summary>고친 설정 파일을 두는 폴더 (만들기 전에는 없다).</summary>
    public string SettingsPath { get; } = Path.Combine(Path.GetTempPath(), $"neo-drop-settings-{Guid.NewGuid():N}");

    public ManualClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Drop:Database", _database);
        builder.UseSetting("Drop:ClientPath", "");
        builder.UseSetting("Neo:Settings:Path", SettingsPath);
        builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(Clock));
    }

    public NeoClient NewClient() => new(new NeoClientOptions
    {
        BaseUrl = Server.BaseAddress,
        HttpMessageHandler = Server.CreateHandler(),
        Language = "ko",
        ClientVersion = "drop-tests/1.0",
        DeviceCredentialStore = new MemoryDevices(),
    });

    public NeoRealtimeConnection NewHub(NeoClient client) => new(client, DropRoutes.Hub, new NeoRealtimeOptions
    {
        Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets,
        ConfigureHttpConnection = http => http.WebSocketFactory = async (context, ct) =>
        {
            var token = await client.Auth.GetAccessTokenAsync(ct);
            var uri = new UriBuilder(context.Uri) { Query = new UriBuilder(context.Uri).Query.TrimStart('?') + "&access_token=" + Uri.EscapeDataString(token!) };
            return await Server.CreateWebSocketClient().ConnectAsync(uri.Uri, ct);
        },
    });

    /// <summary>테스트가 고른 시드로 바꾼다 (입력 기록 fixture 를 그대로 쓰려고).</summary>
    public async Task SetSeedAsync(string gameId, uint seed)
    {
        using var scope = Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DropDbContext>();
        var game = await db.Games.FindAsync(gameId);
        game!.Seed = seed;
        await db.SaveChangesAsync();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (Directory.Exists(SettingsPath)) Directory.Delete(SettingsPath, recursive: true);
        foreach (var file in new[] { _database, _database + "-wal", _database + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    private sealed class MemoryDevices : IDeviceCredentialStore
    {
        private DeviceCredential? _credential;

        public Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_credential);

        public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default)
        {
            _credential = credential;
            return Task.CompletedTask;
        }

        public Task ClearAsync(CancellationToken cancellationToken = default)
        {
            _credential = null;
            return Task.CompletedTask;
        }
    }
}

public sealed record ReplayCase(string Name, uint Seed, string Actions, long Score, int Lines, int Pieces, bool Over, int? InvalidAt);

public class DropRulesTests
{
    /// <summary>서버와 같은 rules.json (실행 폴더에 복사된 것).</summary>
    internal static readonly DropGameRules Rules = Read();

    private static DropGameRules Read()
    {
        using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "rules.json"));
        return NeoRules.Read<DropGameRules>(file, "rules.json");
    }

    public static IEnumerable<object[]> Cases() =>
        JsonSerializer.Deserialize<List<ReplayCase>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "replays.json")), JsonSerializerOptions.Web)!
            .Select(c => new object[] { c.Name, c });

    /// <summary>TS 규칙(samples/Drop/cocos)이 만든 기록을 C# 규칙으로 다시 두면 같은 결과 — 클라이언트와 서버의 점수가 같다.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void Csharp_rules_match_the_typescript_rules(string name, ReplayCase expected)
    {
        var replay = DropEngine.Replay(expected.Seed, expected.Actions, Rules.Points);
        Assert.Equal((expected.Score, expected.Lines, expected.Pieces, expected.Over, expected.InvalidAt),
            (replay.Score, replay.Lines, replay.Pieces, replay.Over, replay.InvalidAt));
        Assert.NotEmpty(name);
    }

    [Fact]
    public void Reward_is_capped()
    {
        Assert.Equal(23 * 5 + 68, Rules.RewardFor(6860, 23));
        Assert.Equal(500, Rules.RewardFor(194200, 161));
    }
}

public class DropSampleTests
{
    private static readonly List<ReplayCase> Fixtures =
        JsonSerializer.Deserialize<List<ReplayCase>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "replays.json")), JsonSerializerOptions.Web)!;

    private static Task<bool> WaitAsync(Func<bool> condition) => WaitAsync(() => Task.FromResult(condition()));

    private static async Task<bool> WaitAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (await condition()) return true;
            await Task.Delay(50);
        }

        return await condition();
    }

    private static RequestOptions NewKey() => new() { IdempotencyKey = RequestOptions.NewIdempotencyKey() };

    private static string ResultPath(string gameId) => DropRoutes.Result.Replace("{gameId}", gameId);

    private static async Task<(string GameId, ApiResult<DropResultDto> Result)> PlayAsync(DropHost host, NeoClient neo, ReplayCase play)
    {
        var game = (await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null)).Value;
        await host.SetSeedAsync(game.GameId, play.Seed);
        host.Clock.Now = host.Clock.Now.AddMinutes(10);
        var result = await neo.PostAsync<DropResultRequest, DropResultDto>(ResultPath(game.GameId), new DropResultRequest(play.Actions, play.Score, play.Lines), NewKey());
        return (game.GameId, result);
    }

    [Fact]
    public async Task A_game_is_scored_with_the_rules_it_started_with()
    {
        await using var host = new DropHost();
        using var neo = host.NewClient();
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);
        host.Clock.Now = DateTimeOffset.UtcNow;
        var play = Fixtures.First(f => f is { InvalidAt: null, Lines: > 0 });
        var before = (await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null)).Value;
        await host.SetSeedAsync(before.GameId, play.Seed);

        Directory.CreateDirectory(host.SettingsPath);
        var rules = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rules.json"));
        await File.WriteAllTextAsync(Path.Combine(host.SettingsPath, "rules.json"), rules.Replace("\"perDroppedCell\": 2", "\"perDroppedCell\": 3"));
        Assert.Equal(["rules.json"], host.Services.GetRequiredService<NeoSettings>().Reload().Applied);

        host.Clock.Now = DateTimeOffset.UtcNow;
        var after = (await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null)).Value;
        await host.SetSeedAsync(after.GameId, play.Seed);
        Assert.Equal((2, 3), (before.Points.PerDroppedCell, after.Points.PerDroppedCell));
        host.Clock.Now = host.Clock.Now.AddMinutes(10);
        var request = new DropResultRequest(play.Actions, play.Score, play.Lines);   // 예전 점수 규칙으로 센 점수
        Assert.True((await neo.PostAsync<DropResultRequest, DropResultDto>(ResultPath(before.GameId), request, NewKey())).IsSuccess);
        Assert.Equal(DropRoutes.ScoreMismatch, (await neo.PostAsync<DropResultRequest, DropResultDto>(ResultPath(after.GameId), request, NewKey())).Error!.Code);
    }

    [Fact]
    public async Task Guest_submits_a_verified_score_gets_coins_and_climbs_the_leaderboard()
    {
        await using var host = new DropHost();
        using var neo = host.NewClient();
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);
        var me = (await neo.Auth.MeAsync()).Value;

        await using var hub = host.NewHub(neo);
        var changes = new ConcurrentQueue<LeaderboardChangedDto>();
        hub.On<LeaderboardChangedDto>(DropRoutes.LeaderboardChangedEvent, changes.Enqueue);
        Assert.True((await hub.StartAsync()).IsSuccess);
        // StartAsync 는 서버가 접속을 기록하기 전에 끝날 수 있다
        Assert.True(await WaitAsync(async () => (await neo.Presence.GetOnlineCountAsync()).Value.Count == 1), "접속자 수");

        // 새 판 — 시드 · 판 크기
        var game = await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null);
        Assert.True(game.IsSuccess);
        Assert.Equal((DropEngine.Width, DropEngine.Height, DropEngine.RulesVersion), (game.Value.Width, game.Value.Height, game.Value.RulesVersion));
        var play = Fixtures.Single(f => f.Name == "bot 60 pieces");
        await host.SetSeedAsync(game.Value.GameId, play.Seed);
        var path = ResultPath(game.Value.GameId);

        // 멱등 키 없이는 받지 않는다
        Assert.Equal(400, (await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score, play.Lines))).Status);

        // 너무 빨리 끝낸 판 (조각 60개를 1초에) → 거절
        host.Clock.Now = host.Clock.Now.AddSeconds(1);
        Assert.Equal(DropRoutes.TooFast, (await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score, play.Lines), NewKey())).Error!.Code);
        host.Clock.Now = host.Clock.Now.AddMinutes(5);

        // 점수를 부풀리면 거절 · 둘 수 없는 기록도 거절
        var cheat = await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score + 1000, play.Lines), NewKey());
        Assert.Equal((400, DropRoutes.ScoreMismatch), (cheat.Status, cheat.Error!.Code));
        Assert.Equal((play.Score, play.Lines), (cheat.Error.Extensions["score"].GetInt64(), cheat.Error.Extensions["lines"].GetInt32()));   // 서버가 계산한 값
        Assert.Equal(DropRoutes.InvalidActions, (await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest("LRX", 0, 0), NewKey())).Error!.Code);

        // 맞는 기록 → 서버가 계산한 점수 · 보상 · 순위
        var key = NewKey();
        var result = await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score, play.Lines), key);
        var reward = DropRulesTests.Rules.RewardFor(play.Score, play.Lines);
        Assert.Equal(new DropResultDto(game.Value.GameId, play.Score, play.Lines, play.Pieces, reward, reward, play.Score, true, 1, 1), result.Value);

        // 같은 키로 다시 보내면 같은 응답 (보상은 한 번), 다른 키면 이미 제출
        Assert.Equal(result.Value, (await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score, play.Lines), key)).Value);
        var again = await neo.PostAsync<DropResultRequest, DropResultDto>(path, new DropResultRequest(play.Actions, play.Score, play.Lines), NewKey());
        Assert.Equal((409, DropRoutes.AlreadySubmitted), (again.Status, again.Error!.Code));
        Assert.Equal(reward, (await neo.Economy.GetWalletAsync()).Value.Currencies.Single(c => c.Code == DropRoutes.Coin).Amount);
        Assert.True(await WaitAsync(() => changes.Any(c => c.UserId == me.Id && c.Score == play.Score)));

        // 낮은 점수의 판은 최고 기록을 바꾸지 않는다
        var (_, low) = await PlayAsync(host, neo, Fixtures.Single(f => f.Name == "hard drops until over"));
        Assert.Equal((play.Score, false, 1), (low.Value.Best, low.Value.NewBest, low.Value.Rank));

        var board = (await neo.GetAsync<LeaderboardDto>(DropRoutes.Leaderboard + "?period=all")).Value;
        Assert.Equal(new LeaderboardEntryDto(1, me.Id, board.Entries[0].Name, play.Score), board.Entries.Single());
        Assert.Equal(1, board.Me!.Rank);

        // 다른 플레이어가 더 높은 점수 → 1위가 바뀌고 알림, 내 순위는 2위
        using var other = host.NewClient();
        Assert.True((await other.Auth.LoginAsGuestAsync()).IsSuccess);
        var otherId = (await other.Auth.MeAsync()).Value.Id;
        var (_, top) = await PlayAsync(host, other, Fixtures.Single(f => f.Name == "bot 150 pieces"));
        Assert.Equal((1, 1), (top.Value.Rank, top.Value.DailyRank));
        Assert.True(await WaitAsync(() => changes.Any(c => c.UserId == otherId)));

        board = (await neo.GetAsync<LeaderboardDto>(DropRoutes.Leaderboard + "?period=all&take=5")).Value;
        Assert.Equal(new[] { otherId, me.Id }, board.Entries.Select(e => e.UserId));
        Assert.Equal(new[] { 1, 2 }, board.Entries.Select(e => e.Rank));
        Assert.Equal(2, board.Me!.Rank);

        // 다음 날: 일간 순위표는 비고, 오늘 한 판을 둔 사람만
        host.Clock.Now = host.Clock.Now.AddDays(1);
        Assert.Empty((await neo.GetAsync<LeaderboardDto>(DropRoutes.Leaderboard + "?period=daily")).Value.Entries);
        var (_, today) = await PlayAsync(host, neo, Fixtures.Single(f => f.Name == "hard drops until over"));
        Assert.Equal((2, 1), (today.Value.Rank, today.Value.DailyRank));
        var daily = (await neo.GetAsync<LeaderboardDto>(DropRoutes.Leaderboard + "?period=daily")).Value;
        Assert.Equal((me.Id, 1), (daily.Entries.Single().UserId, daily.Me!.Rank));
        Assert.Equal(400, (await neo.GetAsync<LeaderboardDto>(DropRoutes.Leaderboard + "?period=weekly")).Status);

        // 남의 판에는 제출할 수 없다
        var mine = (await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null)).Value;
        Assert.Equal(404, (await other.PostAsync<DropResultRequest, DropResultDto>(ResultPath(mine.GameId), new DropResultRequest("H", 0, 0), NewKey())).Status);
    }

    [Fact]
    public async Task Starting_games_is_rate_limited()
    {
        await using var host = new DropHost();
        using var neo = host.NewClient();
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);

        var statuses = new List<int>();
        for (var i = 0; i < 31; i++) statuses.Add((await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null)).Status);
        Assert.All(statuses.Take(30), s => Assert.Equal(200, s));
        var limited = await neo.PostAsync<object?, DropGameDto>(DropRoutes.Games, null);
        Assert.Equal(429, limited.Status);
        Assert.NotNull(limited.Error!.RetryAfter);
    }
}
