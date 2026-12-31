using System.ComponentModel.DataAnnotations;
using Neo.Clicker.Contracts;
using Neo.Core.Localization;

namespace Neo.Clicker.Server;

/// <summary>업무 값 (rules.json).</summary>
public sealed class ClickerRules : IValidatableObject
{
    public ClickRules Click { get; init; } = new();

    /// <summary>물건 코드 → 가격.</summary>
    public Dictionary<string, long> Shop { get; init; } = [];

    public IEnumerable<ShopItemDto> Items => Shop.Select(i => new ShopItemDto(i.Key, ItemName(i.Key), i.Value)).OrderBy(i => i.Price);

    public static string ItemName(string code) => NeoText.Get("shop." + code);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Shop.Count == 0) yield return new("shop 에는 물건이 하나 이상 있어야 합니다");
        foreach (var (code, price) in Shop)
            if (price < 1) yield return new($"shop 의 {code}: 가격은 1 이상이어야 합니다");
    }

    public sealed class ClickRules
    {
        [Range(1, 1_000_000)] public int Gold { get; init; }
    }
}
