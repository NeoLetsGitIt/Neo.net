using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Server;

/// <summary>세션 공개 방식.</summary>
public static class RoomMode
{
    /// <summary>아무나 참여.</summary>
    public const string Public = "public";

    /// <summary>비밀번호를 아는 사람만.</summary>
    public const string Password = "password";

    /// <summary>방장이 아이디로 초대한 사람만.</summary>
    public const string Invite = "invite";
}

public static class RoomStatus
{
    public const string Waiting = "waiting";
    public const string Playing = "playing";
    public const string Finished = "finished";
}

public sealed record ProfileDto(string UserId, string? Handle);

/// <summary>내 전적.</summary>
public sealed record RecordDto(int Wins, int Losses, int Draws);

public sealed record SetHandleRequest(string Handle);

/// <summary>세션 만들기. Capacity 는 게임의 최소–최대 인원 안에서. Password 는 비밀번호 모드, Invites(아이디 목록)는 초대 모드에서 쓴다.</summary>
public sealed record CreateRoomRequest(string Game, string? Title, string Mode, int Capacity, string? Password, IReadOnlyList<string>? Invites);

public sealed record JoinRoomRequest(string? Password);

public sealed record HandleRequest(string Handle);

/// <summary>세션 목록 한 줄. CanJoin: 지금 내가 들어갈 수 있는가 (비밀번호 모드는 비밀번호를 물어본다). 못 들어가면 Reason.</summary>
public sealed record RoomSummaryDto(
    string Id, string Game, string GameName, string Title, string Mode, string Status, string Host, int Count, int Capacity, bool Invited, bool CanJoin, string? Reason);

public sealed record RoomPlayerDto(string UserId, string Name, bool Connected, bool Away, bool Left, bool Again = false);

/// <summary>진행 중인 판 — 받는 사람이 볼 수 있는 것만. Now 는 서버 시각(밀리초)으로 남은 시간 계산에 쓴다.</summary>
public sealed record PlayDto(IReadOnlyList<int> Waiting, long? Deadline, long Now, IReadOnlyList<string> Log, GameResult? Result, object View);

/// <summary>내가 들어가 있는 세션. Seq 가 작은(먼저 만든) 알림은 버린다.</summary>
public sealed record RoomDto(
    string Id, long Seq, GameInfo Game, string Title, string Mode, string Status, int Capacity, string HostId, int You,
    IReadOnlyList<RoomPlayerDto> Players, IReadOnlyList<string> Invited, PlayDto? Play);

/// <summary>세션에서 나오게 됐다 (내보내짐 · 세션이 닫힘).</summary>
public sealed record RoomClosedDto(string Id, string Reason);

public sealed record InviteDto(string Id, string Title, string GameName, string From);

/// <summary>행동 결과: 받았으면 Error 가 null.</summary>
public sealed record ActResult(string? Error);

public static class BoardRoutes
{
    public const string Me = "api/board/me";
    public const string Records = "api/board/records/{game}";
    public const string Games = "api/board/games";

    /// <summary>게임 id 마다 규칙 설명의 줄들.</summary>
    public const string Rules = "api/board/rules";
    public const string Rooms = "api/board/rooms";
    public const string Current = "api/board/rooms/current";

    public static string Room(string id, string action) => $"api/board/rooms/{id}/{action}";

    public const string Hub = "hubs/board";

    /// <summary>허브: 행동 (세션 ID, { type, … }) → <see cref="ActResult"/>.</summary>
    public const string HubAct = "Act";

    /// <summary>허브: 따로 있는 게임(id)에서 참여 중인 세션 → <see cref="RoomDto"/> 또는 null.</summary>
    public const string HubResumeIn = "ResumeIn";

    /// <summary>허브: 서버 시각 (밀리초) — 실시간 게임의 시계 맞추기.</summary>
    public const string HubNow = "Now";

    /// <summary>이벤트: 내 세션이 바뀌었다 → <see cref="RoomDto"/>.</summary>
    public const string RoomEvent = "board.room";

    /// <summary>이벤트: 세션에서 나오게 됐다 → <see cref="RoomClosedDto"/>.</summary>
    public const string ClosedEvent = "board.closed";

    /// <summary>자기 화면이 따로 있는 게임의 같은 이벤트 둘 — 보드게임 화면에는 가지 않게 이름을 달리한다.</summary>
    public const string ApartEvent = "board.apart";
    public const string ApartClosedEvent = "board.apart.closed";

    /// <summary>이벤트: 초대받았다 → <see cref="InviteDto"/>.</summary>
    public const string InviteEvent = "board.invite";

    /// <summary>이벤트: 세션 목록이 바뀌었다 (내용 없음 — 목록을 다시 읽는다).</summary>
    public const string LobbyEvent = "board.lobby";
}

/// <summary>게임 목록 + 설정으로 바꾼 표시 이름 (Board:Names:{Id}).</summary>
public sealed class BoardGames(IConfiguration configuration)
{
    public IReadOnlyList<GameInfo> Infos { get; } =
        [.. GameCatalog.All.Select(g => configuration[$"Board:Names:{g.Info.Id}"] is { Length: > 0 } name ? g.Info with { Name = name } : g.Info)];

    public GameInfo? Find(string? id) => Infos.FirstOrDefault(i => i.Id == id) ?? GameCatalog.Apart.FirstOrDefault(g => g.Info.Id == id)?.Info;
}
