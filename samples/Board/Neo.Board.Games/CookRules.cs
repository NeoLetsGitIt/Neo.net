using System.ComponentModel.DataAnnotations;
using Neo.Core.Configuration;

namespace Neo.Board.Games;

/// <summary>요리 게임(samples/Cook)의 화면을 빌드할 때 쓴 파일들. 이 DLL 에 함께 들어 있다.</summary>
public static class CookFiles
{
    public static IReadOnlyDictionary<string, string> Shipped() => new Dictionary<string, string>
    {
        ["rules.json"] = Read("cook-rules.json"),
        ["cook.ko.json"] = Read("Neo.Localization.cook.ko.json"),
    };

    private static string Read(string name)
    {
        using var reader = new StreamReader(typeof(CookFiles).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}

/// <summary>요리 게임(samples/Cook)의 값 가운데 대전에 쓰는 것. 파일은 화면과 함께 쓰는 clients/apps/cook-web/rules.json 하나다. 잘못된 값이면 서버가 시작하지 않는다.</summary>
internal sealed class CookRules
{
    public CoinRules Coins { get; init; } = new();
    public DuelRules Duel { get; init; } = new();
    [MinLength(1)] public string[] Chains { get; init; } = [];
    [MinLength(1)] public Dictionary<string, string[]> Tools { get; init; } = [];
    [MinLength(1)] public Dictionary<string, string[]> Mixes { get; init; } = [];

    internal static CookRules Read(Stream json) => NeoRules.Read<CookRules>(json, "cook-web/rules.json");

    internal sealed class CoinRules
    {
        [Range(0, 100_000)] public int MixBonus { get; init; } = -1;
    }

    /// <summary>기본값은 모두 범위 밖이다 — 파일에 없으면 알린다.</summary>
    internal sealed class DuelRules : IValidatableObject
    {
        [Range(1, 20)] public int Goal { get; init; }
        [Range(1, 5)] public int OrderSlots { get; init; }
        [Range(0, 60)] public int CountdownSeconds { get; init; } = -1;
        [Range(10, 3600)] public int LimitSeconds { get; init; }
        [Range(0, 600)] public int GoneSeconds { get; init; } = -1;
        [Range(1, 1000)] public int MinWorth { get; init; }
        [MinLength(1)] public Step[] OrderWorth { get; init; } = [];

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (OrderWorth.FirstOrDefault()?.From != 0) yield return new("orderWorth 의 첫 줄은 from 이 0이어야 합니다");
            if (OrderWorth.Any(step => step.Max < MinWorth)) yield return new("orderWorth 의 max 가 minWorth 보다 작습니다");
        }
    }

    internal sealed record Step([property: Range(0, 100)] int From, [property: Range(8, 1000)] int Max);
}
