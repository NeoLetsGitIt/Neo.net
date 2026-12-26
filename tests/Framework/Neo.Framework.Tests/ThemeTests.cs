using System.Globalization;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Theming;
using Neo.Web;

namespace Neo.Framework.Tests;

/// <summary>
/// 화면 테마 (docs/ARCHITECTURE.md §6.7). 테마를 더하거나 고치면 <see cref="Generated_client_files_are_up_to_date"/> 가 실패하므로
/// NEO_UPDATE_THEMES=1 로 이 테스트를 한 번 돌려 clients 의 파일을 갱신한다.
/// </summary>
public sealed class ThemeTests
{
    public static TheoryData<string> ThemeFiles()
    {
        var data = new TheoryData<string>();
        foreach (var directory in new[] { "src/Framework/Core/Neo.Core/Theming/Themes", "samples/Board/Neo.Board.Server/Themes" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), directory), "*.json"))
                data.Add(Path.GetRelativePath(RepositoryRoot(), file).Replace('\\', '/'));
        }

        return data;
    }

    [Fact]
    public void Gallery_is_the_default()
    {
        Assert.Equal("gallery", NeoThemeCatalog.BuiltIn.Default.Name);
        Assert.Equal("gallery", NeoThemeCatalog.BuiltIn.GetOrDefault("없는-테마").Name);
        Assert.Equal("play", NeoThemeCatalog.BuiltIn.GetOrDefault(" Play ").Name);
    }

    /// <summary>글자가 바탕에서 읽히는지 (WCAG AA 4.5:1). 새 테마의 색을 고르다 놓치기 쉬운 것.</summary>
    [Theory, MemberData(nameof(ThemeFiles))]
    public void Text_is_readable_on_its_background(string file)
    {
        var theme = NeoTheme.Parse(Path.GetFileNameWithoutExtension(file), File.ReadAllText(Path.Combine(RepositoryRoot(), file)));
        var pairs = new List<(string Text, string Background)>();
        foreach (var background in new[] { "background", "surface" })
            pairs.AddRange(new[] { "text", "muted", "primary", "success", "warning", "danger" }.Select(text => (text, background)));
        pairs.AddRange([("text", "surface-sunken"), ("muted", "surface-sunken")]);
        pairs.AddRange([("on-primary", "primary"), ("on-primary", "primary-hover"), ("on-accent", "accent"), ("on-coral", "coral"), ("on-danger", "danger")]);
        pairs.AddRange(new[] { "common", "rare", "epic", "legendary" }.Select(r => ("on-rarity", $"rarity-{r}")));

        var unreadable = pairs.Select(p => (p.Text, p.Background, Ratio: Contrast(theme.Colors[p.Text], theme.Colors[p.Background])))
            .Where(p => p.Ratio < 4.5)
            .Select(p => string.Create(CultureInfo.InvariantCulture, $"{p.Text} / {p.Background} = {p.Ratio:0.00}"));
        Assert.Empty(unreadable);
    }

    [Fact]
    public void A_theme_with_a_missing_or_wrong_color_says_which()
    {
        var json = File.ReadAllText(Path.Combine(RepositoryRoot(), "src/Framework/Core/Neo.Core/Theming/Themes/gallery.json"));
        var missing = Assert.Throws<InvalidOperationException>(() => NeoTheme.Parse("mine", json.Replace("\"on-coral\"", "\"on-corral\"", StringComparison.Ordinal)));
        Assert.Contains("mine", missing.Message, StringComparison.Ordinal);
        Assert.Contains("on-coral", missing.Message, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => NeoTheme.Parse("mine", json.Replace("#e0dfdf", "gray", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Theme_css_follows_the_configuration_without_a_restart()
    {
        await using var app = await StartAsync();
        var client = app.GetTestClient();

        var first = await client.GetAsync("/neo/theme.css");
        Assert.Equal("text/css", first.Content.Headers.ContentType?.MediaType);
        var css = await first.Content.ReadAsStringAsync();
        Assert.Contains("--neo-theme: gallery;", css, StringComparison.Ordinal);
        Assert.Contains("fonts/gowun-batang-korean-700-normal.woff2", css, StringComparison.Ordinal);
        Assert.DoesNotContain("bagel", css, StringComparison.Ordinal);   // 쓰지 않는 글꼴은 넣지 않는다

        var again = new HttpRequestMessage(HttpMethod.Get, "/neo/theme.css");
        again.Headers.IfNoneMatch.Add(first.Headers.ETag!);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(again)).StatusCode);

        // appsettings 저장 · CommonDB 설정 다시 읽기와 같은 변경 알림
        app.Configuration["Neo:Theme:Name"] = "day";
        app.Configuration["Neo:Theme:DarkName"] = "night";
        ((IConfigurationRoot)app.Configuration).Reload();
        css = await client.GetStringAsync("/neo/theme.css");
        Assert.Contains("--neo-theme: day;", css, StringComparison.Ordinal);
        Assert.Contains("@media (prefers-color-scheme: dark)", css, StringComparison.Ordinal);
        Assert.Contains("--neo-theme: night;", css, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_theme_font_can_be_downloaded()
    {
        await using var app = await StartAsync();
        var client = app.GetTestClient();
        foreach (var theme in NeoThemeCatalog.BuiltIn.Themes)
        {
            app.Configuration["Neo:Theme:Name"] = theme.Name;
            ((IConfigurationRoot)app.Configuration).Reload();
            var css = await client.GetStringAsync("/neo/theme.css");
            foreach (var family in theme.DisplayFonts.Concat(theme.TextFonts))
                Assert.Contains($"font-family: \"{family}\";", css, StringComparison.Ordinal);
            foreach (var url in css.Split("url(\"").Skip(1).Select(x => x[..x.IndexOf('"')]))
                Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/neo/" + url)).StatusCode);
        }
        Assert.Contains("--bs-body-bg: var(--neo-color-background)", await client.GetStringAsync("/neo/bootstrap.css"), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/neo/fonts/none.woff2")).StatusCode);
    }

    [Fact]
    public async Task A_service_can_add_its_own_theme_file()
    {
        var root = Directory.CreateTempSubdirectory("neo-theme-");
        try
        {
            var themes = root.CreateSubdirectory("Themes").FullName;
            File.Copy(Path.Combine(RepositoryRoot(), "src/Framework/Core/Neo.Core/Theming/Themes/play.json"), Path.Combine(themes, "party.json"));
            await using var app = await StartAsync(root.FullName, ("Neo:Theme:Name", "party"));
            Assert.Contains("--neo-theme: party;", await app.GetTestClient().GetStringAsync("/neo/theme.css"), StringComparison.Ordinal);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task An_unknown_theme_name_shows_the_default()
    {
        await using var app = await StartAsync(null, ("Neo:Theme:Name", "galery"));
        Assert.Contains("--neo-theme: gallery;", await app.GetTestClient().GetStringAsync("/neo/theme.css"), StringComparison.Ordinal);
    }

    /// <summary>웹의 기본값(tokens.css)과 Expo 의 테마 목록(themes.g.ts)은 테마 JSON 에서 만든다.</summary>
    [Fact]
    public void Generated_client_files_are_up_to_date()
    {
        var files = new Dictionary<string, string>
        {
            ["clients/packages/ui/src/tokens.css"] = TokensCss(),
            ["clients/packages/neo-react-native/src/themes.g.ts"] = ThemesTs(),
        };
        foreach (var (relative, expected) in files)
        {
            var path = Path.Combine(RepositoryRoot(), relative);
            if (Environment.GetEnvironmentVariable("NEO_UPDATE_THEMES") == "1")
            {
                File.WriteAllText(path, expected);
                continue;
            }
            Assert.True(File.Exists(path) && File.ReadAllText(path).ReplaceLineEndings("\n") == expected,
                $"{relative} 이 테마 파일과 다릅니다. NEO_UPDATE_THEMES=1 dotnet test tests/Framework/Neo.Framework.Tests --filter ThemeTests 로 갱신하세요.");
        }
    }

    private static string TokensCss() => $$"""
        /*
         * 기본 테마({{NeoThemeCatalog.DefaultName}})의 디자인 토큰. 자동 생성 — 직접 고치지 않는다 (ThemeTests, 원본은 Neo.Core/Theming/Themes).
         * 실행 중에는 서버의 /neo/theme.css (설정 Neo:Theme:Name) 가 이 값을 덮는다. :where 라 우선순위가 가장 낮다.
         */
        :where(:root) {
        {{NeoThemeCatalog.BuiltIn.Default.ToCssDeclarations().TrimEnd('\n')}}
        }

        """.ReplaceLineEndings("\n");

    private static string ThemesTs()
    {
        var names = new[] { "background", "surface", "surface-sunken", "text", "muted", "border", "primary", "primary-hover", "on-primary", "accent", "on-accent", "success", "warning", "danger", "on-danger" };
        var ts = new StringBuilder("// 자동 생성 — 직접 고치지 않는다 (ThemeTests, 원본은 Neo.Core/Theming/Themes).\n\nexport interface NeoTheme {\n  name: string;\n  label: string;\n  dark: boolean;\n  radius: number;\n  buttonRadius: number;\n  colors: {\n");
        foreach (var name in names) ts.Append("    ").Append(Camel(name)).Append(": string;\n");
        ts.Append("  };\n}\n\nexport const defaultTheme = \"").Append(NeoThemeCatalog.DefaultName).Append("\";\n\nexport const themes: readonly NeoTheme[] = [\n");
        foreach (var theme in NeoThemeCatalog.BuiltIn.Themes)
        {
            ts.Append(CultureInfo.InvariantCulture, $"  {{\n    name: \"{theme.Name}\",\n    label: \"{theme.Label}\",\n    dark: {(theme.IsDark ? "true" : "false")},\n    radius: {theme.Radius["md"]},\n    buttonRadius: {theme.Radius["button"]},\n    colors: {{\n");
            foreach (var name in names) ts.Append(CultureInfo.InvariantCulture, $"      {Camel(name)}: \"{theme.Colors[name]}\",\n");
            ts.Append("    },\n  },\n");
        }
        return ts.Append("];\n").ToString();
    }

    private static string Camel(string name)
        => string.Concat(name.Split('-').Select((part, i) => i == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));

    private static double Contrast(string a, string b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private static double Luminance(string color)
    {
        double Channel(int start)
        {
            var c = int.Parse(color.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static async Task<WebApplication> StartAsync(string? contentRoot = null, params (string Key, string Value)[] settings)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = contentRoot });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(settings.Select(s => KeyValuePair.Create(s.Key, (string?)s.Value)));
        builder.AddNeoWeb();
        var app = builder.Build();
        app.UseNeoWeb();
        await app.StartAsync();
        return app;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Neo.net.sln"))) return directory.FullName;
        }

        throw new InvalidOperationException("저장소 루트(Neo.net.sln)를 찾지 못했습니다.");
    }
}
