using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Server;

/// <summary>세션의 판 하나를 규칙대로 진행한다: 시작 · 행동 · 시간이 된 일. 모두 room.Gate 안에서 부르고, 알림 · 저장은 부른 쪽(<see cref="RoomManager"/>)이 한다.</summary>
public sealed class GameRunner(BoardOptions options, TimeProvider clock, ILogger<GameRunner> logger)
{
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();

    private GameContext Context(Room room) => new(Now, Random.Shared, options.Turns.TryGetValue(room.GameId, out var seconds) ? seconds : null);

    public void Start(Room room)
    {
        room.State = room.Game.Start([.. room.Players.Select(p => p.Name)], Context(room));
        room.Status = RoomStatus.Playing;
    }

    /// <summary>한 사람의 행동. 규칙에 맞지 않으면 까닭을 돌려주고 판은 그대로다.</summary>
    public string? Act(Room room, int seat, JsonElement action)
    {
        if (room.State is null || room.Status != RoomStatus.Playing) return BoardText.Get("room_server.no_game");
        room.State.Away[seat] = false;
        return Guarded(room, () => room.Game.Act(room.State, seat, new GameAction(action), Context(room)));
    }

    /// <summary>게임 중에 스스로 나갔다.</summary>
    public void Leave(Room room, int seat) => Guarded(room, () => { room.Game.Leave(room.State!, seat, Context(room)); return null; });

    /// <summary>시간이 된 일을 처리하고, 오래 끊긴 사람의 자리를 컴퓨터에 맡긴다. 처리하지 못했으면 null.</summary>
    public bool? Tick(Room room)
    {
        var state = room.State!;
        var (now, version, away) = (Now, state.Version, false);
        for (var i = 0; i < room.Players.Count; i++)
        {
            if (room.Players[i].Connected || state.Away[i] || now - room.Players[i].GoneAt < options.Rooms.AwayAfterSeconds * 1000L) continue;
            state.Away[i] = away = true;
            state.Say(BoardText.Get("room_server.disconnected", room.Players[i].Name));
        }

        if (Guarded(room, () => { room.Game.Tick(state, Context(room)); return null; }) is not null) return null;
        return away || room.State!.Version != version;
    }

    /// <summary>규칙 코드의 예상 못 한 오류로 판이 어중간해지지 않게, 직전 상태로 되돌린다.</summary>
    private string? Guarded(Room room, Func<string?> change)
    {
        var before = room.Game.Save(room.State!);
        try { return change(); }
        catch (Exception e)
        {
            logger.LogError(e, "게임 처리 오류: {Game} {Room}", room.GameId, room.Id);
            room.State = room.Game.Load(before, room.State);
            return BoardText.Get("room_server.failed_retry");
        }
    }
}
