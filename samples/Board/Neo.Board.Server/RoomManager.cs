using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.SignalR;
using Neo.Board.Games;
using Neo.Core.Results;

namespace Neo.Board.Server;

/// <summary>
/// 모든 세션을 메모리에 들고 진행한다. 바뀔 때마다 참가자에게 각자 볼 수 있는 상태를 보내고, 시간이 된 일(제한 시간 · 실시간 게임)은 세션마다 타이머 하나로 처리한다.
/// 저장은 <see cref="RoomStorage"/> 가 바뀐 세션만 모아서 한다. 세션이 메모리에 있으므로 서버는 한 대로 돌린다.
/// </summary>
public sealed class RoomManager(IHubContext<BoardHub> hub, BoardGames games, TimeProvider clock, ILogger<RoomManager> logger)
{
    /// <summary>대기실에서 끊기고 이만큼 지나면 자리를 비운다.</summary>
    private const int WaitingGraceMs = 45_000;

    /// <summary>게임 중 끊기고 이만큼 지나면 컴퓨터가 대신 둔다 (돌아오면 다시 직접).</summary>
    private const int AwayAfterMs = 15_000;

    /// <summary>모두 끊긴 판은 이만큼 기다렸다 닫는다.</summary>
    private const int AbandonedMs = 5 * 60_000;

    private static readonly PasswordHasher<Room> Hasher = new();

    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _online = new(StringComparer.Ordinal);
    private readonly Lock _seats = new();
    private int _lobbyPending;

    /// <summary>저장할 세션 (닫힌 세션도 — 저장소가 지운다).</summary>
    internal ConcurrentDictionary<string, Room> Dirty { get; } = new(StringComparer.Ordinal);

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    private GameContext Context() => new(Now, Random.Shared);

    // ── 로비 ────────────────────────────────────────────────────────────────

    public IReadOnlyList<RoomSummaryDto> List(string userId)
    {
        var mine = CurrentOf(userId);
        return [.. _rooms.Values.OrderBy(r => r.Status == RoomStatus.Waiting ? 0 : 1).ThenByDescending(r => r.CreatedAt).Take(200).Select(r => Summary(r, userId, mine)).OfType<RoomSummaryDto>()];
    }

    private RoomSummaryDto? Summary(Room room, string userId, Room? mine)
    {
        lock (room.Gate)
        {
            if (room.Closed) return null;
            var invited = room.Invited.ContainsKey(userId);
            var reason = mine == room ? "참여 중" : mine is not null ? "다른 세션에 참여 중" : JoinError(room, userId);
            return new RoomSummaryDto(room.Id, room.GameId, games.Find(room.GameId)!.Name, room.Title, room.Mode, room.Status,
                room.Players.FirstOrDefault(p => p.UserId == room.HostId)?.Name ?? "", room.Players.Count(p => !p.Left), room.Capacity, invited, reason is null, reason);
        }
    }

    private static string? JoinError(Room room, string userId)
    {
        if (room.Closed) return "닫힌 세션입니다.";
        if (room.Status != RoomStatus.Waiting) return "이미 시작한 게임입니다.";
        if (room.Players.Count >= room.Capacity) return "자리가 없습니다.";
        return room.Mode == RoomMode.Invite && !room.Invited.ContainsKey(userId) ? "초대받은 사람만 참여할 수 있습니다." : null;
    }

    private Room? CurrentOf(string userId) => _rooms.Values.FirstOrDefault(r => { lock (r.Gate) return !r.Closed && r.SeatOf(userId) >= 0; });

    public RoomDto? Current(string userId)
    {
        if (CurrentOf(userId) is not { } room) return null;
        lock (room.Gate) return room.SeatOf(userId) is >= 0 and var seat ? View(room, seat) : null;
    }

