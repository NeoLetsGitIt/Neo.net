using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Neo.Core.Configuration;

namespace Neo.Board.Games;

/// <summary>
/// 보드게임의 조절할 수 있는 값. 값과 설명은 rules.json 에, 여기에는 모양과 범위만 있다.
/// 빠진 항목, 모르는 항목, 범위 밖의 값이면 서버가 항목 이름을 알리고 시작하지 않는다.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BoardRules
{
    /// <summary>고친 파일을 두는 곳에서의 이름 (Neo.Web 의 설정 폴더).</summary>
    public const string File = "board-rules.json";

    /// <summary>요리 게임의 화면이 받는 파일을 함께 읽는다.</summary>
    public const string CookFile = "web/cook/rules.json";

    private static volatile BoardRules _latest = Read((string?)null);
    [ThreadStatic] private static BoardRules? _using;

    /// <summary>지금의 값: 판을 진행하는 동안에는 그 판이 시작할 때의 값, 그 밖에는 마지막으로 읽은 값.</summary>
    public static BoardRules Current => _using ?? _latest;

    /// <summary>요리 대전의 값.</summary>
    [JsonIgnore] internal CookRules Cook { get; private set; } = null!;

    /// <summary>규칙 설명의 {자리} 를 채울, 파일 그대로의 값.</summary>
    [JsonIgnore] internal JsonNode Values { get; private set; } = null!;

    [JsonIgnore] private string Source { get; set; } = "";

    /// <summary>돌려준 것을 닫을 때까지 이 스레드에서 <see cref="Current"/> 가 이 값이다.</summary>
    internal Scope Use()
    {
        var scope = new Scope(_using);
        _using = this;
        return scope;
    }

    internal readonly struct Scope(BoardRules? before) : IDisposable
    {
        public void Dispose() => _using = before;
    }

    /// <summary>설정 폴더의 파일(없으면 함께 배포한 것)을 읽고 검사한다. 적용하면 새로 시작하는 판부터 쓴다.</summary>
    public static NeoSettings.Prepared Prepare(string? folder)
    {
        var next = Read(folder);
        return new(next.Source != _latest.Source, () => _latest = next);
    }

    public required Dictionary<string, int> TurnSeconds { get; init; }
    [Range(0, 60_000)] public required int AwayDelayMs { get; init; }
    public required RaceRules Race { get; init; }
    public required DrawRules Draw { get; init; }
    public required TileRummyRules TileRummy { get; init; }
    public required FruitBellRules FruitBell { get; init; }
    public required GemMerchantRules GemMerchant { get; init; }
    public required SecretCodeRules SecretCode { get; init; }
    public required ColorCardsRules ColorCards { get; init; }
    public required PlaneSpinRules PlaneSpin { get; init; }
    public required BugChaseRules BugChase { get; init; }
    public required DiceCasinoRules DiceCasino { get; init; }
    public required WildShootoutRules WildShootout { get; init; }
    public required CastleRoadsRules CastleRoads { get; init; }
    public required WorldEstateRules WorldEstate { get; init; }
    public required IslandVillageRules IslandVillage { get; init; }
    public required CornerBlocksRules CornerBlocks { get; init; }
    public required JanggiRules Janggi { get; init; }
    public required GoRules Go { get; init; }
    public required SudokuRules Sudoku { get; init; }
    public required ParkingEscapeRules ParkingEscape { get; init; }
    public required PinballDrawRules PinballDraw { get; init; }
    public required LadderDrawRules LadderDraw { get; init; }

    private static BoardRules Read(string? folder)
    {
        string Text(string file, string shipped)
        {
            if (folder is not null && System.IO.File.Exists(Path.Combine(folder, file))) return System.IO.File.ReadAllText(Path.Combine(folder, file));
            using var reader = new StreamReader(typeof(BoardRules).Assembly.GetManifestResourceStream(shipped)!);
            return reader.ReadToEnd();
        }

        var (own, cook) = (Text(File, "board-rules.json"), Text(CookFile, "cook-rules.json"));
        var rules = Read(new MemoryStream(Encoding.UTF8.GetBytes(own)));
        rules.Values = JsonNode.Parse(own, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })!;
        rules.Cook = CookRules.Read(new MemoryStream(Encoding.UTF8.GetBytes(cook)));
        rules.Source = own + "\0" + cook;
        return rules;
    }

    internal static BoardRules Read(Stream json)
    {
        var rules = NeoRules.Read<BoardRules>(json, "Neo.Board.Games/rules.json");
        return rules.TurnSeconds.FirstOrDefault(t => t.Value is < 1 or > 3600) is { Key: { } id }
            ? throw new InvalidOperationException($"Neo.Board.Games/rules.json 의 turnSeconds.{id} 는 1 이상 3600 이하여야 합니다.")
            : rules;
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class RaceRules
{
    [Range(1, 1440)] public required int SetupMinutes { get; init; }
    [Range(1, 1440)] public required int LimitMinutes { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class DrawRules
{
    [Range(1, 1440)] public required int SetupMinutes { get; init; }

    /// <summary>화면에 줄과 공이 들어가는 수까지.</summary>
    [Range(4, 10)] public required int MostEntries { get; init; }
    [Range(4, 30)] public required int NameLength { get; init; }
    [Range(2, 60)] public required int TextLength { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TileRummyRules
{
    [Range(1, 26)] public required int HandSize { get; init; }
    [Range(0, 100)] public required int FirstMeld { get; init; }
    [Range(0, 100)] public required int JokerPoints { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class FruitBellRules
{
    [Range(0, 5000)] public required int FlipGapMs { get; init; }
    [Range(0, 5000)] public required int LateRingMs { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class GemMerchantRules : IValidatableObject
{
    [Range(1, 50)] public required int GoalPoints { get; init; }
    [Range(0, 20)] public required int NoblePoints { get; init; }
    [Range(3, 40)] public required int MostTokens { get; init; }
    [Range(1, 10)] public required int MostReserved { get; init; }
    [Range(2, 10)] public required int PairNeeds { get; init; }
    public required Dictionary<int, int> Gems { get; init; }
    [Range(0, 20)] public required int Gold { get; init; }
    public required int[][][] Cards { get; init; }
    public required int[][] Nobles { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!PerPlayers.Ok(Gems, 2, 4, 2, 20)) yield return new("gems 에는 2 · 3 · 4명의 수(2~20)가 있어야 합니다");
        if (Cards.Length != 3 || Cards.Any(tier => tier.Length < 1 || tier.Any(c => c.Length != 6 || c.Any(n => n < 0))))
            yield return new("cards 는 세 단계이고, 한 줄은 0 이상의 수 여섯 개여야 합니다");
        if (Nobles.Length < 5 || Nobles.Any(n => n.Length != 5 || n.Any(c => c < 0))) yield return new("nobles 는 다섯 줄 이상이고, 한 줄은 0 이상의 수 다섯 개여야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SecretCodeRules : IValidatableObject
{
    public required Dictionary<int, int> HandSize { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!PerPlayers.Ok(HandSize, 2, 4, 1, 6)) yield return new("handSize 에는 2 · 3 · 4명의 수(1~6)가 있어야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ColorCardsRules
{
    [Range(1, 10)] public required int HandSize { get; init; }
    [Range(0, 10)] public required int ForgotCards { get; init; }
    [Range(0, 200)] public required int ActionPoints { get; init; }
    [Range(0, 200)] public required int WildPoints { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PlaneSpinRules : IValidatableObject
{
    [Range(1, 20)] public required int StartCoins { get; init; }
    [Range(0, 60_000)] public required int StartDelayMs { get; init; }
    [Range(1, 40)] public required double Reach { get; init; }
    [Range(0, 1000)] public required int GraceMs { get; init; }
    [Range(0, 5000)] public required int CooldownMs { get; init; }
    [Range(0.01, 1)] public required double MinSpeed { get; init; }
    [Range(0.01, 1)] public required double MaxSpeed { get; init; }
    [Range(1, 2)] public required double HitSpeedUp { get; init; }
    [Range(0.1, 1)] public required double LossSlowDown { get; init; }
    [Range(0, 95)] public required int AwayHitPercent { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxSpeed < MinSpeed) yield return new("maxSpeed 가 minSpeed 보다 작습니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class BugChaseRules
{
    [Range(1, 50)] public required int Goal { get; init; }
    [Range(100, 5000)] public required int StepMs { get; init; }
    [Range(0, 100)] public required int StraightPercent { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class DiceCasinoRules : IValidatableObject
{
    [Range(1, 20)] public required int Rounds { get; init; }
    [Range(1, 20)] public required int DicePerPlayer { get; init; }
    [Range(1, 50)] public required int CasinoMoney { get; init; }
    public required Dictionary<int, int> Bills { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Bills.Count == 0 || Bills.Any(b => b.Key < 1 || b.Value < 0)) yield return new("bills 의 금액은 1 이상, 장수는 0 이상이어야 합니다");
        else if (Bills.Sum(b => b.Key * b.Value) < 6 * Rounds * CasinoMoney) yield return new("bills 가 모자라 마지막 라운드까지 돈을 놓을 수 없습니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WildShootoutRules : IValidatableObject
{
    [Range(1, 10)] public required int DrawCards { get; init; }
    [Range(1, 10)] public required int StageCards { get; init; }
    [Range(1, 10)] public required int BankCards { get; init; }
    [Range(0, 10)] public required int OutlawReward { get; init; }
    [Range(1, 10)] public required int DynamiteDamage { get; init; }
    [Range(0, 5)] public required int SheriffExtraLife { get; init; }
    public required Dictionary<string, int> Lives { get; init; }
    public required Dictionary<string, int> Deck { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Lives.Any(l => l.Value is < 1 or > 9)) yield return new("lives 는 1 이상 9 이하여야 합니다");
        if (Deck.Any(d => d.Value is < 0 or > 60)) yield return new("deck 의 장수는 0 이상 60 이하여야 합니다");
        if (Deck.Values.Sum() < 60) yield return new("deck 은 모두 더해 60장 이상이어야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CastleRoadsRules
{
    [Range(1, 20)] public required int Followers { get; init; }
    [Range(0, 20)] public required int CityTile { get; init; }
    [Range(0, 50)] public required int Monastery { get; init; }
    [Range(0, 20)] public required int FieldCity { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class WorldEstateRules : IValidatableObject
{
    /// <summary>화면의 판은 8×8 의 둘레다.</summary>
    public const int BoardTiles = 28;

    [Range(1, 200)] public required int Rounds { get; init; }
    [Range(1, 100_000)] public required int StartMoney { get; init; }
    [Range(0, 100_000)] public required int Salary { get; init; }
    [Range(0, 100_000)] public required int FogFee { get; init; }
    [Range(0, 10)] public required int FogTurns { get; init; }
    [Range(0, 100_000)] public required int SeaRent { get; init; }
    public required int[] RentPercents { get; init; }
    [Range(1, 1000)] public required int BuildPercent { get; init; }
    [Range(1, 100)] public required int SalePercent { get; init; }
    public required CardAmounts Cards { get; init; }
    public required Tile[] Tiles { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (RentPercents.Length != 4 || RentPercents.Any(r => r < 0)) yield return new("rentPercents 는 0 이상의 수 네 개여야 합니다");
        if (Tiles.Length != BoardTiles) yield return new($"tiles 는 {BoardTiles}칸이어야 합니다 (지금 {Tiles.Length}칸)");
        if (Tiles.FirstOrDefault()?.Kind != "start") yield return new("tiles 의 첫 칸은 start 여야 합니다");
        foreach (var kind in new[] { "fog", "festival", "fly" })
            if (Tiles.Count(t => t.Kind == kind) != 1) yield return new($"tiles 에 {kind} 칸은 하나여야 합니다");
        foreach (var tile in Tiles)
        {
            if (tile.Kind is not ("start" or "city" or "resort" or "card" or "fog" or "festival" or "fly")) yield return new($"tiles 의 {tile.Id}: 모르는 종류 {tile.Kind}");
            else if (tile.Kind is "city" or "resort" ? tile.Price < 1 || tile.Group < 0 : tile.Price != 0) yield return new($"tiles 의 {tile.Id}: 도시와 바다에만 group 과 1 이상의 price 가 있어야 합니다");
        }
    }

    /// <summary>판의 칸. Kind: start · city · resort · card · fog · festival · fly.</summary>
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class Tile
    {
        public required string Id { get; init; }
        public required string Kind { get; init; }
        public int Group { get; init; } = -1;
        public int Price { get; init; }
    }

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    public sealed class CardAmounts
    {
        [Range(0, 100_000)] public required int PhotoPrize { get; init; }
        [Range(0, 100_000)] public required int FoundBag { get; init; }
        [Range(0, 100_000)] public required int StreetShow { get; init; }
        [Range(0, 100_000)] public required int BirthdayGift { get; init; }
        [Range(0, 100_000)] public required int Souvenirs { get; init; }
        [Range(0, 100_000)] public required int LostPassport { get; init; }
        [Range(0, 100_000)] public required int Typhoon { get; init; }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class IslandVillageRules : IValidatableObject
{
    [Range(3, 30)] public required int Goal { get; init; }
    [Range(1, 500)] public required int MostRounds { get; init; }
    [Range(5, 600)] public required int OfferSeconds { get; init; }
    [Range(5, 100)] public required int Bank { get; init; }
    [Range(1, 50)] public required int MostHand { get; init; }
    public required int[] RoadCost { get; init; }
    public required int[] VillageCost { get; init; }
    public required int[] TownCost { get; init; }
    public required int[] CardCost { get; init; }
    [Range(2, 72)] public required int Roads { get; init; }
    [Range(2, 54)] public required int Villages { get; init; }
    [Range(0, 54)] public required int Towns { get; init; }
    [Range(1, 72)] public required int LongestFrom { get; init; }
    [Range(1, 50)] public required int GuardsFrom { get; init; }
    [Range(0, 10)] public required int AwardPoints { get; init; }
    public required Dictionary<string, int> Cards { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var (name, cost) in new[] { ("roadCost", RoadCost), ("villageCost", VillageCost), ("townCost", TownCost), ("cardCost", CardCost) })
            if (cost.Length != 5 || cost.Any(n => n < 0) || cost.Sum() == 0) yield return new($"{name} 는 0 이상의 수 다섯 개이고, 모두 0일 수는 없습니다");
        if (!Cards.Keys.Order().SequenceEqual(["gather", "guard", "harvest", "roads", "treasure"]) || Cards.Values.Any(n => n < 0))
            yield return new("cards 에는 guard · treasure · roads · harvest · gather 의 장수(0 이상)가 있어야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class CornerBlocksRules
{
    [Range(0, 200)] public required int AllBonus { get; init; }
    [Range(0, 200)] public required int LastOneBonus { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class JanggiRules : IValidatableObject
{
    [Range(20, 2000)] public required int MostMoves { get; init; }
    public required Dictionary<char, int> Worth { get; init; }
    [Range(0, 50)] public required double Komi { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Worth.Keys.Order().SequenceEqual("CEGHPR") || Worth.Values.Any(n => n < 0)) yield return new("worth 에는 R · C · H · E · G · P 의 점수(0 이상)가 있어야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class GoRules
{
    [Range(0, 50)] public required double Komi { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class SudokuRules : IValidatableObject
{
    public required int[] Givens { get; init; }
    [Range(0, 600)] public required int PenaltySeconds { get; init; }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        // 답이 하나뿐인 문제에는 숫자가 17개 이상 있어야 한다
        if (Givens.Length != 3 || Givens.Any(n => n is < 17 or > 80)) yield return new("givens 는 17 이상 80 이하의 수 세 개여야 합니다");
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ParkingEscapeRules
{
    [Range(1, 20)] public required int Stages { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class PinballDrawRules
{
    [Range(0, 60_000)] public required int CountdownMs { get; init; }
    [Range(0, 60_000)] public required int LingerMs { get; init; }
    [Range(0.05, 1)] public required double SlowRate { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class LadderDrawRules
{
    [Range(500, 60_000)] public required int RideMs { get; init; }
    [Range(0, 60_000)] public required int LingerMs { get; init; }
    [Range(5, 3600)] public required int PickSeconds { get; init; }
    [Range(0, 100)] public required int RungPercent { get; init; }
}

internal static class PerPlayers
{
    /// <summary>사람 수마다 값이 하나씩 있고 모두 범위 안인지.</summary>
    internal static bool Ok(Dictionary<int, int> values, int fewest, int most, int min, int max)
        => values.Keys.Order().SequenceEqual(Enumerable.Range(fewest, most - fewest + 1)) && values.Values.All(v => v >= min && v <= max);
}
