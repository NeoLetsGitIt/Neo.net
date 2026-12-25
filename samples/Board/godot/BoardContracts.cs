using System.Collections.Generic;
using System.Text.Json;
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

public sealed record GameAction(string Type, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? At = null);

public sealed record ActResult(string? Error);

/// <summary>빙글 비행기. 각도는 도, 시각은 서버 밀리초: 지금 각도 = A0 + Speed × (지금 − T0).</summary>
public sealed record PlaneSpinState(
    List<int> Coins, double A0, double T0, double Speed, double AirFrom, double AirTo, List<double> TapAt,
    int LastHit, int LastQuality, int LastLoss, int Events, double Reach, double CoinOffset, double Cooldown);

/// <summary>과일 종치기. Tops 는 과일 × 10 + 개수.</summary>
public sealed record FruitBellState(
    List<int?> Tops, List<int> Piles, List<int> Decks, List<bool> Out, int Turn, int LastRinger, bool LastRight, int LastCards, int Rings, double FlipReadyAt);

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
[JsonSerializable(typeof(GameAction))]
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
