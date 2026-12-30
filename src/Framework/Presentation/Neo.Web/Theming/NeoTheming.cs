using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using Neo.Core.Theming;
using Neo.Web.Versioning;

namespace Neo.Web.Theming;

/// <summary>
/// 설정의 "Neo:Theme" 섹션 (appsettings · 환경 변수 Neo__Theme__Name · CommonDB 설정 /Neo/Theme/Name).
/// <code>"Theme": { "Name": "gallery" }</code>
/// </summary>
public sealed class NeoThemeOptions
{
    public const string SectionName = "Neo:Theme";

    /// <summary>테마 이름: gallery(기본) · play · studio · neon-rain · day · night, 또는 서비스 Themes 폴더의 파일 이름.</summary>
    public string Name { get; set; } = NeoThemeCatalog.DefaultName;

    /// <summary>기기가 어두운 화면일 때 쓸 테마 (예: Name=day, DarkName=night). 비우면 늘 Name.</summary>
    public string? DarkName { get; set; }

    /// <summary>서비스 전용 테마 폴더 (콘텐츠 루트 기준). *.json 이 테마, Fonts/*.woff2 가 글꼴. 시작할 때 읽는다.</summary>
    public string Path { get; set; } = "Themes";
}

/// <summary>설정에서 고른 테마를 CSS 로 만든다.</summary>
public sealed partial class NeoThemeStyles
{
    private const string FontPrefix = "Neo.Fonts.";
    private const string LatinRange = "U+0-FF, U+131, U+152-153, U+2BB-2BC, U+2C6, U+2DA, U+2DC, U+2000-206F, U+20AC, U+2122, U+2191, U+2193, U+2212, U+2215";
    private const string KoreanRange = "U+1100-11FF, U+3000-30FF, U+3130-318F, U+AC00-D7A3, U+FF00-FFEF";

    private readonly IOptionsMonitor<NeoThemeOptions> _options;
    private readonly ILogger<NeoThemeStyles> _logger;
    private readonly SortedDictionary<string, Func<Stream>> _fonts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, bool> _warned = new(StringComparer.OrdinalIgnoreCase);

    public NeoThemeStyles(IOptionsMonitor<NeoThemeOptions> options, IHostEnvironment environment, ILogger<NeoThemeStyles> logger)
    {
        _options = options;
        _logger = logger;

        var directory = System.IO.Path.Combine(environment.ContentRootPath, options.CurrentValue.Path);
        Catalog = NeoThemeCatalog.BuiltIn.WithDirectory(directory);

        var assembly = typeof(NeoThemeStyles).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(FontPrefix, StringComparison.Ordinal)))
            _fonts[name[FontPrefix.Length..]] = () => assembly.GetManifestResourceStream(name)!;
        var fonts = System.IO.Path.Combine(directory, "Fonts");
        if (Directory.Exists(fonts))
        {
            foreach (var file in Directory.EnumerateFiles(fonts, "*.woff2"))
                _fonts[System.IO.Path.GetFileName(file)] = () => File.OpenRead(file);
        }
    }

    public NeoThemeCatalog Catalog { get; }

    /// <summary>지금 설정된 테마. 없는 이름이면 기본 테마로 보여 주고 경고를 한 번 남긴다 (설정 실수로 화면이 멈추지 않게).</summary>
    public NeoTheme Current => Find(_options.CurrentValue.Name) ?? Catalog.Default;

    /// <summary>:root 변수와 이 테마가 쓰는 글꼴. 글꼴 주소는 이 CSS 기준 상대 경로(fonts/…)다.</summary>
    public string Render()
    {
        var theme = Current;
        var dark = Find(_options.CurrentValue.DarkName);

        var css = new StringBuilder();
        var families = theme.DisplayFonts.Concat(theme.TextFonts).Concat(dark?.DisplayFonts ?? []).Concat(dark?.TextFonts ?? []);
        foreach (var family in families.Distinct(StringComparer.Ordinal))
            AppendFontFaces(css, family);
        css.Append(":root {\n").Append(theme.ToCssDeclarations()).Append("}\n");
        if (dark is not null)
            css.Append("@media (prefers-color-scheme: dark) {\n  :root {\n").Append(dark.ToCssDeclarations("    ")).Append("  }\n}\n");
        return css.ToString();
    }

    public Stream? OpenFont(string file) => _fonts.TryGetValue(file, out var open) ? open() : null;

    private NeoTheme? Find(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        if (Catalog.TryGet(name, out var theme)) return theme;
        if (_warned.TryAdd(name, true))
            _logger.LogWarning("테마 '{Theme}' 이 없습니다. 쓸 수 있는 이름: {Themes}", name, string.Join(", ", Catalog.Themes.Select(t => t.Name)));
        return null;
    }

    private void AppendFontFaces(StringBuilder css, string family)
    {
        var slug = family.ToLowerInvariant().Replace(' ', '-');
        foreach (var file in _fonts.Keys)
        {
            var match = FontFile().Match(file);
            if (!match.Success || match.Groups["slug"].Value != slug) continue;
            css.Append("@font-face {\n")
                .Append("  font-family: \"").Append(family).Append("\";\n")
                .Append("  src: url(\"fonts/").Append(file).Append("\") format(\"woff2\");\n")
                .Append("  font-weight: ").Append(match.Groups["weight"].Value).Append(";\n")
                .Append("  font-display: swap;\n")
                .Append("  unicode-range: ").Append(match.Groups["subset"].Value == "latin" ? LatinRange : KoreanRange).Append(";\n}\n");
        }
    }

    [GeneratedRegex(@"^(?<slug>[a-z0-9-]+)-(?<subset>latin|korean)-(?<weight>\d{3})-normal\.woff2$", RegexOptions.ExplicitCapture)]
    private static partial Regex FontFile();
}

