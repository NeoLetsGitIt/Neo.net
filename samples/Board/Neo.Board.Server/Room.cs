using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Server;

public sealed class RoomPlayer
{
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Connected { get; set; }

    /// <summary>끊긴 시각 (밀리초).</summary>
    public long GoneAt { get; set; }

    /// <summary>끝난 뒤 한 판 더 하자고 했다 (따로 있는 게임).</summary>
    public bool Again { get; set; }

    /// <summary>게임 중에 스스로 나갔다 — 돌아오지 않는다.</summary>
    public bool Left { get; set; }
}

/// <summary>세션 하나. 상태를 바꾸는 일은 모두 <see cref="Gate"/> 안에서 — 동시에 들어온 행동도 한 줄로 선다.</summary>
public sealed class Room
{
    public string Id { get; set; } = "";
    public string GameId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Mode { get; set; } = RoomMode.Public;
    public string? PasswordHash { get; set; }

    /// <summary>초대한 사람: 사용자 ID → 아이디.</summary>
    public Dictionary<string, string> Invited { get; set; } = [];

    public string HostId { get; set; } = "";
    public int Capacity { get; set; }
    public string Status { get; set; } = RoomStatus.Waiting;
    public List<RoomPlayer> Players { get; set; } = [];
    public long CreatedAt { get; set; }

    /// <summary>진행 중인 판의 저장본.</summary>
    public string? GameJson { get; set; }

    internal readonly Lock Gate = new();
    internal GameState? State;
    internal Timer? Timer;
    internal long Seq;
    internal bool Closed;

    internal IBoardGame Game => GameCatalog.Find(GameId)!;

    /// <summary>자기 화면이 따로 있는 게임 (<see cref="GameCatalog.Apart"/>).</summary>
    internal bool IsApart => GameCatalog.IsApart(GameId);

    internal int SeatOf(string userId) => Players.FindIndex(p => p.UserId == userId && !p.Left);

    internal string Save()
    {
        GameJson = State is null ? null : Game.Save(State);
        return JsonSerializer.Serialize(this);
    }

    internal static Room? Load(string json)
    {
        var room = JsonSerializer.Deserialize<Room>(json);
        if (room is null || GameCatalog.Find(room.GameId) is not { } game) return null;
        if (room.GameJson is { } saved) room.State = game.Load(saved);
        return room;
    }
}
