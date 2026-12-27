using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace NeoBoard;

// 서버 계약(samples/Board/Neo.Board.Server/BoardContracts.cs)과 같은 모양. 서버 어셈블리는 net10 이라 여기서 참조하지 못해 따로 둔다.

public sealed record Profile(string? Handle);

public sealed record SetHandle(string Handle);

public sealed record GameInfo(string Id, string Name, string Summary, int MinPlayers, int MaxPlayers, bool RealTime);

public sealed record CreateRoom(string Game, string? Title, string Mode, int Capacity, string? Password, List<string>? Invites);

public sealed record JoinRoom(string? Password);

public sealed record HandleRequest(string Handle);

public sealed record RoomSummary(
    string Id, string Game, string GameName, string Title, string Mode, string Status, string Host, int Count, int Capacity, bool Invited, bool CanJoin, string? Reason);

public sealed record RoomPlayer(string UserId, string Name, bool Connected, bool Away, bool Left);

public sealed record GameResult(List<int> Scores, List<int> Winners);

public sealed record Play(List<int> Waiting, long? Deadline, long Now, List<string> Log, GameResult? Result, JsonElement View);

public sealed record Room(
    string Id, long Seq, GameInfo Game, string Title, string Mode, string Status, int Capacity, string HostId, int You,
    List<RoomPlayer> Players, List<string> Invited, Play? Play)
{
    [JsonIgnore]
    public bool IsHost => Players[You].UserId == HostId;
}

public sealed record RoomClosed(string Id, string Reason);

public sealed record Invite(string Id, string Title, string GameName, string From);

public sealed record ActResult(string? Error);

/// <summary>빙글 비행기. 각도는 도, 시각은 서버 밀리초: 지금 각도 = A0 + Speed × (지금 − T0).</summary>
public sealed record PlaneSpinState(
    List<int> Coins, double A0, double T0, double Speed, double AirFrom, double AirTo, List<double> TapAt,
    int LastHit, int LastQuality, int LastLoss, int Events, double Reach, double CoinOffset, double Cooldown);

/// <summary>과일 종치기. Tops 는 과일 × 10 + 개수.</summary>
public sealed record FruitBellState(
    List<int?> Tops, List<int> Piles, List<int> Decks, List<bool> Out, int Turn, int LastRinger, bool LastRight, int LastCards, int Rings, double FlipReadyAt);

public sealed record TileRummyState(
    List<List<int>> Table, List<int> Hand, List<int> Counts, List<bool> Opened, int Pool, int Turn, List<int> Fresh);

/// <summary>Cost 는 다섯 보석. 남이 더미에서 몰래 예약한 카드는 Hidden 이고 Tier 만 있다.</summary>
public sealed record GemCard(int Tier, int Id = 0, int Points = 0, int Bonus = 0, List<int>? Cost = null, bool Hidden = false);

public sealed record GemNoble(int Id, List<int> Need);

public sealed record GemMerchantState(
    List<List<GemCard?>> Market, List<int> Decks, List<GemNoble> Nobles, List<int> Bank, List<List<int>> Gems, List<List<int>> Bonuses,
    List<int> Scores, List<int> CardCounts, List<int> NobleCounts, List<List<GemCard>> Reserved, List<int> Buyable, bool CanPass, int Turn, bool Returning, bool LastRound);

/// <summary>Number 는 모르면 null, 조커는 -1.</summary>
public sealed record CodeTile(bool Black, bool Open, int? Number, bool Fresh);

/// <summary>LastGuess: 맞힌 사람 · 상대 · 몇 번째 · 숫자 · 정답이면 1.</summary>
public sealed record SecretCodeState(
    List<List<CodeTile>> Rows, List<bool> Loose, List<int> LooseCounts, int PoolBlack, int PoolWhite, int Turn, string Phase, List<int>? LastGuess);

/// <summary>카드는 색(r y g b, 만능 w) + 숫자나 기호(S 건너뛰기, R 방향, D 뽑기).</summary>
public sealed record ColorCardsState(
    List<string> Hand, List<string> Playable, List<int> Counts, string Top, string Color, int Deck, int Turn, int Dir, string? Drawn, List<bool> Called, int Forgot);

/// <summary>Pieces: 행 · 열 · 종류 · 세로면 1. Bug: 행 · 열 · 온 행 · 온 열.</summary>
public sealed record BugChaseState(
    List<List<int>> Pieces, List<int> Bug, double MovedAt, double StepMs, List<int> Caught, int Goal, int Turn, int Die, int LastCatch, int LastPiece);

/// <summary>Dice[카지노][자리]. Paid: 카지노 · 자리 · 금액.</summary>
public sealed record DiceCasinoState(
    int Round, int Rounds, int Turn, List<List<int>> Casinos, List<List<int>> Dice, List<int> Left, List<int>? Rolled, List<int> Money, List<List<int>> Paid);

public sealed record WestCard(int Id, string Kind, string Name, string Suit, int Rank);

public sealed record WestHandCard(int Id, string Kind, string Name, string Suit, int Rank, bool NeedsTarget, List<int> Targets, bool Playable, bool Answers);

public sealed record WestCharacter(string Id, string Name, int Hp, string Ability);

public sealed record Gunman(WestCharacter Character, int Hp, int MaxHp, bool Alive, string? Role, int Hand, List<WestCard> Table, int Distance, int Range);

public sealed record WestAsk(string Kind, int Seat, int Source, int Need);

public sealed record WildShootoutState(
    List<Gunman> Players, List<WestHandCard> Hand, WestAsk? Ask, List<WestCard> Open, int Turn, string Phase, int Deck, WestCard? Discard);

