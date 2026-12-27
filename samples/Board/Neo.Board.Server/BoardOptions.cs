using Neo.Board.Games;

namespace Neo.Board.Server;

/// <summary>서버 설정 <c>Board</c>. 비우면 게임과 여기의 기본값을 쓴다. 바꾸면 서버를 다시 켠다.</summary>
public sealed class BoardOptions
{
    /// <summary>한 번의 선택에 주는 시간(초): 게임 id → 초. 적지 않은 게임은 그 게임의 기본값.</summary>
    public Dictionary<string, int> Turns { get; set; } = [];

    public RoomTimes Rooms { get; set; } = new();

    /// <summary>잘못 적은 설정을 서버를 켤 때 알려 준다. 괜찮으면 null.</summary>
    public string? Problem()
    {
        foreach (var (id, seconds) in Turns)
        {
            if (GameCatalog.Find(id) is null) return $"Board:Turns:{id} — 없는 게임입니다.";
            if (seconds is < 1 or > 3600) return $"Board:Turns:{id} 는 1–3600초여야 합니다.";
        }

        return Rooms.WaitingGraceSeconds < 1 || Rooms.AwayAfterSeconds < 1 || Rooms.AbandonedSeconds < 1 ? "Board:Rooms 의 시간은 1초 이상이어야 합니다." : null;
    }
}

public sealed class RoomTimes
{
    /// <summary>대기실에서 끊기고 이만큼 지나면 자리를 비운다.</summary>
    public int WaitingGraceSeconds { get; set; } = 45;

    /// <summary>게임 중 끊기고 이만큼 지나면 컴퓨터가 대신 둔다 (돌아오면 다시 직접).</summary>
    public int AwayAfterSeconds { get; set; } = 15;

    /// <summary>모두 끊긴 판은 이만큼 기다렸다 닫는다.</summary>
    public int AbandonedSeconds { get; set; } = 300;
}
