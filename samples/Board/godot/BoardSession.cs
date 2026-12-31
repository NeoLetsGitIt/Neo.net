using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.Realtime;

namespace NeoBoard;

/// <summary>서버 접속과 상태: 게스트 로그인, 세션 목록 · 만들기 · 참여, 실시간 상태. 이벤트는 모두 메인 스레드에서 온다.</summary>
public sealed class BoardSession : IAsyncDisposable
{
    private readonly NeoClient _neo;
    private readonly NeoRealtimeConnection _hub;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _offset;
    private bool _connected;
    private string? _left; // 방금 나온 세션 — 나오기 전에 보낸 상태가 늦게 와도 그 세션으로 되돌아가지 않게 한다

    public BoardSession(Uri server, string profile)
    {
        var name = $"{profile}_{server.Host.Replace(':', '-').Trim('[', ']')}_{server.Port}"; // 계정은 서버마다 따로
        _neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = server,
            Language = "ko",
            DeviceName = "godot",
            Dispatcher = NeoGodot.MainThread,
            TokenStore = new FileTokenStore($"user://{name}_tokens.json"),
            DeviceCredentialStore = new FileDeviceCredentialStore($"user://{name}_device.json"),
            JsonTypeInfoResolvers = { BoardJsonContext.Default },
            AllowReflectionSerialization = false,
        });
        _hub = new NeoRealtimeConnection(_neo, "hubs/board", new NeoRealtimeOptions
        {
            ReconnectDelays = new[] { 0, 1, 2, 5, 5, 10, 10, 30, 30 }.Select(s => TimeSpan.FromSeconds(s)).ToArray(),
        });
        _hub.On<Room>("board.room", Receive);
        _hub.On<RoomClosed>("board.closed", closed =>
        {
            if (Room?.Id != closed.Id) return;
            SetRoom(null);
            Notice?.Invoke(closed.Reason);
        });
        _hub.On<Invite>("board.invite", invite => Invited?.Invoke(invite));
        _hub.On<System.Text.Json.JsonElement>("board.lobby", e => Ui.Run(RefreshAsync)); // 서버가 빈 객체 하나를 보낸다 — 인자 수가 맞아야 받는다
        _hub.Kicked += reason => Kicked?.Invoke();
        _hub.StateChanged += state =>
        {
            Online = state == RealtimeState.Connected;
            OnlineChanged?.Invoke();
            if (Online) _ = ResumeAsync();
        };
    }

    public string? Handle { get; private set; }

    public List<GameInfo> Games { get; private set; } = new();

    /// <summary>게임마다의 규칙 설명.</summary>
    public Dictionary<string, List<string>> Rules { get; private set; } = new();

    public List<RoomSummary> Rooms { get; private set; } = new();

    public Room? Room { get; private set; }

    public bool Online { get; private set; }

    /// <summary>서버가 받아들인 내 행동 수 (확인용).</summary>
    public int Acts { get; private set; }

    /// <summary>서버 시각 (밀리초).</summary>
    public double Now => _clock.Elapsed.TotalMilliseconds + _offset;

    /// <summary>들어가 있는 세션이 바뀌었다 (나오면 <see cref="Room"/> 이 null).</summary>
    public event Action? RoomChanged;

    public event Action? RoomsChanged;

    public event Action? OnlineChanged;

    public event Action<Invite>? Invited;

    public event Action<string>? Notice;

    public event Action? Kicked;

    /// <summary>게스트로 로그인하고 게임 목록과 아이디를 받는다. 실패하면 까닭.</summary>
    public async Task<string?> SignInAsync()
    {
        if (!await _neo.Auth.RestoreAsync())
        {
            var login = await _neo.Auth.LoginAsGuestAsync();
            if (login.IsFailure) return login.Error!.Message;
        }

        var me = await _neo.GetAsync<Profile>("api/board/me");
        if (me.IsFailure && me.Error!.IsUnauthorized)
        {
            await _neo.Auth.LoginAsGuestAsync(); // 서버가 바뀌어 옛 토큰이 안 통한다
            me = await _neo.GetAsync<Profile>("api/board/me");
        }

        if (me.IsFailure) return me.Error!.Message;
        var games = await _neo.GetAsync<List<GameInfo>>("api/board/games");
        if (games.IsFailure) return games.Error!.Message;
        var rules = await _neo.GetAsync<Dictionary<string, List<string>>>("api/board/rules");
        if (rules.IsFailure) return rules.Error!.Message;
        Rules = rules.Value;
        Handle = me.Value.Handle;
        Games = games.Value.Where(g => GameView.Has(g.Id)).ToList();
        return null;
    }

    public async Task<bool> SetHandleAsync(string handle)
    {
        var saved = await _neo.PutAsync<SetHandle, Profile>("api/board/me", new SetHandle(handle));
        if (!Ok(saved)) return false;
        Handle = saved.Value.Handle;
        return true;
    }

    public async Task<string?> ConnectAsync()
    {
        var started = await _hub.StartAsync();
        _connected = started.IsSuccess;
        return started.Error?.Message;
    }

    /// <summary>앱이 뒤에 있다 앞으로 왔다: 끊겼으면 바로 다시 잇고, 이어져 있으면 상태를 새로 받는다.</summary>
    public async Task WakeAsync()
    {
        if (!_connected) return;
        if (_hub.State == RealtimeState.Connected) await ResumeAsync();
        else if (_hub.State == RealtimeState.Disconnected) await _hub.StartAsync();
    }

    public async Task RefreshAsync()
    {
        var rooms = await _neo.GetAsync<List<RoomSummary>>("api/board/rooms");
        if (rooms.IsFailure) return;
        Rooms = rooms.Value.Where(r => GameView.Has(r.Game)).ToList();
        RoomsChanged?.Invoke();
    }

    public async Task<bool> CreateAsync(CreateRoom request) => Enter(await _neo.PostAsync<CreateRoom, Room>("api/board/rooms", request));

    public async Task<bool> JoinAsync(string id, string? password = null) =>
        Enter(await _neo.PostAsync<JoinRoom, Room>($"api/board/rooms/{id}/join", new JoinRoom(password)));

    /// <param name="command">start · again · leave · kick · invite</param>
    public async Task<bool> CommandAsync(string command, string handle = "")
    {
        if (Room is not { } room) return false;
        var result = await _neo.PostAsync($"api/board/rooms/{room.Id}/{command}", new HandleRequest(handle));
        if (result.IsFailure)
        {
            Notice?.Invoke(result.Error!.Message);
            return false;
        }

        if (command == "leave")
        {
            _left = room.Id;
            SetRoom(null);
        }

        return true;
    }

    /// <summary>행동 하나를 보낸다. 안 됐으면 까닭을 알리고 false.</summary>
    public async Task<bool> ActAsync(string type, params (string Name, JsonNode? Value)[] fields)
    {
        if (Room is not { } room) return false;
        var action = new JsonObject { ["type"] = type };
        foreach (var (name, value) in fields) action[name] = value;
        try
        {
            var result = await _hub.InvokeAsync<ActResult>("Act", room.Id, action);
            if (result.Error is not null) Notice?.Invoke(result.Error);
            if (result.Error is null) Acts++;
            return result.Error is null;
        }
        catch (Exception e)
        {
            Godot.GD.Print(Texts.Get("connect.send_failed", e.Message));
            Notice?.Invoke(Texts.Get("connect.lost"));
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _hub.DisposeAsync();
        _neo.Dispose();
    }

    private bool Enter(ApiResult<Room> result)
    {
        if (!Ok(result)) return false;
        _left = null; // 나왔던 세션에 다시 들어갈 수도 있다
        Receive(result.Value);
        return true;
    }

    private bool Ok<T>(ApiResult<T> result)
    {
        if (result.IsFailure) Notice?.Invoke(result.Error!.Message);
        return result.IsSuccess;
    }

    /// <summary>늦게 도착한 옛 상태는 버린다.</summary>
    private void Receive(Room room)
    {
        if (room.Id == _left) return;
        if (Room is not null && Room.Id == room.Id && room.Seq < Room.Seq) return;
        SetRoom(room);
    }

    private void SetRoom(Room? room)
    {
        var left = Room is not null && room is null;
        Room = room;
        RoomChanged?.Invoke();
        if (left) _ = RefreshAsync();
    }

    /// <summary>(다시) 연결된 뒤: 시계를 맞추고 하던 세션을 받아 온다.</summary>
    private async Task ResumeAsync()
    {
        try
        {
            var best = double.MaxValue;
            for (var i = 0; i < 4; i++)
            {
                var sent = _clock.Elapsed.TotalMilliseconds;
                var now = await _hub.InvokeAsync<long>("Now");
                var received = _clock.Elapsed.TotalMilliseconds;
                if (received - sent >= best) continue;
                best = received - sent;
                _offset = now + best / 2 - received;
            }

            var room = await _hub.InvokeAsync<Room?>("Resume");
            if (room is not null) Receive(room);
            else if (Room is not null) SetRoom(null);
        }
        catch (Exception e)
        {
            Godot.GD.Print(Texts.Get("connect.retrying", e.Message)); // 끊겼다 — 다시 연결되면 또 부른다
        }

        await RefreshAsync();
    }

    public static T View<T>(Play play, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => play.View.Deserialize(type)!;
}
