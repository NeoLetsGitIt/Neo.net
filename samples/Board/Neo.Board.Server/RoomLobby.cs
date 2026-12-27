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

    public IReadOnlyList<RoomSummaryDto> List(string userId)
    {
        var mine = rooms.CurrentOf(userId);
        return [.. rooms.All.OrderBy(r => r.Status == RoomStatus.Waiting ? 0 : 1).ThenByDescending(r => r.CreatedAt).Take(200).Select(r => Summary(r, userId, mine)).OfType<RoomSummaryDto>()];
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
            if (rooms.CurrentOf(userId) is not null) return Error.Conflict("board.already_in_room", "이미 다른 세션에 참여하고 있습니다.");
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
            return Error.Conflict("board.wrong_password", "비밀번호가 맞지 않습니다.");

        lock (_seats)
        {
            var mine = rooms.CurrentOf(userId);
            if (mine is not null && mine != room) return Error.Conflict("board.already_in_room", "이미 다른 세션에 참여하고 있습니다.");
            lock (room.Gate)
            {
                if (room.SeatOf(userId) is >= 0 and var seat) return Result.Success(notify.View(room, seat));
                if (JoinError(room, userId) is { } error) return Error.Conflict("board.cannot_join", error);
                rooms.Seat(room, userId, name);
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
        if (room.HostId != userId) return Error.Conflict("board.not_host", "방장만 시작할 수 있습니다.");
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", "이미 시작했습니다.");
        var min = room.Game.Info.MinPlayers;
        if (room.Players.Count < min) return Error.Conflict("board.not_enough", $"{min}명부터 시작할 수 있습니다.");
        runner.Start(room);
        rooms.Changed(room);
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
        rooms.Changed(room);
        return null;
    });

    public Result Kick(string userId, string roomId, string targetId) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId || targetId == userId) return Error.Conflict("board.not_host", "방장만 내보낼 수 있습니다.");
        if (room.Status != RoomStatus.Waiting) return Error.Conflict("board.already_started", "게임 중에는 내보낼 수 없습니다.");
        var seat = room.SeatOf(targetId);
        if (seat < 0) return Error.NotFound("board.no_player", "그런 사람이 없습니다.");
        room.Invited.Remove(targetId);
        notify.Closed(targetId, room, "방장이 내보냈습니다.");
        rooms.Remove(room, seat);
        return null;
    });

    public Result Invite(string userId, string name, string roomId, string targetId, string targetName) => WithRoom(roomId, userId, (room, _) =>
    {
        if (room.HostId != userId) return Error.Conflict("board.not_host", "방장만 초대할 수 있습니다.");
        if (room.Mode != RoomMode.Invite) return Error.Conflict("board.not_invite", "초대 모드 세션이 아닙니다.");
        if (targetId == userId) return Error.Validation("나를 초대할 수는 없습니다.");
        room.Invited[targetId] = targetName;
        notify.Invite(room, targetId, name);
        rooms.Changed(room);
        return null;
    });

    private static Error NoRoom() => Error.NotFound("board.no_room", "세션이 없습니다. 이미 닫혔을 수 있습니다.");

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
