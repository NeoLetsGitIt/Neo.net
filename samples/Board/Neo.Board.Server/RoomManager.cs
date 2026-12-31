using Neo.Board.Games;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Neo.Board.Server;

/// <summary>
/// 모든 세션을 메모리에 들고 진행한다. 바뀔 때마다 참가자에게 각자 볼 수 있는 상태를 보내고, 시간이 된 일(제한 시간 · 실시간 게임)은 세션마다 타이머 하나로 처리한다.
/// 모이는 일은 <see cref="RoomLobby"/>, 규칙은 <see cref="GameRunner"/>, 화면에 알리기는 <see cref="RoomNotifier"/> 에 있다.
/// 저장은 <see cref="RoomStorage"/> 가 바뀐 세션만 모아서 한다. 세션이 메모리에 있으므로 서버는 한 대로 돌린다.
/// </summary>
public sealed class RoomManager(RoomNotifier notify, GameRunner runner, BoardOptions options, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Room> _rooms = new(StringComparer.Ordinal);

    /// <summary>사용자 → 앉아 있는 세션. 앉을 때(<see cref="Seat"/> · <see cref="Restore"/>) 적고, 자리를 뜨거나 닫힐 때 지운다.</summary>
    private readonly ConcurrentDictionary<string, Room> _byUser = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _online = new(StringComparer.Ordinal);

    /// <summary>저장할 세션 (닫힌 세션도 — 저장소가 지운다).</summary>
    internal ConcurrentDictionary<string, Room> Dirty { get; } = new(StringComparer.Ordinal);

    /// <summary>끝난 판의 결과 (자기 화면이 따로 있는 게임만) — 저장소가 전적에 더한다.</summary>
    internal ConcurrentQueue<FinishedGame> Finished { get; } = new();

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    public IEnumerable<Room> All => _rooms.Values;

    public Room? Find(string roomId) => _rooms.GetValueOrDefault(roomId);

    /// <summary>이 사용자가 앉아 있는 세션.</summary>
    public Room? CurrentOf(string userId)
    {
        if (!_byUser.TryGetValue(userId, out var room)) return null;
        lock (room.Gate) return !room.Closed && room.SeatOf(userId) >= 0 ? room : null;
    }

    /// <summary>자리에 앉힌다. 새 세션이면 목록에도 넣는다. 다른 세션에 앉아 있지 않은 것은 <see cref="RoomLobby"/> 가 확인한다.</summary>
    internal void Seat(Room room, string userId, string name)
    {
        room.Players.Add(new RoomPlayer { UserId = userId, Name = name, Connected = _online.ContainsKey(userId), GoneAt = Now });
        _rooms.TryAdd(room.Id, room);
        _byUser[userId] = room;
    }

    private void Unseat(Room room, string userId) => _byUser.TryRemove(new KeyValuePair<string, Room>(userId, room));

    /// <param name="game">따로 있는 화면은 자기 게임만, 보드게임 화면(null)은 따로 있는 게임을 빼고 받는다.</param>
    public RoomDto? Current(string userId, string? game = null)
    {
        if (CurrentOf(userId) is not { } room || (game is null ? room.IsApart : room.GameId != game)) return null;
        lock (room.Gate) return room.SeatOf(userId) is >= 0 and var seat ? notify.View(room, seat) : null;
    }

    /// <summary>대기 · 끝난 세션이면 자리를 빼고, 게임 중이면 자리를 컴퓨터에 맡긴다. 사람이 없으면 닫는다.</summary>
    internal void Remove(Room room, int seat)
    {
        var player = room.Players[seat];
        Unseat(room, player.UserId);
        if (room.Status == RoomStatus.Playing)
        {
            player.Left = true;
            player.Connected = false;
            runner.Leave(room, seat);
        }
        else if (room.Status == RoomStatus.Finished) player.Left = true;   // 결과 화면의 자리 번호를 그대로 둔다
        else room.Players.RemoveAt(seat);

        if (room.Players.All(p => p.Left)) { Close(room, BoardText.Get("room_server.all_left")); return; }
        if (room.HostId == player.UserId) room.HostId = room.Players.First(p => !p.Left).UserId;
        Changed(room);
    }

    private void Close(Room room, string reason)
    {
        room.Closed = true;
        room.Timer?.Dispose();
        _rooms.TryRemove(room.Id, out _);
        Dirty[room.Id] = room;
        foreach (var player in room.Players.Where(p => !p.Left))
        {
            Unseat(room, player.UserId);
            notify.Closed(player.UserId, room, reason);
        }

        notify.Lobby();
    }

    // ── 게임 ────────────────────────────────────────────────────────────────

    public ActResult Act(string userId, string roomId, JsonElement action)
    {
        if (!_rooms.TryGetValue(roomId, out var room)) return new ActResult(BoardText.Get("room_server.session_none"));
        lock (room.Gate)
        {
            var seat = room.SeatOf(userId);
            if (seat < 0) return new ActResult(BoardText.Get("room_server.not_joined"));
            var error = runner.Act(room, seat, action);
            if (error is null) Changed(room);
            return new ActResult(error);
        }
    }

    private void OnTimer(Room room)
    {
        lock (room.Gate)
        {
            if (room.Closed) return;
            var now = Now;
            if (room.Players.All(p => p.Left || (!p.Connected && now - p.GoneAt >= options.Rooms.AbandonedSeconds * 1000L))) { Close(room, BoardText.Get("room_server.all_away")); return; }

            if (room.Status == RoomStatus.Waiting)
            {
                var gone = room.Players.FindIndex(p => !p.Connected && now - p.GoneAt >= options.Rooms.WaitingGraceSeconds * 1000L);
                if (gone >= 0) { Remove(room, gone); return; }
                Schedule(room);
                return;
            }

            if (room.State is not { Result: null }) { Schedule(room); return; }
            switch (runner.Tick(room))
            {
                case null: room.Timer!.Change(1000, Timeout.Infinite); break;   // 처리하지 못했다 — 잠시 뒤 다시
                case true: Changed(room); break;
                default: Schedule(room); break;
            }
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

    internal void Changed(Room room)
    {
        var wasPlaying = room.Status == RoomStatus.Playing;
        if (wasPlaying && room.State?.Result is { } result)
        {
            room.Status = RoomStatus.Finished;
            if (room.IsApart) Finished.Enqueue(new FinishedGame(room.GameId, [.. room.Players.Select(p => p.UserId)], result.Winners));
        }

        room.Seq = Math.Max(room.Seq + 1, Now);   // 서버를 다시 켜도 커지기만 한다
        notify.Room(room);
        Dirty[room.Id] = room;
        Schedule(room);
        if (!wasPlaying || room.Status == RoomStatus.Finished || room.State!.Version <= 1) notify.Lobby();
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
            due = Math.Min(due, player.GoneAt + (room.Status == RoomStatus.Waiting ? options.Rooms.WaitingGraceSeconds * 1000L
                : room.Status == RoomStatus.Playing && !room.State!.Away[i] ? options.Rooms.AwayAfterSeconds * 1000L : options.Rooms.AbandonedSeconds * 1000L));
        }

        room.Timer ??= new Timer(_ => OnTimer(room));

        // 이미 지난 일이 남아 있어도(다른 사람이 아직 접속 중인 포기 시간 등) 쉬지 않고 돌지는 않게
        room.Timer.Change(due == long.MaxValue ? Timeout.Infinite : due <= now ? (room.Status == RoomStatus.Playing ? 20 : 5000) : due - now, Timeout.Infinite);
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
                if (!player.Left) _byUser[player.UserId] = room;
            }

            room.Seq = Now;
            _rooms[room.Id] = room;
            Schedule(room);
        }
    }
}

internal sealed record FinishedGame(string Game, string[] Players, int[] Winners);
