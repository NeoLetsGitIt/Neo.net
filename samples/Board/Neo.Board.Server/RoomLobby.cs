using Neo.Board.Games;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Neo.Core.Results;

namespace Neo.Board.Server;

/// <summary>세션을 열고 모이는 일: 목록 · 만들기 · 참여 · 나가기 · 시작 · 다시 하기 · 내보내기 · 초대. 진행 중인 세션은 <see cref="RoomManager"/> 가 들고 있다.</summary>
public sealed class RoomLobby(RoomManager rooms, RoomNotifier notify, GameRunner runner, BoardGames games, TimeProvider clock)
{
    private static readonly PasswordHasher<Room> Hasher = new();

    /// <summary>한 사람이 두 세션에 앉지 않게 — 앉는 일은 한 줄로 선다. (잠금 순서는 언제나 이것 → room.Gate)</summary>
    private readonly Lock _seats = new();

    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    /// <param name="game">이 게임만. 비우면 보드게임 모두 (자기 화면이 따로 있는 게임은 빼고).</param>
    public IReadOnlyList<RoomSummaryDto> List(string userId, string? game = null)
    {
        var mine = rooms.CurrentOf(userId);
        if (mine is not null && IsOpenKitchen(mine)) mine = null;
        return [.. rooms.All.Where(r => game is null ? !r.IsApart : r.GameId == game).OrderBy(r => r.Status == RoomStatus.Waiting ? 0 : 1).ThenByDescending(r => r.CreatedAt).Take(200).Select(r => Summary(r, userId, mine)).OfType<RoomSummaryDto>()];
    }

    /// <summary>난입을 기다리며 혼자 있는 세션 — 다른 사람에게 난입하면 저절로 닫는다.</summary>
    private static bool IsOpenKitchen(Room room) => room.IsApart && room.Status == RoomStatus.Waiting && room.Players.Count == 1;

    private RoomSummaryDto? Summary(Room room, string userId, Room? mine)
    {
        lock (room.Gate)
        {
            // 따로 있는 게임의 목록에는 지금 난입할 수 있거나 겨루고 있는 사람만
            if (room.Closed || (room.IsApart && (room.Status == RoomStatus.Finished || !room.Players.Any(p => p.Connected)))) return null;
            var invited = room.Invited.ContainsKey(userId);
            var reason = mine == room ? BoardText.Get("room_server.joined") : mine is not null ? BoardText.Get("room_server.joined_elsewhere") : JoinError(room, userId);
            return new RoomSummaryDto(room.Id, room.GameId, games.Find(room.GameId)!.Name, room.Title, room.Mode, room.Status,
                room.Players.FirstOrDefault(p => p.UserId == room.HostId)?.Name ?? "", room.Players.Count(p => !p.Left), room.Capacity, invited, reason is null, reason);
        }
    }

    private static string? JoinError(Room room, string userId)
    {
        if (room.Closed) return BoardText.Get("room_server.closed");
        if (room.Status != RoomStatus.Waiting) return BoardText.Get("room_server.already_started");
        if (room.Players.Count >= room.Capacity) return BoardText.Get("room_server.full");
        if (room.IsApart && !room.Players.Any(p => p.Connected)) return BoardText.Get("room_server.opponent_away");
        return room.Mode == RoomMode.Invite && !room.Invited.ContainsKey(userId) ? BoardText.Get("room_server.invited_only") : null;
    }

    public Result<RoomDto> Create(string userId, string name, CreateRoomRequest request, IReadOnlyDictionary<string, string> invites)
    {
        if (games.Find(request.Game) is not { } game) return Error.Validation(BoardText.Get("room_server.game_unknown"));
        if (request.Capacity < game.MinPlayers || request.Capacity > game.MaxPlayers) return Error.Validation(BoardText.Get("room_server.players_range", game.Name, game.MinPlayers, game.MaxPlayers));
        if (request.Mode is not (RoomMode.Public or RoomMode.Password or RoomMode.Invite)) return Error.Validation(BoardText.Get("room_server.choose_mode"));
        if (request.Mode == RoomMode.Password && request.Password is not { Length: >= 1 and <= 50 }) return Error.Validation(BoardText.Get("room_server.password_length"));
        var title = request.Title?.Trim() is { Length: > 0 } t ? t[..Math.Min(30, t.Length)] : BoardText.Get("room_server.default_title", name, game.Name);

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
            if (rooms.CurrentOf(userId) is not null) return Error.Conflict("board.already_in_room", BoardText.Get("room_server.already_joined"));
            rooms.Seat(room, userId, name);
        }

