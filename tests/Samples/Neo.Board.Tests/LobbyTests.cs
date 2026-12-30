using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Neo.Board.Games;
using Neo.Board.Server;
using Neo.Client;
using Neo.Client.Realtime;

namespace Neo.Board.Tests;

/// <summary>샘플 서버를 임시 파일 SQLite 로 띄운다. 같은 파일로 다시 띄우면 서버 재시작.</summary>
public sealed class BoardHost(string? database = null) : WebApplicationFactory<Program>
{
    /// <summary>서버를 띄우는 테스트의 묶음 (<see cref="ServerTests"/>).</summary>
    public const string Collection = "server";

    public string Database { get; } = database ?? Path.Combine(Path.GetTempPath(), $"neo-board-{Guid.NewGuid():N}.db");
    public bool KeepDatabase { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Board:Database", Database);
        builder.UseSetting("Board:Names:color-cards", "바꾼 이름");
        builder.UseSetting("Board:Turns:dice-casino", "33");
        builder.UseSetting("Neo:Web:RateLimit:Policies:app-login:PermitLimit", "1000");
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (KeepDatabase) return;
        foreach (var file in new[] { Database, Database + "-wal", Database + "-shm" })
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }
}

public sealed class Device : IDeviceCredentialStore
{
    private DeviceCredential? _credential;
    public Task<DeviceCredential?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_credential);
    public Task SaveAsync(DeviceCredential credential, CancellationToken cancellationToken = default) { _credential = credential; return Task.CompletedTask; }
    public Task ClearAsync(CancellationToken cancellationToken = default) { _credential = null; return Task.CompletedTask; }
}

public sealed class Guest : IAsyncDisposable
{
    public required NeoClient Neo { get; init; }
    public required NeoRealtimeConnection Hub { get; init; }
    public required string Handle { get; init; }
    public ConcurrentQueue<JsonElement> Rooms { get; } = new();
    public ConcurrentQueue<RoomClosedDto> Closed { get; } = new();
    public ConcurrentQueue<InviteDto> Invites { get; } = new();

    public static async Task<Guest> JoinAsync(BoardHost host, string handle, Device? device = null)
    {
        var neo = new NeoClient(new NeoClientOptions { BaseUrl = host.Server.BaseAddress, HttpMessageHandler = host.Server.CreateHandler(), Language = "ko", DeviceCredentialStore = device ?? new Device() });
        Assert.True((await neo.Auth.LoginAsGuestAsync()).IsSuccess);
        Assert.True((await neo.PutAsync<SetHandleRequest, ProfileDto>(BoardRoutes.Me, new SetHandleRequest(handle))).IsSuccess);
        var hub = new NeoRealtimeConnection(neo, BoardRoutes.Hub, new NeoRealtimeOptions
        {
            Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets,
            ConfigureHttpConnection = http => http.WebSocketFactory = async (context, ct) =>
            {
                var token = await neo.Auth.GetAccessTokenAsync(ct);
                var uri = new UriBuilder(context.Uri) { Query = new UriBuilder(context.Uri).Query.TrimStart('?') + "&access_token=" + Uri.EscapeDataString(token!) };
                return await host.Server.CreateWebSocketClient().ConnectAsync(uri.Uri, ct);
            },
        });
        var guest = new Guest { Neo = neo, Hub = hub, Handle = handle };
        hub.On<JsonElement>(BoardRoutes.RoomEvent, guest.Rooms.Enqueue);
        hub.On<RoomClosedDto>(BoardRoutes.ClosedEvent, guest.Closed.Enqueue);
        hub.On<InviteDto>(BoardRoutes.InviteEvent, guest.Invites.Enqueue);
        Assert.True((await hub.StartAsync()).IsSuccess);
        await hub.InvokeAsync<long>(BoardRoutes.HubNow);
        return guest;
    }

    public Task<ApiResult<JsonElement>> CreateAsync(string game, string mode, int capacity, string? password = null, params string[] invites)
        => Neo.PostAsync<CreateRoomRequest, JsonElement>(BoardRoutes.Rooms, new CreateRoomRequest(game, null, mode, capacity, password, invites));

    public Task<ApiResult<JsonElement>> EnterAsync(string id, string? password = null)
        => Neo.PostAsync<JoinRoomRequest, JsonElement>(BoardRoutes.Room(id, "join"), new JoinRoomRequest(password));

    public Task<ApiResult> PostAsync(string id, string action) => Neo.PostAsync(BoardRoutes.Room(id, action), new { });

    public async Task<RoomSummaryDto> SeeAsync(string id) => (await Neo.GetAsync<List<RoomSummaryDto>>(BoardRoutes.Rooms)).Value.Single(r => r.Id == id);

    public Task<ActResult> ActAsync(string id, object action) => Hub.InvokeAsync<ActResult>(BoardRoutes.HubAct, id, action);

    public async ValueTask DisposeAsync()
    {
        await Hub.DisposeAsync();
        Neo.Dispose();
    }
}

