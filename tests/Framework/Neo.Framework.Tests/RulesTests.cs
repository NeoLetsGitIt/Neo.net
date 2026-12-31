using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Configuration;
using Neo.Core.Localization;
using Neo.Web;

namespace Neo.Framework.Tests;

/// <summary>업무 값 파일(rules.json): 설명을 읽고, 잘못된 값을 항목 이름으로 알리고, 환경 변수가 이긴다.</summary>
public sealed class RulesTests : IDisposable
{
    public sealed class ShopRules : IValidatableObject
    {
        public CoinRules Coins { get; init; } = new();
        public List<Step> Steps { get; init; } = [];
        public Dictionary<string, Step> Named { get; init; } = [];

        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
        {
            if (Steps.Sum(s => s.Chance) > 1) yield return new("steps: 확률의 합이 1을 넘습니다");
        }
    }

    public sealed class CoinRules
    {
        [Range(0.0, 1.0)] public double SellRate { get; init; }
    }

    public sealed class Step
    {
        [Range(0.0, 1.0)] public double Chance { get; init; }
    }

    private const string Good = """
        {
          // 코인
          "coins": { "sellRate": 0.4 },
          "steps": [ { "chance": 0.5 }, { "chance": 0.25 } ],
          "named": { "a": { "chance": 1 } }
        }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("neo-rules-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    private static ShopRules Read(string json) => NeoRules.Read<ShopRules>(new MemoryStream(Encoding.UTF8.GetBytes(json)), "shop.json");

    private WebApplicationBuilder Builder(string json, params string[] args)
    {
        File.WriteAllText(Path.Combine(_root, "rules.json"), json);
        return WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = _root, Args = args });
    }

    [Fact]
    public void Wrong_values_are_all_reported_by_name()
    {
        Assert.Equal(0.4, Read(Good).Coins.SellRate);
        var error = Assert.Throws<InvalidOperationException>(() => Read("""{ "coins": { "sellRate": -3 }, "steps": [ { "chance": 0.5 }, { "chance": 0.75 } ], "named": { "a": { "chance": 2 } } }"""));
        Assert.Equal("""
            shop.json 의 값이 잘못되었습니다.
            - coins.sellRate: 0 이상 1 이하여야 합니다 (지금 -3)
            - named.a.chance: 0 이상 1 이하여야 합니다 (지금 2)
            - steps: 확률의 합이 1을 넘습니다
            """.ReplaceLineEndings("\n"), error.Message);
        Assert.Contains("shop.json", Assert.Throws<InvalidOperationException>(() => Read("{ 잘못 }")).Message);
    }

    [Fact]
    public void The_server_reads_the_file_and_settings_win_over_it()
    {
        var builder = Builder(Good, "--Rules:Coins:SellRate=0.7");
        var rules = builder.AddNeoRules<ShopRules>();
        Assert.Equal((0.7, 0.25), (rules.Coins.SellRate, rules.Steps[1].Chance));
        Assert.Same(rules, builder.Build().Services.GetRequiredService<ShopRules>());
    }

    [Fact]
    public void The_server_does_not_start_with_a_wrong_or_unknown_value()
    {
        Assert.Contains("coins.sellRate: 0 이상 1 이하", Assert.Throws<InvalidOperationException>(() => Builder(Good, "--Rules:Coins:SellRate=9").AddNeoRules<ShopRules>()).Message);
        Assert.Contains("sellRat", Assert.Throws<InvalidOperationException>(() => Builder("""{ "coins": { "sellRat": 0.4 } }""").AddNeoRules<ShopRules>()).Message);
    }

    [Fact]
    public void Text_catalogs_can_have_comments()
    {
        NeoText.AddJson("ko", "{ // 단추\n \"rules.test\": \"저장\", }");
        Assert.Equal("저장", NeoText.Get("rules.test"));
    }
}
