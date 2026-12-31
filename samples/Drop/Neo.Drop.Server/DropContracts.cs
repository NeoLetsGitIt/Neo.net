namespace Neo.Drop.Server;

/// <summary>
/// API 경로 · 이름 · DTO. 클라이언트는 TS(samples/Drop/cocos/assets/scripts/DropApi.ts)라 같은 이름을 TS 로 옮겨 쓴다.
/// </summary>
public static class DropRoutes
{
    /// <summary>POST: 새 판 → <see cref="DropGameDto"/> (시드).</summary>
    public const string Games = "api/drop/games";

    /// <summary>POST {gameId}/result: 입력 기록 제출 → <see cref="DropResultDto"/>. Idempotency-Key 필수.</summary>
    public const string Result = "api/drop/games/{gameId}/result";

    /// <summary>GET ?period=all|daily&amp;take=10 → <see cref="LeaderboardDto"/>.</summary>
    public const string Leaderboard = "api/drop/leaderboard";

    public const string Hub = "hubs/drop";

    /// <summary>실시간: 순위표 상위가 바뀌었다 (모두에게) → <see cref="LeaderboardChangedDto"/>.</summary>
    public const string LeaderboardChangedEvent = "drop.leaderboard";

    /// <summary>보상 재화 코드.</summary>
    public const string Coin = "coin";

    public const int MaxActions = 100_000;
    public const int MaxLeaderboardTake = 100;

    public const string GameNotFound = "drop.game_not_found";
    public const string AlreadySubmitted = "drop.already_submitted";
    public const string InvalidActions = "drop.invalid_actions";
    public const string ScoreMismatch = "drop.score_mismatch";
    public const string TooFast = "drop.too_fast";
}

/// <summary>새 판: 이 시드로 조각 순서가 정해진다. 점수와 빠르기는 서버의 rules.json 값.</summary>
public sealed record DropGameDto(string GameId, uint Seed, int Width, int Height, int RulesVersion, DropPoints Points, DropFall Fall);

/// <summary>입력 기록 (L · R · C · D · H) 과 클라이언트가 계산한 점수 · 줄 수 — 서버가 다시 둔 결과와 같아야 받는다.</summary>
public sealed record DropResultRequest(string Actions, long Score, int Lines);

/// <summary>
/// 받은 결과: 서버가 계산한 점수 · 줄 · 조각 수, 이번 보상과 지금 coin, 내 최고 점수와 전체 · 일간 순위.
/// </summary>
public sealed record DropResultDto(string GameId, long Score, int Lines, int Pieces, long Reward, long Coins, long Best, bool NewBest, int Rank, int DailyRank);

public sealed record LeaderboardEntryDto(int Rank, string UserId, string Name, long Score);

/// <summary>순위표: 상위 목록과 내 순위 (기록이 없으면 null).</summary>
public sealed record LeaderboardDto(string Period, IReadOnlyList<LeaderboardEntryDto> Entries, LeaderboardEntryDto? Me);

public sealed record LeaderboardChangedDto(string UserId, string Name, long Score);