/// <summary>규칙 테스트가 끝난 뒤 따로 돈다 — 규칙 테스트가 CPU 를 다 쓰는 동안 뜬 서버는 첫 로그인이 제한 시간(100초)을 넘기기도 한다.</summary>
[CollectionDefinition(BoardHost.Collection, DisableParallelization = true)]
public sealed class ServerTests;

[Collection(BoardHost.Collection)]
public class LobbyTests
{
    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(50);
        return condition();
    }

    private static string Id(ApiResult<JsonElement> room) => room.Value.GetProperty("id").GetString()!;

    [Fact]
    public async Task Public_password_and_invite_sessions_let_in_only_who_qualifies()
    {
        await using var host = new BoardHost();
        await using var a = await Guest.JoinAsync(host, "가람");
        await using var b = await Guest.JoinAsync(host, "나래");
        await using var c = await Guest.JoinAsync(host, "다솜");

        // 아이디: 겹칠 수 없고 형식이 있다
        Assert.Equal("board.handle_taken", (await c.Neo.PutAsync<SetHandleRequest, ProfileDto>(BoardRoutes.Me, new SetHandleRequest("가람"))).Error!.Code);
        Assert.False((await c.Neo.PutAsync<SetHandleRequest, ProfileDto>(BoardRoutes.Me, new SetHandleRequest("x"))).IsSuccess);

        // 게임 목록과 설정으로 바꾼 이름
        var games = (await a.Neo.GetAsync<List<GameInfo>>(BoardRoutes.Games)).Value;
        Assert.Equal(GameCatalog.All.Count, games.Count);
        Assert.Equal("바꾼 이름", games.Single(g => g.Id == "color-cards").Name);

        // 인원은 게임의 최소–최대 안에서만
        Assert.False((await a.CreateAsync("tile-rummy", RoomMode.Public, 5)).IsSuccess);
        Assert.False((await a.CreateAsync("tile-rummy", RoomMode.Public, 1)).IsSuccess);
        Assert.False((await a.CreateAsync("nothing", RoomMode.Public, 2)).IsSuccess);

        // 공개: 정원까지 아무나
        var room = Id(await a.CreateAsync("tile-rummy", RoomMode.Public, 2));
        Assert.Equal("board.already_in_room", (await a.CreateAsync("tile-rummy", RoomMode.Public, 2)).Error!.Code);
        Assert.Equal("board.not_enough", (await a.PostAsync(room, "start")).Error!.Code);
        Assert.True((await b.SeeAsync(room)).CanJoin);
        Assert.True((await b.EnterAsync(room)).IsSuccess);
        Assert.Equal("자리가 없습니다.", (await c.SeeAsync(room)).Reason);
        Assert.Equal("board.cannot_join", (await c.EnterAsync(room)).Error!.Code);
        Assert.True(await WaitAsync(() => a.Rooms.Any(r => r.GetProperty("players").GetArrayLength() == 2)));

        // 방장이 나가면 다음 사람이 방장, 모두 나가면 닫힌다
        Assert.True((await a.PostAsync(room, "leave")).IsSuccess);
        Assert.Equal("나래", (await c.SeeAsync(room)).Host);
        Assert.True((await b.PostAsync(room, "leave")).IsSuccess);
        Assert.DoesNotContain((await c.Neo.GetAsync<List<RoomSummaryDto>>(BoardRoutes.Rooms)).Value, r => r.Id == room);

        // 비밀번호
        Assert.False((await a.CreateAsync("dice-casino", RoomMode.Password, 3)).IsSuccess);
        room = Id(await a.CreateAsync("dice-casino", RoomMode.Password, 3, "열려라"));
        Assert.Equal("board.wrong_password", (await b.EnterAsync(room)).Error!.Code);
        Assert.Equal("board.wrong_password", (await b.EnterAsync(room, "닫혀라")).Error!.Code);
        Assert.True((await b.EnterAsync(room, "열려라")).IsSuccess);
        await a.PostAsync(room, "leave");
        await b.PostAsync(room, "leave");

        // 초대: 초대받은 아이디만, 나중에 더 부를 수도, 내보낼 수도
        Assert.Equal("board.no_user", (await a.CreateAsync("dice-casino", RoomMode.Invite, 3, null, "없는사람")).Error!.Code);
        room = Id(await a.CreateAsync("dice-casino", RoomMode.Invite, 3, null, "나래"));
        Assert.True(await WaitAsync(() => b.Invites.Any(i => i.Id == room && i.From == "가람")));
        Assert.True((await b.EnterAsync(room)).IsSuccess);
        Assert.False((await c.SeeAsync(room)).CanJoin);
        Assert.Equal("board.cannot_join", (await c.EnterAsync(room)).Error!.Code);
        Assert.Equal("board.not_host", (await b.Neo.PostAsync(BoardRoutes.Room(room, "invite"), new HandleRequest("다솜"))).Error!.Code);
        Assert.True((await a.Neo.PostAsync(BoardRoutes.Room(room, "invite"), new HandleRequest("다솜"))).IsSuccess);
        Assert.True((await c.EnterAsync(room)).IsSuccess);
        Assert.True((await a.Neo.PostAsync(BoardRoutes.Room(room, "kick"), new HandleRequest("나래"))).IsSuccess);
        Assert.True(await WaitAsync(() => b.Closed.Any(x => x.Id == room)));
        Assert.False((await b.EnterAsync(room)).IsSuccess);
    }

    [Fact]
    public void Wrong_time_settings_are_reported_at_startup()
    {
        Assert.Null(new BoardOptions { Turns = { ["tile-rummy"] = 90 } }.Problem());
        Assert.Contains("no-such-game", new BoardOptions { Turns = { ["no-such-game"] = 90 } }.Problem());
        Assert.NotNull(new BoardOptions { Turns = { ["tile-rummy"] = 0 } }.Problem());
        Assert.NotNull(new BoardOptions { Rooms = { AwayAfterSeconds = 0 } }.Problem());
    }

    [Fact]
    public async Task Game_runs_over_the_hub_survives_reconnect_and_server_restart()
    {
        var host = new BoardHost { KeepDatabase = true };
        var device = new Device();
        var a = await Guest.JoinAsync(host, "가람", device);
        var b = await Guest.JoinAsync(host, "나래");
        var room = Id(await a.CreateAsync("dice-casino", RoomMode.Public, 2));
        Assert.True((await b.EnterAsync(room)).IsSuccess);
        Assert.Equal("board.not_host", (await b.PostAsync(room, "start")).Error!.Code);
        Assert.True((await a.PostAsync(room, "start")).IsSuccess);
        Assert.True(await WaitAsync(() => b.Rooms.Any(r => r.GetProperty("status").GetString() == RoomStatus.Playing)));

        // 제한 시간은 설정(Board:Turns)에 적은 33초
        var play = b.Rooms.Last().GetProperty("play");
        Assert.InRange(play.GetProperty("deadline").GetInt64() - play.GetProperty("now").GetInt64(), 30_000, 33_000);

        // 차례인 사람만 굴릴 수 있고 모두에게 보인다
        var turn = b.Rooms.Last().GetProperty("play").GetProperty("view").GetProperty("turn").GetInt32();
        var (mover, other) = turn == 0 ? (a, b) : (b, a);
        Assert.NotNull((await other.ActAsync(room, new { type = "roll" })).Error);
        Assert.Null((await mover.ActAsync(room, new { type = "roll" })).Error);
        Assert.True(await WaitAsync(() => other.Rooms.Last().GetProperty("play").GetProperty("view").GetProperty("rolled").ValueKind == JsonValueKind.Array));

        // 같은 기기로 다시 접속 → 같은 세션
        await using (var again = await Guest.JoinAsync(host, "가람", device))
        {
            var current = await again.Hub.InvokeAsync<JsonElement>("Resume");
            Assert.Equal(room, current.GetProperty("id").GetString());
            Assert.Equal(0, current.GetProperty("you").GetInt32());
        }

        await a.DisposeAsync();
        await b.DisposeAsync();
        await host.DisposeAsync();

        // 서버를 다시 켜도 굴린 주사위까지 그대로
        await using var restarted = new BoardHost(host.Database);
        await using var back = await Guest.JoinAsync(restarted, "가람", device);
        var resumed = (await back.Neo.GetAsync<JsonElement>(BoardRoutes.Current)).Value;
        Assert.Equal(room, resumed.GetProperty("id").GetString());
        Assert.Equal(8, resumed.GetProperty("play").GetProperty("view").GetProperty("rolled").GetArrayLength());
    }

    [Fact]
    public async Task Leaving_mid_game_hands_the_seat_to_the_computer_and_the_host_can_reopen()
    {
        await using var host = new BoardHost();
        await using var a = await Guest.JoinAsync(host, "가람");
        await using var b = await Guest.JoinAsync(host, "나래");
        await using var c = await Guest.JoinAsync(host, "다솜");
        var room = Id(await a.CreateAsync("bug-chase", RoomMode.Public, 3));
        await b.EnterAsync(room);
        await c.EnterAsync(room);
        await a.PostAsync(room, "start");
        Assert.True((await b.PostAsync(room, "leave")).IsSuccess);
        Assert.True((await b.CreateAsync("bug-chase", RoomMode.Public, 2)).IsSuccess);   // 나간 사람은 바로 다른 세션으로

        // 실시간 게임은 아무도 누르지 않아도 움직임이 온다
        Assert.True(await WaitAsync(() => a.Rooms.Count(r => r.GetProperty("status").GetString() == RoomStatus.Playing) > 3));
        var last = a.Rooms.Last();
        Assert.True(last.GetProperty("players")[1].GetProperty("left").GetBoolean());
        Assert.Equal(3, last.GetProperty("play").GetProperty("view").GetProperty("caught").GetArrayLength());
        Assert.Equal("board.not_finished", (await a.PostAsync(room, "again")).Error!.Code);
    }
}
