using Microsoft.AspNetCore.SignalR;

namespace Neo.Board.Server;

/// <summary>화면에 알린다: 참가자에게 각자 볼 수 있는 상태, 초대, 닫힘, 바뀐 목록.</summary>
public sealed class RoomNotifier(IHubContext<BoardHub> hub, BoardGames games, TimeProvider clock, ILogger<RoomNotifier> logger)
{
    private int _lobbyPending;

    /// <summary>접속해 있는 참가자 모두에게 (room.Gate 안에서).</summary>
    public void Room(Room room)
    {
        for (var seat = 0; seat < room.Players.Count; seat++)
            if (!room.Players[seat].Left && room.Players[seat].Connected) Send(room.Players[seat].UserId, room.IsApart ? BoardRoutes.ApartEvent : BoardRoutes.RoomEvent, View(room, seat));
    }

    public void Closed(string userId, Room room, string reason) => Send(userId, room.IsApart ? BoardRoutes.ApartClosedEvent : BoardRoutes.ClosedEvent, new RoomClosedDto(room.Id, reason));

    public void Invite(Room room, string userId, string from)
        => Send(userId, BoardRoutes.InviteEvent, new InviteDto(room.Id, room.Title, games.Find(room.GameId)!.Name, from));

    /// <summary>그 자리에서 볼 수 있는 세션 상태 (room.Gate 안에서).</summary>
    public RoomDto View(Room room, int seat) => new(
        room.Id, room.Seq, games.Find(room.GameId)!, room.Title, room.Mode, room.Status, room.Capacity, room.HostId, seat,
        [.. room.Players.Select((p, i) => new RoomPlayerDto(p.UserId, p.Name, p.Connected, room.State?.Away[i] ?? false, p.Left, p.Again))],
        [.. room.Invited.Values],
        room.State is not { } s ? null : new PlayDto(room.Game.Waiting(s), s.Deadline, clock.GetUtcNow().ToUnixTimeMilliseconds(), [.. s.Log], s.Result, room.Game.View(s, seat)));

    private void Send(string userId, string method, object payload)
        => _ = hub.Clients.User(userId).SendAsync(method, payload).ContinueWith(t => logger.LogWarning(t.Exception, "알림 실패: {Method}", method), TaskContinuationOptions.OnlyOnFaulted);

    /// <summary>목록이 바뀌었다고 모두에게 — 잇따라 바뀌면 0.4초에 한 번만.</summary>
    public void Lobby()
    {
        if (Interlocked.Exchange(ref _lobbyPending, 1) == 1) return;
        _ = Task.Delay(400).ContinueWith(_ =>
        {
            Volatile.Write(ref _lobbyPending, 0);
            return hub.Clients.All.SendAsync(BoardRoutes.LobbyEvent, new { });
        }, TaskScheduler.Default).Unwrap();
    }
}