    public Result<RoomDto> Create(string userId, string name, CreateRoomRequest request, IReadOnlyDictionary<string, string> invites)
    {
        if (games.Find(request.Game) is not { } game) return Error.Validation("없는 게임입니다.");
        if (request.Capacity < game.MinPlayers || request.Capacity > game.MaxPlayers) return Error.Validation($"{game.Name}의 인원은 {game.MinPlayers}–{game.MaxPlayers}명입니다.");
        if (request.Mode is not (RoomMode.Public or RoomMode.Password or RoomMode.Invite)) return Error.Validation("공개 방식을 고르세요.");
        if (request.Mode == RoomMode.Password && request.Password is not { Length: >= 1 and <= 50 }) return Error.Validation("비밀번호를 1–50자로 정하세요.");
        var title = request.Title?.Trim() is { Length: > 0 } t ? t[..Math.Min(30, t.Length)] : $"{name}님의 {game.Name}";

        var room = new Room
        {
            Id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6)),
            GameId = game.Id,
            Title = title,
            Mode = request.Mode,
            HostId = userId,
            Capacity = request.Capacity,
            CreatedAt = Now,
        };
        if (request.Mode == RoomMode.Password) room.PasswordHash = Hasher.HashPassword(room, request.Password!);
        if (request.Mode == RoomMode.Invite) room.Invited = invites.Where(i => i.Key != userId).ToDictionary();

        lock (_seats)
        {
            if (CurrentOf(userId) is not null) return Error.Conflict("board.already_in_room", "이미 다른 세션에 참여하고 있습니다.");
            room.Players.Add(NewPlayer(userId, name));
            _rooms[room.Id] = room;
        }

        lock (room.Gate)
        {
            Changed(room);
            foreach (var id in room.Invited.Keys) SendInvite(room, id, name);
            return Result.Success(View(room, 0));
        }
    }

    private RoomPlayer NewPlayer(string userId, string name) => new() { UserId = userId, Name = name, Connected = _online.ContainsKey(userId), GoneAt = Now };

    private void SendInvite(Room room, string userId, string from)
        => Send(userId, BoardRoutes.InviteEvent, new InviteDto(room.Id, room.Title, games.Find(room.GameId)!.Name, from));

    public Result<RoomDto> Join(string userId, string name, string roomId, string? password)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return NoRoom();

        // 비밀번호 확인은 일부러 느린 계산이라 잠금 밖에서
        if (room.Mode == RoomMode.Password && room.SeatOf(userId) < 0
            && (password is not { Length: >= 1 and <= 50 } || Hasher.VerifyHashedPassword(room, room.PasswordHash!, password) == PasswordVerificationResult.Failed))
            return Error.Conflict("board.wrong_password", "비밀번호가 맞지 않습니다.");

        lock (_seats)
        {
            var mine = CurrentOf(userId);
            if (mine is not null && mine != room) return Error.Conflict("board.already_in_room", "이미 다른 세션에 참여하고 있습니다.");
            lock (room.Gate)
            {
                if (room.SeatOf(userId) is >= 0 and var seat) return Result.Success(View(room, seat));
                if (JoinError(room, userId) is { } error) return Error.Conflict("board.cannot_join", error);
                room.Players.Add(NewPlayer(userId, name));
                Changed(room);
                return Result.Success(View(room, room.Players.Count - 1));
            }
        }
    }

    public Result Leave(string userId, string roomId) => WithRoom(roomId, userId, (room, seat) =>
    {
        Remove(room, seat);
        return null;
    });

    /// <summary>대기 · 끝난 세션이면 자리를 빼고, 게임 중이면 자리를 컴퓨터에 맡긴다. 사람이 없으면 닫는다.</summary>
    private void Remove(Room room, int seat)
    {
        var player = room.Players[seat];
        if (room.Status == RoomStatus.Playing)
        {
            player.Left = true;
            player.Connected = false;
            room.State!.Away[seat] = true;
            room.State.Say($"{player.Name} 퇴장 — 컴퓨터가 대신 둡니다.");
        }
        else if (room.Status == RoomStatus.Finished) player.Left = true;   // 결과 화면의 자리 번호를 그대로 둔다
        else room.Players.RemoveAt(seat);

        if (room.Players.All(p => p.Left)) { Close(room, "모두 나갔습니다."); return; }
        if (room.HostId == player.UserId) room.HostId = room.Players.First(p => !p.Left).UserId;
        Changed(room);
    }

    private void Close(Room room, string reason)
    {
        room.Closed = true;
        room.Timer?.Dispose();
        _rooms.TryRemove(room.Id, out _);
        Dirty[room.Id] = room;
        foreach (var player in room.Players.Where(p => !p.Left)) Send(player.UserId, BoardRoutes.ClosedEvent, new RoomClosedDto(room.Id, reason));
        LobbyChanged();
    }

    public Result Start(string userId, string roomId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", "방장만 시작할 수 있습니다.");
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", "이미 시작했습니다.");
        var min = room.Game.Info.MinPlayers;
        if (room.Players.Count < min) return Error.Conflict("board.not_enough", $"{min}명부터 시작할 수 있습니다.");
        room.State = room.Game.Start([.. room.Players.Select(p => p.Name)], Context());
        room.Status = RoomStatus.Playing;
        Changed(room);
        return null;
    });

    /// <summary>끝난 뒤 같은 사람들과 대기실로.</summary>
    public Result Again(string userId, string roomId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", "방장만 다시 열 수 있습니다.");
        if (room.Status != RoomStatus.Finished) return Error.Conflict("board.not_finished", "아직 끝나지 않았습니다.");
        room.Players.RemoveAll(p => p.Left);
        foreach (var player in room.Players.Where(p => !p.Connected)) player.GoneAt = Now;
        room.State = null;
        room.Status = RoomStatus.Waiting;
        Changed(room);
        return null;
    });

    public Result Kick(string userId, string roomId, string targetId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId || targetId == userId) return Error.Conflict("board.not_host", "방장만 내보낼 수 있습니다.");
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", "게임 중에는 내보낼 수 없습니다.");
        var seat = room.SeatOf(targetId);
        if (seat < 0) return Error.NotFound("board.no_player", "그런 사람이 없습니다.");
        room.Invited.Remove(targetId);
        Send(targetId, BoardRoutes.ClosedEvent, new RoomClosedDto(room.Id, "방장이 내보냈습니다."));
        Remove(room, seat);
        return null;
    });

    public Result Invite(string userId, string name, string roomId, string targetId, string targetName) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", "방장만 초대할 수 있습니다.");
        if (room.Mode != RoomMode.Invite) return Error.Conflict("board.not_invite", "초대 모드 세션이 아닙니다.");
        if (targetId == userId) return Error.Validation("나를 초대할 수는 없습니다.");
        room.Invited[targetId] = targetName;
        SendInvite(room, targetId, name);
        Changed(room);
        return null;
    });

    private static Error NoRoom() => Error.NotFound("board.no_room", "세션이 없습니다. 이미 닫혔을 수 있습니다.");

    private Result WithRoom(string roomId, string userId, Func<Room, int, Error?> action)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return Result.Failure(NoRoom());
        lock (room.Gate)
        {
            var seat = room.SeatOf(userId);
            if (room.Closed || seat < 0) return Result.Failure(NoRoom());
            return action(room, seat) is { } error ? Result.Failure(error) : Result.Success();
        }
    }

    // ── 게임 ────────────────────────────────────────────────────────────────

    public ActResult Act(string userId, string roomId, JsonElement action)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return new ActResult("세션이 없습니다.");
        lock (room.Gate)
        {
            var seat = room.SeatOf(userId);
            if (seat < 0) return new ActResult("참여하지 않은 세션입니다.");
            if (room.State is null || room.Status != RoomStatus.Playing) return new ActResult("진행 중인 게임이 없습니다.");
            room.State.Away[seat] = false;
            var error = Guarded(room, () => room.Game.Act(room.State, seat, new GameAction(action), Context()));
            if (error is null) Changed(room);
            return new ActResult(error);
        }
    }

    /// <summary>규칙 코드의 예상 못 한 오류로 판이 어중간해지지 않게, 직전 상태로 되돌린다.</summary>
    private string? Guarded(Room room, Func<string?> change)
    {
        var before = room.Game.Save(room.State!);
        try { return change(); }
        catch (Exception e)
        {
            logger.LogError(e, "게임 처리 오류: {Game} {Room}", room.GameId, room.Id);
            room.State = room.Game.Load(before);
            return "처리하지 못했습니다. 다시 시도하세요.";
        }
    }

    private void OnTimer(Room room)
    {
        lock (room.Gate)
        {
            if (room.Closed) return;
            var now = Now;
            if (room.Players.All(p => p.Left || (!p.Connected && now - p.GoneAt >= AbandonedMs))) { Close(room, "모두 자리를 비웠습니다."); return; }

            if (room.Status == RoomStatus.Waiting)
            {
                var gone = room.Players.FindIndex(p => !p.Connected && now - p.GoneAt >= WaitingGraceMs);
                if (gone >= 0) { Remove(room, gone); return; }
                Schedule(room);
                return;
            }

            if (room.State is not { Result: null } state) { Schedule(room); return; }
            var (version, away) = (state.Version, false);
            for (var i = 0; i < room.Players.Count; i++)
            {
                if (room.Players[i].Connected || state.Away[i] || now - room.Players[i].GoneAt < AwayAfterMs) continue;
                state.Away[i] = away = true;
                state.Say($"{room.Players[i].Name} 연결 끊김 — 돌아올 때까지 컴퓨터가 대신 둡니다.");
            }

            if (Guarded(room, () => { room.Game.Tick(state, Context()); return null; }) is not null) { room.Timer!.Change(1000, Timeout.Infinite); return; }
            if (away || room.State!.Version != version) Changed(room);
            else Schedule(room);
        }
    }

    public void SetOnline(string userId, bool online)
    {
        if (online) _online[userId] = 0;
        else _online.TryRemove(userId, out _);
        if (CurrentOf(userId) is not { } room) return;
        lock (room.Gate)
        {
            var seat = room.SeatOf(userId);
            if (seat < 0 || room.Players[seat].Connected == online) return;
            room.Players[seat].Connected = online;
            room.Players[seat].GoneAt = Now;
            if (online && room.State is { } state) state.Away[seat] = false;
            Changed(room);
        }
    }

    // ── 알림 · 타이머 (모두 room.Gate 안에서 부른다) ─────────────────────────

    private void Changed(Room room)
    {
        var wasPlaying = room.Status == RoomStatus.Playing;
        if (wasPlaying && room.State?.Result is not null) room.Status = RoomStatus.Finished;
        room.Seq = Math.Max(room.Seq + 1, Now);   // 서버를 다시 켜도 커지기만 한다
        for (var seat = 0; seat < room.Players.Count; seat++)
            if (!room.Players[seat].Left && room.Players[seat].Connected) Send(room.Players[seat].UserId, BoardRoutes.RoomEvent, View(room, seat));
        Dirty[room.Id] = room;
        Schedule(room);
        if (!wasPlaying || room.Status == RoomStatus.Finished || room.State!.Version <= 1) LobbyChanged();
    }

    private void Schedule(Room room)
    {
        if (room.Closed) return;
        var now = Now;
        var due = room.State is { Result: null } state && room.Status == RoomStatus.Playing ? room.Game.NextTick(state) ?? long.MaxValue : long.MaxValue;
        for (var i = 0; i < room.Players.Count; i++)
        {
            var player = room.Players[i];
            if (player.Connected || player.Left) continue;
            due = Math.Min(due, player.GoneAt + (room.Status == RoomStatus.Waiting ? WaitingGraceMs
                : room.Status == RoomStatus.Playing && !room.State!.Away[i] ? AwayAfterMs : AbandonedMs));
        }

        room.Timer ??= new Timer(_ => OnTimer(room));

        // 이미 지난 일이 남아 있어도(다른 사람이 아직 접속 중인 포기 시간 등) 쉬지 않고 돌지는 않게
        room.Timer.Change(due == long.MaxValue ? Timeout.Infinite : due <= now ? (room.Status == RoomStatus.Playing ? 20 : 5000) : due - now, Timeout.Infinite);
    }

    private RoomDto View(Room room, int seat) => new(
        room.Id, room.Seq, games.Find(room.GameId)!, room.Title, room.Mode, room.Status, room.Capacity, room.HostId, seat,
        [.. room.Players.Select((p, i) => new RoomPlayerDto(p.UserId, p.Name, p.Connected, room.State?.Away[i] ?? false, p.Left))],
        [.. room.Invited.Values],
        room.State is not { } s ? null : new PlayDto(room.Game.Waiting(s), s.Deadline, Now, [.. s.Log], s.Result, room.Game.View(s, seat)));

    private void Send(string userId, string method, object payload)
        => _ = hub.Clients.User(userId).SendAsync(method, payload).ContinueWith(t => logger.LogWarning(t.Exception, "알림 실패: {Method}", method), TaskContinuationOptions.OnlyOnFaulted);

    /// <summary>목록이 바뀌었다고 모두에게 — 잇따라 바뀌면 0.4초에 한 번만.</summary>
    private void LobbyChanged()
    {
        if (Interlocked.Exchange(ref _lobbyPending, 1) == 1) return;
        _ = Task.Delay(400).ContinueWith(_ =>
        {
            Volatile.Write(ref _lobbyPending, 0);
            return hub.Clients.All.SendAsync(BoardRoutes.LobbyEvent, new { });
        }, TaskScheduler.Default).Unwrap();
    }

    /// <summary>저장본에서 되살린다 — 아직 아무도 접속하지 않은 상태로.</summary>
    internal void Restore(Room room)
    {
        lock (room.Gate)
        {
            foreach (var player in room.Players)
            {
                player.Connected = _online.ContainsKey(player.UserId);
                player.GoneAt = Now;
            }

            room.Seq = Now;
            _rooms[room.Id] = room;
            Schedule(room);
        }
    }
}