        lock (room.Gate)
        {
            rooms.Changed(room);
            foreach (var id in room.Invited.Keys) notify.Invite(room, id, name);
            return Result.Success(notify.View(room, 0));
        }
    }

    public Result<RoomDto> Join(string userId, string name, string roomId, string? password)
    {
        if (rooms.Find(roomId) is not { } room) return NoRoom();

        // 비밀번호 확인은 일부러 느린 계산이라 잠금 밖에서
        if (room.Mode == RoomMode.Password && room.SeatOf(userId) < 0
            && (password is not { Length: >= 1 and <= 50 } || Hasher.VerifyHashedPassword(room, room.PasswordHash!, password) == PasswordVerificationResult.Failed))
            return Error.Conflict("board.wrong_password", BoardText.Get("room_server.wrong_password"));

        lock (_seats)
        {
            var mine = rooms.CurrentOf(userId);
            if (mine is not null && mine != room && !IsOpenKitchen(mine)) return Error.Conflict("board.already_in_room", BoardText.Get("room_server.already_joined"));
            lock (room.Gate)
            {
                if (room.SeatOf(userId) is >= 0 and var seat) return Result.Success(notify.View(room, seat));
                if (JoinError(room, userId) is { } error) return Error.Conflict("board.cannot_join", error);

                // 두 세션의 잠금을 함께 쥐는 곳은 여기뿐이고 _seats 안이라 서로 기다리지 않는다
                if (mine is not null) lock (mine.Gate) rooms.Remove(mine, mine.SeatOf(userId));
                rooms.Seat(room, userId, name);
                if (room.IsApart && room.Players.Count == room.Capacity) runner.Start(room);
                rooms.Changed(room);
                return Result.Success(notify.View(room, room.Players.Count - 1));
            }
        }
    }

    public Result Leave(string userId, string roomId) => WithRoom(roomId, userId, (room, seat) =>
    {
        rooms.Remove(room, seat);
        return null;
    });

    public Result Start(string userId, string roomId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", BoardText.Get("room_server.host_only_start"));
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", BoardText.Get("common.already_started"));
        var min = room.Game.Info.MinPlayers;
        if (room.Players.Count < min) return Error.Conflict("board.not_enough", BoardText.Get("room_server.start_from", min));
        runner.Start(room);
        rooms.Changed(room);
        return null;
    });

    /// <summary>끝난 뒤 같은 사람들과 대기실로.</summary>
    public Result Again(string userId, string roomId) => WithRoom(roomId, userId, (room, seat) =>
    {
        if (room.IsApart) return Rematch(room, seat);
        if (room.HostId != userId) return Error.Conflict("board.not_host", BoardText.Get("room_server.host_only_reopen"));
        if (room.Status != RoomStatus.Finished) return Error.Conflict("board.not_finished", BoardText.Get("room_server.not_over"));
        room.Players.RemoveAll(p => p.Left);
        foreach (var player in room.Players.Where(p => !p.Connected)) player.GoneAt = Now;
        room.State = null;
        room.Status = RoomStatus.Waiting;
        rooms.Changed(room);
        return null;
    });

    /// <summary>따로 있는 게임: 모두가 한 판 더 하자고 하면 바로 시작한다.</summary>
    private Error? Rematch(Room room, int seat)
    {
        if (room.Status != RoomStatus.Finished) return Error.Conflict("board.not_finished", BoardText.Get("room_server.not_over"));
        if (room.Players.Any(p => p.Left)) return Error.Conflict("board.player_left", BoardText.Get("room_server.opponent_left"));
        room.Players[seat].Again = true;
        if (room.Players.All(p => p.Again))
        {
            foreach (var player in room.Players) player.Again = false;
            runner.Start(room);
        }

        rooms.Changed(room);
        return null;
    }

    public Result Kick(string userId, string roomId, string targetId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId || targetId == userId) return Error.Conflict("board.not_host", BoardText.Get("room_server.host_only_kick"));
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", BoardText.Get("room_server.no_kick_in_game"));
        var seat = room.SeatOf(targetId);
        if (seat < 0) return Error.NotFound("board.no_player", BoardText.Get("room_server.no_such_player"));
        room.Invited.Remove(targetId);
        notify.Closed(targetId, room, BoardText.Get("room_server.kicked"));
        rooms.Remove(room, seat);
        return null;
    });

    public Result Invite(string userId, string name, string roomId, string targetId, string targetName) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", BoardText.Get("room_server.host_only_invite"));
        if (room.Mode != RoomMode.Invite) return Error.Conflict("board.not_invite", BoardText.Get("room_server.not_invite_mode"));
        if (targetId == userId) return Error.Validation(BoardText.Get("room_server.invite_self"));
        room.Invited[targetId] = targetName;
        notify.Invite(room, targetId, name);
        rooms.Changed(room);
        return null;
    });

    private static Error NoRoom() => Error.NotFound("board.no_room", BoardText.Get("room_server.session_gone"));

    private Result WithRoom(string roomId, string userId, Func<Room, int, Error?> action)
    {
        if (rooms.Find(roomId) is not { } room) return Result.Failure(NoRoom());
        lock (room.Gate)
        {
            var seat = room.SeatOf(userId);
            if (room.Closed || seat < 0) return Result.Failure(NoRoom());
            return action(room, seat) is { } error ? Result.Failure(error) : Result.Success();
        }
    }
}
