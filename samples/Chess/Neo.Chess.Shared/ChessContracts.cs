using System.Collections.Generic;

namespace Neo.Chess.Shared;

/// <summary>대국 진행 상태.</summary>
public static class ChessStatus
{
    /// <summary>방을 만들었고 상대를 기다린다.</summary>
    public const string Waiting = "waiting";

    public const string Playing = "playing";
    public const string Finished = "finished";
}

/// <summary>끝난 이유.</summary>
public static class ChessEndReason
{
    public const string Checkmate = "checkmate";
    public const string Stalemate = "stalemate";
    public const string Resign = "resign";
    public const string FiftyMoves = "fifty_moves";
    public const string InsufficientMaterial = "insufficient_material";
}

/// <summary>
/// 대국 하나. <see cref="Moves"/>(UCI) 가 기준이고 <see cref="Fen"/> 은 그 결과 국면 — 클라이언트는 어느 쪽으로든 판을 그린다.
/// <see cref="Result"/>: "1-0" · "0-1" · "1/2-1/2" (끝나지 않았으면 null).
/// </summary>
public sealed record ChessGameDto(
    string Id,
    string? Code,
    string? WhiteId,
    string? WhiteName,
    string? BlackId,
    string? BlackName,
    string Status,
    IReadOnlyList<string> Moves,
    string Fen,
    bool WhiteToMove,
    bool Check,
    string? Result,
    string? Reason);

/// <summary>수 두기 결과: 받았으면 갱신된 대국, 아니면 오류 코드 (<see cref="ChessRoutes"/> 의 오류 상수).</summary>
public sealed record ChessMoveResult(bool Accepted, string? Error, ChessGameDto? Game);

/// <summary>접속자 한 명 (이름 포함).</summary>
public sealed record ChessPlayerDto(string UserId, string Name);

/// <summary>API 경로 · 허브 · 메서드 · 이벤트 이름 — 서버와 클라이언트가 같은 상수를 쓴다.</summary>
public static class ChessRoutes
{
    /// <summary>POST: 방 만들기 (나는 백) → <see cref="ChessGameDto"/> (Code 를 상대에게 알려 준다).</summary>
    public const string Rooms = "api/chess/rooms";

    /// <summary>POST: 코드로 방에 들어가기 (나는 흑) → 대국 시작.</summary>
    public static string Join(string code) => $"api/chess/rooms/{code}/join";

    /// <summary>POST: 빠른 대전 — 기다리는 상대가 있으면 들어가고, 없으면 공개 대기 방을 만든다.</summary>
    public const string Match = "api/chess/match";

    /// <summary>GET: 내가 두고 있는(또는 기다리는) 대국 — 재접속 후 이어서 두기. 없으면 404.</summary>
    public const string Current = "api/chess/games/current";

    public static string Game(string id) => $"api/chess/games/{id}";

    public const string Hub = "hubs/chess";

    /// <summary>허브: 대국을 구독한다 (재접속하면 다시 부른다) → <see cref="ChessGameDto"/>.</summary>
    public const string HubWatch = "Watch";

    /// <summary>허브: 수 두기 (gameId, uci, 지금까지의 수 개수) → <see cref="ChessMoveResult"/>.</summary>
    public const string HubMove = "Move";

    /// <summary>허브: 기권 (gameId) → <see cref="ChessMoveResult"/>.</summary>
    public const string HubResign = "Resign";

    /// <summary>허브: 접속자 목록 (이름 포함) → <see cref="ChessPlayerDto"/>[].</summary>
    public const string HubOnlinePlayers = "OnlinePlayers";

    /// <summary>이벤트: 대국이 바뀌었다 (상대 입장 · 수 · 끝남) → <see cref="ChessGameDto"/>. 그 대국을 구독한 연결에게.</summary>
    public const string GameUpdatedEvent = "chess.game";

    public const int MaxListedPlayers = 100;

    public const string GameNotFound = "chess.game_not_found";
    public const string NotYourGame = "chess.not_your_game";
    public const string NotYourTurn = "chess.not_your_turn";
    public const string IllegalMove = "chess.illegal_move";
    public const string GameOver = "chess.game_over";
    public const string NotStarted = "chess.not_started";
    public const string OutOfSync = "chess.out_of_sync";
    public const string RoomFull = "chess.room_full";
    public const string OwnRoom = "chess.own_room";
    public const string AlreadyPlaying = "chess.already_playing";
}
