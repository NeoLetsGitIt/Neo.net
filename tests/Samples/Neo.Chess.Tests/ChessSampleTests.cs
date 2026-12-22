using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Neo.Chess.Shared;
using Neo.Client;
using Neo.Client.Realtime;

namespace Neo.Chess.Tests;

/// <summary>샘플 서버를 파일 SQLite(임시 파일)로 띄운다.</summary>
public sealed class ChessHost : WebApplicationFactory<Program>
{
    private readonly string _database = Path.Combine(Path.GetTempPath(), $"neo-chess-{Guid.NewGuid():N}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.UseSetting("Chess:Database", _database);

    public NeoClient NewClient(IDeviceCredentialStore devices) => new(new NeoClientOptions
    {
        BaseUrl = Server.BaseAddress,
        HttpMessageHandler = Server.CreateHandler(),
        Language = "ko",
        ClientVersion = "chess-tests/1.0",
        DeviceCredentialStore = devices,
    });

    public NeoRealtimeConnection NewHub(NeoClient client) => new(client, ChessRoutes.Hub, new NeoRealtimeOptions
    {
        Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets,
        ConfigureHttpConnection = http => http.WebSocketFactory = async (context, ct) =>
        {
            var token = await client.Auth.GetAccessTokenAsync(ct);
            var uri = new UriBuilder(context.Uri) { Query = new UriBuilder(context.Uri).Query.TrimStart('?') + "&access_token=" + Uri.EscapeDataString(token!) };
            return await Server.CreateWebSocketClient().ConnectAsync(uri.Uri, ct);
        },
    });

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        foreach (var file in new[] { _database, _database + "-wal", _database + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    public static IDeviceCredentialStore NewDevice() => new MemoryDevices();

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

/// <summary>한 플레이어: 클라이언트 · 허브 · 받은 대국 알림.</summary>
public sealed class Player : IAsyncDisposable
{
    private Player(NeoClient neo, NeoRealtimeConnection hub, string id)
    {
        Neo = neo;
        Hub = hub;
        Id = id;
        hub.On<ChessGameDto>(ChessRoutes.GameUpdatedEvent, Updates.Enqueue);
        hub.Kicked += reason => KickedReason = reason;
    }

    public NeoClient Neo { get; }
    public NeoRealtimeConnection Hub { get; }
    public string Id { get; }
    public ConcurrentQueue<ChessGameDto> Updates { get; } = new();
    public string? KickedReason { get; private set; }

    public static async Task<Player> SignInAsync(ChessHost host, IDeviceCredentialStore device)
    {
        var neo = host.NewClient(device);
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);
        var me = (await neo.Auth.MeAsync()).Value;
        var hub = host.NewHub(neo);
        var player = new Player(neo, hub, me.Id);
        Assert.True((await hub.StartAsync()).IsSuccess);
        await hub.InvokeAsync<List<ChessPlayerDto>>(ChessRoutes.HubOnlinePlayers);   // StartAsync 는 서버가 접속을 기록하기 전에 끝날 수 있다 — 첫 호출의 답은 기록한 뒤에 온다
        return player;
    }

    public Task<ChessGameDto?> WatchAsync(string gameId) => Hub.InvokeAsync<ChessGameDto?>(ChessRoutes.HubWatch, gameId);

    public Task<ChessMoveResult> MoveAsync(string gameId, string uci, int ply) => Hub.InvokeAsync<ChessMoveResult>(ChessRoutes.HubMove, gameId, uci, ply);

    public async ValueTask DisposeAsync()
    {
        await Hub.DisposeAsync();
        Neo.Dispose();
    }
}

public class ChessSampleTests
{
    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        return condition();
    }

    [Fact]
    public async Task Two_players_meet_in_a_room_play_to_mate_and_the_game_survives_a_reconnect()
    {
        await using var host = new ChessHost();
        var whiteDevice = ChessHost.NewDevice();
        await using var white = await Player.SignInAsync(host, whiteDevice);
        await using var black = await Player.SignInAsync(host, ChessHost.NewDevice());

        // 접속자 목록 (이름 포함) · 수
        var online = await white.Hub.InvokeAsync<List<ChessPlayerDto>>(ChessRoutes.HubOnlinePlayers);
        Assert.Equal(new[] { white.Id, black.Id }.Order(StringComparer.Ordinal), online.Select(p => p.UserId));
        Assert.Equal(2, (await white.Neo.Presence.GetOnlineCountAsync()).Value.Count);

        // 방 만들기 → 코드로 들어가기 → 기다리던 쪽에 시작 알림
        var room = (await white.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Rooms, null)).Value;
        Assert.Equal((ChessStatus.Waiting, white.Id, (string?)null), (room.Status, room.WhiteId, room.BlackId));
        Assert.NotNull(room.Code);
        Assert.Equal(ChessRoutes.AlreadyPlaying, (await white.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Rooms, null)).Error!.Code);
        Assert.Equal(ChessStatus.Waiting, (await white.WatchAsync(room.Id))!.Status);
        Assert.Equal(ChessRoutes.OwnRoom, (await white.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Join(room.Code!), null)).Error!.Code);
        Assert.Equal(404, (await black.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Join("ZZZZZZ"), null)).Status);

        var joined = (await black.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Join(room.Code!.ToLowerInvariant()), null)).Value;
        Assert.Equal((ChessStatus.Playing, black.Id), (joined.Status, joined.BlackId));
        Assert.True(await WaitAsync(() => white.Updates.Any(u => u.Status == ChessStatus.Playing)));
        Assert.NotNull(await black.WatchAsync(room.Id));

        // 차례 · 합법성 · 수 번호 검사 — 거절은 지금 상태를 함께 돌려준다
        Assert.Equal(ChessRoutes.NotYourTurn, (await black.MoveAsync(room.Id, "e7e5", 0)).Error);
        Assert.Equal(ChessRoutes.IllegalMove, (await white.MoveAsync(room.Id, "e2e5", 0)).Error);
        var stale = await white.MoveAsync(room.Id, "f2f3", 3);
        Assert.Equal((ChessRoutes.OutOfSync, 0), (stale.Error, stale.Game!.Moves.Count));

        // 수 동기화: 두 사람 모두 같은 알림을 받는다
        var first = await white.MoveAsync(room.Id, "f2f3", 0);
        Assert.True(first.Accepted);
        Assert.True(await WaitAsync(() => black.Updates.Any(u => u.Moves.SequenceEqual(new[] { "f2f3" }))));
        Assert.True((await black.MoveAsync(room.Id, "e7e5", 1)).Accepted);

        // 백이 앱을 껐다 켠다: 같은 기기 → 같은 계정, 두던 대국을 찾아 이어 둔다. 앞 연결은 kick
        await using var whiteAgain = await Player.SignInAsync(host, whiteDevice);
        Assert.Equal(white.Id, whiteAgain.Id);
        Assert.True(await WaitAsync(() => white.KickedReason is not null));
        Assert.Equal("duplicate", white.KickedReason);
        var current = (await whiteAgain.Neo.GetAsync<ChessGameDto>(ChessRoutes.Current)).Value;
        Assert.Equal((room.Id, "f2f3 e7e5"), (current.Id, string.Join(" ", current.Moves)));
        Assert.True(current.WhiteToMove);
        Assert.Equal(current.Fen, ChessGameReplay.Replay(current.Moves)!.ToFen());   // 수 목록으로 다시 둔 국면 = 서버 국면
        Assert.NotNull(await whiteAgain.WatchAsync(room.Id));
        Assert.True((await whiteAgain.MoveAsync(room.Id, "g2g4", 2)).Accepted);

        // 바보 메이트: 흑의 체크메이트 승 — 끝난 대국에는 더 둘 수 없다
        var mate = await black.MoveAsync(room.Id, "d8h4", 3);
        Assert.True(mate.Accepted);
        Assert.Equal((ChessStatus.Finished, "0-1", ChessEndReason.Checkmate, true), (mate.Game!.Status, mate.Game.Result, mate.Game.Reason, mate.Game.Check));
        Assert.True(await WaitAsync(() => whiteAgain.Updates.Any(u => u.Reason == ChessEndReason.Checkmate)));
        Assert.Equal(ChessRoutes.GameOver, (await whiteAgain.MoveAsync(room.Id, "a2a3", 4)).Error);
        Assert.Equal(404, (await whiteAgain.Neo.GetAsync<ChessGameDto>(ChessRoutes.Current)).Status);

        // 남의 대국은 구독 · 조회할 수 없다
        await using var stranger = await Player.SignInAsync(host, ChessHost.NewDevice());
        Assert.Null(await stranger.WatchAsync(room.Id));
        Assert.Equal(404, (await stranger.Neo.GetAsync<ChessGameDto>(ChessRoutes.Game(room.Id))).Status);
        Assert.Equal(ChessRoutes.NotYourGame, (await stranger.MoveAsync(room.Id, "a2a3", 4)).Error);
    }

    [Fact]
    public async Task Quick_match_pairs_two_players_and_resign_ends_the_game()
    {
        await using var host = new ChessHost();
        await using var a = await Player.SignInAsync(host, ChessHost.NewDevice());
        await using var b = await Player.SignInAsync(host, ChessHost.NewDevice());

        var waiting = (await a.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Match, null)).Value;
        Assert.Equal((ChessStatus.Waiting, (string?)null), (waiting.Status, waiting.Code));
        Assert.Equal(waiting.Id, (await a.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Match, null)).Value.Id);   // 다시 눌러도 같은 방
        await a.WatchAsync(waiting.Id);

        var paired = (await b.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Match, null)).Value;
        Assert.Equal((waiting.Id, ChessStatus.Playing, a.Id, b.Id), (paired.Id, paired.Status, paired.WhiteId, paired.BlackId));
        Assert.True(await WaitAsync(() => a.Updates.Any(u => u.Status == ChessStatus.Playing)));

        await b.WatchAsync(waiting.Id);
        var resigned = await b.Hub.InvokeAsync<ChessMoveResult>(ChessRoutes.HubResign, waiting.Id);
        Assert.Equal(("1-0", ChessEndReason.Resign), (resigned.Game!.Result, resigned.Game.Reason));
        Assert.True(await WaitAsync(() => a.Updates.Any(u => u.Reason == ChessEndReason.Resign)));

        // 끝났으니 새 대전을 찾을 수 있다
        Assert.Equal(ChessStatus.Waiting, (await a.Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Match, null)).Value.Status);
    }
}
