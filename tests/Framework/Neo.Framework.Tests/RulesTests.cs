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
        using var scope = builder.Build().Services.CreateScope();
        Assert.Same(rules, scope.ServiceProvider.GetRequiredService<ShopRules>());
    }

    [Fact]
    public void The_server_does_not_start_with_a_wrong_or_unknown_value()
    {
        Assert.Contains("coins.sellRate: 0 이상 1 이하", Assert.Throws<InvalidOperationException>(() => Builder(Good, "--Rules:Coins:SellRate=9").AddNeoRules<ShopRules>()).Message);
        Assert.Contains("sellRat", Assert.Throws<InvalidOperationException>(() => Builder("""{ "coins": { "sellRat": 0.4 } }""").AddNeoRules<ShopRules>()).Message);
    }

    [Fact]
    public void Files_are_read_again_while_running_and_only_when_all_are_right()
    {
        NeoText.AddJson("ko", """{ "reload.save": "저장", "reload.count": "{0}개" }""");
        var texts = Directory.CreateDirectory(Path.Combine(_root, "settings", "Localization")).FullName;
        void Text(string json) => File.WriteAllText(Path.Combine(texts, "shop.ko.json"), json);
        void Rules(string json) => File.WriteAllText(Path.Combine(_root, "settings", "rules.json"), json);

        Text("""{ "reload.save": "저장하기" }""");
        var builder = Builder(Good, "--Rules:Steps:1:Chance=0.1");
        builder.AddNeoRules<ShopRules>();
        builder.AddNeoTexts();
        var app = builder.Build();
        var (settings, file) = (app.Services.GetRequiredService<NeoSettings>(), app.Services.GetRequiredService<NeoRulesFile<ShopRules>>());
        using var before = app.Services.CreateScope();
        var old = before.ServiceProvider.GetRequiredService<ShopRules>();
        Assert.Equal("저장하기", NeoText.Get("reload.save"));
        Assert.Empty(settings.Reload().Applied);   // 고친 것이 없으면 바꾸지 않는다

        // 값은 맞고 글이 틀리면 둘 다 그대로
        Rules(Good.Replace("0.4", "0.6"));
        Text("""{ "reload.save": "보관 {0}", "reload.sav": "보관", "reload.count": "{0" }""");
        var wrong = settings.Reload();
        Assert.False(wrong.Succeeded);
        Assert.Equal(["shop.ko.json: reload.save: {0} 자리는 쓸 수 없습니다", "shop.ko.json: reload.sav: 없는 문구 코드입니다", "shop.ko.json: reload.count: 중괄호의 짝이 맞지 않습니다"],
            Assert.Single(wrong.Problems).Split('\n').Select(p => p.Replace("Localization: ", "")));
        Assert.Equal((0.4, "저장하기"), (file.Current.Coins.SellRate, NeoText.Get("reload.save")));

        // 글이 맞고 값이 틀려도 둘 다 그대로
        Text("""{ "reload.count": "모두 {0}개" }""");
        Rules(Good.Replace("0.4", "4"));
        Assert.Contains("rules.json", Assert.Single(settings.Reload().Problems));
        Rules("{ 잘못 }");
        Assert.StartsWith("rules.json: ", Assert.Single(settings.Reload().Problems));
        Assert.Equal("0개", NeoText.Get("reload.count", 0));

        // 검사만 하면 바꾸지 않고, 다시 읽으면 함께 바뀐다. 파일에서 지운 글은 처음 것으로 돌아가고 명령줄 값은 계속 이긴다
        Rules(Good.Replace("0.4", "0.6").Replace("0.25", "0.2"));
        Assert.Equal(["rules.json", "Localization"], settings.Check().Applied);
        Assert.Equal(0.4, file.Current.Coins.SellRate);
        Assert.Equal(["rules.json", "Localization"], settings.Reload().Applied);
        Assert.Equal((0.6, 0.1, "0.6"), (file.Current.Coins.SellRate, file.Current.Steps[1].Chance, app.Configuration["Rules:Coins:SellRate"]));
        Assert.Equal(("저장", "모두 3개"), (NeoText.Get("reload.save"), NeoText.Get("reload.count", 3)));

        // 앞서 시작한 요청은 쓰던 값, 새 요청은 새 값
        using var after = app.Services.CreateScope();
        Assert.Equal((0.4, 0.6), (old.Coins.SellRate, after.ServiceProvider.GetRequiredService<ShopRules>().Coins.SellRate));
    }

    [Fact]
    public async Task The_page_gets_edited_values_and_only_this_computer_can_reload()
    {
        void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_root, path))!);
            File.WriteAllText(Path.Combine(_root, path), text);
        }

        Write("wwwroot/app/settings.base.json", """{ "rules.json": { "goal": 5, "steps": [1, 2] }, "web.ko.json": { "save": "저장 {0}" } }""");
        Write("prompts/look.md", "최대 {max}개");
        var builder = Builder(Good, "--urls=http://127.0.0.1:0");
        builder.AddNeoRules<ShopRules>();
        builder.AddNeoWebSettings();
        await using var app = builder.Build();
        app.MapNeoSettings();
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<(int, string)> Reload(string query = "", params string[] headers)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, NeoSettingsEndpoints.ReloadRoute + query);
            foreach (var header in headers) request.Headers.Add(header, header == "Host" ? "shop.example" : "1.2.3.4");
            using var response = await http.SendAsync(request);
            return ((int)response.StatusCode, System.Text.RegularExpressions.Regex.Unescape(await response.Content.ReadAsStringAsync()));
        }

        Assert.Equal(404, (await Reload()).Item1);
        Assert.Equal(404, (await Reload("", NeoSettingsEndpoints.Header, "X-Forwarded-For")).Item1);
        Assert.Equal(404, (await Reload("", NeoSettingsEndpoints.Header, "Host")).Item1);
        Assert.Equal((200, """{"applied":[],"problems":[]}"""), await Reload("", NeoSettingsEndpoints.Header));
        using (var none = await http.GetAsync("app/settings.json")) Assert.Equal(System.Net.HttpStatusCode.NoContent, none.StatusCode);

        Write("settings/prompts/look.md", "최대 {max}개");   // 고치지 않은 사본은 달라진 것이 아니다
        Assert.Equal((200, """{"applied":[],"problems":[]}"""), await Reload("", NeoSettingsEndpoints.Header));

        Write("settings/web/app/rules.json", """{ "goal": "7", "steps": [1, "2"], "gaol": 7 }""");
        Write("settings/web/app/web.ko.json", """{ "save": "보관 {1}" }""");
        Write("settings/web/app/old.json", "{}");
        Write("settings/prompts/look.md", "최대 {most}개");
        var (status, wrong) = await Reload("", NeoSettingsEndpoints.Header);
        Assert.Equal(422, status);
        foreach (var expected in new[] { "rules.json: goal: 종류가 다릅니다 (수 이어야 하는데 글)", "rules.json: steps.1: 종류가", "rules.json: gaol: 모르는 항목", "web/app/web.ko.json: save: {1} 자리는", "prompts/look.md: {most} 자리는", "web/app/old.json: 지금 화면이" })
            Assert.Contains(expected, wrong);

        File.Delete(Path.Combine(_root, "settings/web/app/old.json"));
        Write("settings/web/app/rules.json", """{ "goal": 7, "steps": [1] // 고침\n }""".Replace("\\n", "\n"));
        Write("settings/web/app/web.ko.json", """{ "save": "보관 {0}" }""");
        Write("settings/prompts/look.md", "많아야 {max}개");
        Assert.Equal((200, """{"applied":["prompts","web/app"],"problems":[]}"""), await Reload("?check=true", NeoSettingsEndpoints.Header));
        Assert.Equal((200, """{"applied":["prompts","web/app"],"problems":[]}"""), await Reload("", NeoSettingsEndpoints.Header));
        Assert.Equal("""{"rules.json":{"goal":7,"steps":[1]},"web.ko.json":{"save":"보관 {0}"}}""", await http.GetStringAsync("app/settings.json"));
    }

    [Fact]
    public void Text_catalogs_can_have_comments()
    {
        NeoText.AddJson("ko", "{ // 단추\n \"rules.test\": \"저장\", }");
        Assert.Equal("저장", NeoText.Get("rules.test"));
    }
}