/// <summary>Board: 종류(글자) · x · y · 돌린 횟수. Followers: 자리 · 타일 번호 · 특징 번호. Placements: x · y · 돌린 횟수.</summary>
public sealed record CastleRoadsState(
    List<List<JsonElement>> Board, List<List<int>> Followers, string? Current, List<List<int>> Placements, List<int> Spots, List<int> Left, List<int> Scores, int Deck, int Turn);

/// <summary>뽑기의 결과 한 줄.</summary>
public sealed record DrawOutcome(int Entry, string Name, string Text, bool Hit);

/// <summary>
/// Pins: x · y · 반지름 · 종류(0 핀 · 1 버섯 · 2 꿀단지). Walls: x1 · y1 · x2 · y2. Spinners: x · y · 반 길이 · 1초에 도는 각도. Door: x1 · x2 · y.
/// Slow: 느린 화면의 시작 · 끝. Moments: 이름 번호 · 로켓이면 1 · 시작 · 끝. Changes: 때 · 노리는 자리의 새 주인. Paths: FrameMs 마다의 x, y (0.1 단위). Arrivals 는 이름 순서.
/// </summary>
public sealed record PinballDrawState(
    List<string> Entries, int Leader, double StartedAt, bool First, int Count, string Prize, double DropAt, double FrameMs, float Width, float Height, float Ball,
    List<List<float>> Pins, List<List<float>> Walls, List<List<float>> Spinners, List<float> Door, double DoorAt, List<double> Slow, double SlowRate,
    List<List<double>> Moments, List<List<double>> Changes, List<List<int>> Paths, List<double> Arrivals, List<int> Order);

/// <summary>Path: 꺾이는 곳마다 세로줄 · 층.</summary>
public sealed record LadderRide(int Entry, double At, List<List<int>> Path);

/// <summary>Rungs: 층 · 왼쪽 세로줄. 아무도 출발하지 않았으면 null. Mine: 내가 출발시킬 수 있는 이름들.</summary>
public sealed record LadderDrawState(
    List<string> Entries, int Leader, double StartedAt, int Levels, double RideMs, List<string> Prizes, List<List<int>>? Rungs, List<LadderRide> Rides, List<int> Mine);

/// <summary>Board: a1 부터 64칸 (백 대문자, 흑 소문자, 빈칸 점). Moves: 온 칸 · 갈 칸 · 승격이면 1 (내 차례일 때만). White · Turn · Offer 는 자리.</summary>
public sealed record ChessState(
    string Board, int White, int Turn, List<List<int>> Moves, List<int> Last, int Check, int Offer, string? Ending);

/// <summary>Board: 왼쪽 위부터 90칸 (초 대문자, 한 소문자): K G R C H E P. Phase: han · cho(상차림) · play. Points: 초 · 한.</summary>
public sealed record JanggiState(
    string Board, int Cho, int Turn, string Phase, List<List<int>> Moves, List<int> Last, int Check, bool Facing, bool CanPass, List<double> Points, int Count, int Offer, string? Ending);

/// <summary>Board · Territory: 왼쪽 위부터 b · w · 점. Phase: size · play · count. Captured · Score: 흑 · 백.</summary>
public sealed record GoState(
    int Size, string Board, int Black, int Turn, string Phase, int Ko, List<int> Last, List<int> Captured, List<int> Dead, List<bool> Agreed, string? Territory, List<double>? Score, int Count, string? Ending);

/// <summary>Level 은 고르기 전에 -1. Notes: 숫자 n 은 1 &lt;&lt; n. Filled · Mistakes 는 자리마다, 나머지는 내 것.</summary>
public sealed record SudokuState(
    int Level, int Leader, string Puzzle, List<int> Cells, List<int> Wrong, List<int> Notes, List<int> Filled, int Blanks, List<int> Mistakes, int Hints, double LockedUntil, double StartedAt,
    string? Answer, string? Ending);

public sealed record AppConfig(string? Server);

/// <summary>소스 생성 직렬화 (리플렉션 없이 — 트리밍 · AOT 에서도 안전).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(Profile))]
[JsonSerializable(typeof(SetHandle))]
[JsonSerializable(typeof(List<GameInfo>))]
[JsonSerializable(typeof(CreateRoom))]
[JsonSerializable(typeof(JoinRoom))]
[JsonSerializable(typeof(HandleRequest))]
[JsonSerializable(typeof(List<RoomSummary>))]
[JsonSerializable(typeof(Room))]
[JsonSerializable(typeof(RoomClosed))]
[JsonSerializable(typeof(Invite))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(TileRummyState))]
[JsonSerializable(typeof(GemMerchantState))]
[JsonSerializable(typeof(SecretCodeState))]
[JsonSerializable(typeof(ColorCardsState))]
[JsonSerializable(typeof(BugChaseState))]
[JsonSerializable(typeof(DiceCasinoState))]
[JsonSerializable(typeof(WildShootoutState))]
[JsonSerializable(typeof(CastleRoadsState))]
[JsonSerializable(typeof(ChessState))]
[JsonSerializable(typeof(JanggiState))]
[JsonSerializable(typeof(GoState))]
[JsonSerializable(typeof(SudokuState))]
[JsonSerializable(typeof(PinballDrawState))]
[JsonSerializable(typeof(LadderDrawState))]
[JsonSerializable(typeof(List<DrawOutcome>))]
[JsonSerializable(typeof(ActResult))]
[JsonSerializable(typeof(PlaneSpinState))]
[JsonSerializable(typeof(FruitBellState))]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
public sealed partial class BoardJsonContext : JsonSerializerContext
{
}
