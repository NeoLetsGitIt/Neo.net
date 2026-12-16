using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading.Tasks;
using Neo.Chess.Shared;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.Realtime;
using Neo.Identity.Contracts;

namespace NeoChess;

/// <summary>백그라운드 콜백(HTTP 응답 · SignalR 수신)을 메인 스레드로 넘기는 큐 — Main._Process 가 비운다.</summary>
public sealed class MainThreadQueue : IMainThreadDispatcher
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    public void Drain(int max = 256)
    {
        for (var i = 0; i < max && _queue.TryDequeue(out var action); i++) action();
    }
}

/// <summary>
/// 한 플레이어의 접속: SDK(NeoClient · 실시간 연결)를 감싸 체스가 쓰는 동작만 내놓는다. UI(Main)와 시나리오(Scenario)가 함께 쓴다.
/// 지켜보는 대국을 기억해 두고, 연결이 끊겼다 다시 붙으면(자동 재연결) 그 대국을 다시 구독한다 — 새 연결은 그룹에 없다.
/// </summary>
public sealed class ChessSession : IAsyncDisposable
{
    private string? _watching;

    /// <param name="profile">기기 자격 파일 이름 (같으면 같은 게스트 계정).</param>
    /// <param name="tokenProfile">토큰 파일 이름 (없으면 profile) — 같은 계정의 "다른 기기"를 흉내 낼 때 다르게.</param>
    public ChessSession(Uri server, IMainThreadDispatcher? dispatcher, string profile = "player", string? tokenProfile = null)
    {
        Neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = server,
            Language = "ko",
            ClientVersion = "1.0.0",
            DeviceName = "godot-" + profile,
            Dispatcher = dispatcher,
            TokenStore = new FileTokenStore($"user://{tokenProfile ?? profile}_tokens.json"),
            DeviceCredentialStore = new FileDeviceCredentialStore($"user://{profile}_device.json"),
        });
        Hub = new NeoRealtimeConnection(Neo, ChessRoutes.Hub);
        Hub.On<ChessGameDto>(ChessRoutes.GameUpdatedEvent, game => GameUpdated?.Invoke(game));
        Hub.StateChanged += state =>
        {
            if (state == RealtimeState.Connected && _watching is { } id) _ = WatchAsync(id);   // 재연결 → 다시 구독
        };
    }

    public NeoClient Neo { get; }

    public NeoRealtimeConnection Hub { get; }

    public UserDto? User { get; private set; }

    /// <summary>구독한 대국이 바뀌었다 (상대 입장 · 수 · 끝남).</summary>
    public event Action<ChessGameDto>? GameUpdated;

    /// <summary>저장된 토큰으로 이어서, 없으면 게스트로.</summary>
    public async Task<ApiResult> SignInAsync()
    {
        if (!await Neo.Auth.RestoreAsync())
        {
            var login = await Neo.Auth.LoginAsGuestAsync();
            if (login.IsFailure) return login;
        }

        var me = await Neo.Auth.MeAsync();
        if (me.IsFailure) return me;
        User = me.Value;
        return ApiResult.Success();
    }

    public Task<ApiResult> ConnectAsync() => Hub.StartAsync();

    public Task<IReadOnlyList<ChessPlayerDto>> OnlinePlayersAsync() => Hub.InvokeAsync<IReadOnlyList<ChessPlayerDto>>(ChessRoutes.HubOnlinePlayers);

    public async Task<long?> OnlineCountAsync()
    {
        var count = await Neo.Presence.GetOnlineCountAsync();
        return count.IsSuccess ? count.Value.Count : null;
    }

    public Task<ApiResult<ChessGameDto>> CreateRoomAsync() => Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Rooms, null);

    public Task<ApiResult<ChessGameDto>> JoinAsync(string code) => Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Join(code.Trim()), null);

    public Task<ApiResult<ChessGameDto>> MatchAsync() => Neo.PostAsync<object?, ChessGameDto>(ChessRoutes.Match, null);

    /// <summary>두고 있던 대국 (앱을 다시 켰을 때). 없으면 404.</summary>
    public Task<ApiResult<ChessGameDto>> CurrentAsync() => Neo.GetAsync<ChessGameDto>(ChessRoutes.Current);

    /// <summary>대국을 구독하고 지금 상태를 받는다.</summary>
    public async Task<ChessGameDto?> WatchAsync(string gameId)
    {
        _watching = gameId;
        return await Hub.InvokeAsync<ChessGameDto?>(ChessRoutes.HubWatch, gameId);
    }

    /// <param name="ply">내가 알고 있는 지금까지의 수 개수 — 서버와 다르면 out_of_sync 와 함께 지금 상태가 온다.</param>
    public Task<ChessMoveResult> MoveAsync(string gameId, string uci, int ply) => Hub.InvokeAsync<ChessMoveResult>(ChessRoutes.HubMove, gameId, uci, ply);

    public Task<ChessMoveResult> ResignAsync(string gameId) => Hub.InvokeAsync<ChessMoveResult>(ChessRoutes.HubResign, gameId);

    public async ValueTask DisposeAsync()
    {
        await Hub.DisposeAsync();
        Neo.Dispose();
    }
}