public static class NeoThemingExtensions
{
    public static IServiceCollection AddNeoTheming(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<NeoThemeOptions>(configuration.GetSection(NeoThemeOptions.SectionName));
        services.AddSingleton<NeoThemeStyles>();
        return services;
    }

    /// <summary>
    /// GET /neo/theme.css — 설정된 테마의 CSS 변수(--neo-*)와 글꼴. 화면은 이 파일 하나를 link 로 넣는다 (Blazor 는 &lt;NeoThemeLinks /&gt;).
    /// 매번 확인하고(no-cache) 그대로면 304 라서, 설정을 바꾸면 새로 고침만으로 바뀐다. UseNeoWeb 이 부른다.
    /// </summary>
    public static IEndpointRouteBuilder MapNeoTheme(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/neo").AllowAnonymous().DisableRateLimiting().AllowAnyClientVersion().ExcludeFromDescription();

        group.MapGet("theme.css", (NeoThemeStyles styles, HttpContext http) => Css(http, Encoding.UTF8.GetBytes(styles.Render())));

        // Bootstrap 화면(Blazor · MVC)을 테마 변수에 맞추는 CSS
        var bootstrap = ReadBootstrapCss();
        group.MapGet("bootstrap.css", (HttpContext http) => Css(http, bootstrap));

        group.MapGet("fonts/{file}", (string file, NeoThemeStyles styles, HttpContext http) =>
        {
            if (styles.OpenFont(file) is not { } font) return Results.NotFound();
            http.Response.Headers[HeaderNames.CacheControl] = "public, max-age=2592000";
            return Results.File(font, "font/woff2");
        });

        return endpoints;
    }

    private static IResult Css(HttpContext http, byte[] css)
    {
        http.Response.Headers[HeaderNames.CacheControl] = "no-cache";
        var tag = new EntityTagHeaderValue($"\"{Convert.ToHexStringLower(SHA256.HashData(css).AsSpan(0, 8))}\"");
        return Results.File(css, "text/css; charset=utf-8", entityTag: tag);
    }

    private static byte[] ReadBootstrapCss()
    {
        using var stream = typeof(NeoThemingExtensions).Assembly.GetManifestResourceStream("Neo.Theming.bootstrap.css")!;
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
