using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Neo.Core.Theming;

/// <summary>
/// 화면 테마 하나 (색 · 모서리 · 두께 · 그림자 · 글꼴). 테마는 JSON 파일 하나이고, 웹(CSS 변수) · Blazor · MAUI · Expo 가 모두 이 값을 쓴다.
/// 기본 테마는 이 어셈블리의 Theming/Themes/*.json, 서비스 전용 테마는 서비스의 Themes/*.json (docs/ARCHITECTURE.md §6.7).
/// </summary>
public sealed class NeoTheme
{
    /// <summary>모든 테마가 가져야 하는 색. 이름은 디자인 시스템의 토큰 이름과 같다.</summary>
    public static readonly IReadOnlyList<string> RequiredColors =
    [
        "ground", "surface", "surface-sunken", "ink", "ink-muted", "line",
        "primary", "primary-edge", "on-primary", "accent", "accent-edge", "on-accent", "coral", "on-coral",
        "success", "danger", "danger-edge", "on-danger",
        "rarity-common", "rarity-rare", "rarity-epic", "rarity-legendary", "on-rarity",
    ];

    /// <summary>화면 코드가 쓰는 이름 → 토큰 (앞에서부터 있는 것). 예: --neo-color-text 는 ink.</summary>
    private static readonly (string Alias, string[] Sources)[] Aliases =
    [
        ("background", ["ground"]),
        ("text", ["ink"]),
        ("muted", ["ink-muted"]),
        ("border", ["line"]),
        ("primary-hover", ["primary-hover", "primary-edge"]),
        ("warning", ["warning", "rarity-legendary"]),
    ];

    private static readonly string[] RadiusNames = ["sm", "md", "lg", "full", "button"];

    private NeoTheme(string name, JsonElement root)
    {
        Name = name;
        Label = root.TryGetProperty("label", out var label) ? label.GetString() ?? name : name;
        IsDark = Text(root, "scheme") switch
        {
            "light" => false,
            "dark" => true,
            var other => throw new FormatException($"scheme 은 light 또는 dark 여야 합니다: '{other}'"),
        };

        var colors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var color in Property(root, "colors").EnumerateObject())
        {
            var value = color.Value.GetString() ?? "";
            if (value.Length != 7 || value[0] != '#' || !value.AsSpan(1).ContainsOnlyHex())
                throw new FormatException($"색 '{color.Name}' 은 #rrggbb 여야 합니다: '{value}'");
            colors[color.Name] = value.ToLowerInvariant();
        }
        var missing = RequiredColors.Where(c => !colors.ContainsKey(c)).ToList();
        if (missing.Count > 0) throw new FormatException($"색이 빠졌습니다: {string.Join(", ", missing)}");
        foreach (var (alias, sources) in Aliases)
            colors[alias] = colors[sources.First(colors.ContainsKey)];
        Colors = colors;

        var radius = Property(root, "radius");
        Radius = RadiusNames.ToDictionary(n => n, n => Property(radius, n).GetInt32(), StringComparer.Ordinal);
        EdgeDepth = Property(root, "edgeDepth").GetInt32();
        Shadow = CssValue(Text(root, "shadow"));

        var fonts = Property(root, "fonts");
        DisplayFonts = Fonts(fonts, "display");
        TextFonts = Fonts(fonts, "text");
        DisplayWeight = Property(fonts, "displayWeight").GetInt32();
    }

    /// <summary>설정에 쓰는 이름 (파일 이름과 같다). 예: gallery</summary>
    public string Name { get; }

    public string Label { get; }

    public bool IsDark { get; }

    /// <summary>토큰 이름과 별칭(background · text · muted · border · primary-hover · warning) → #rrggbb.</summary>
    public IReadOnlyDictionary<string, string> Colors { get; }

    /// <summary>sm · md · lg · full · button → px.</summary>
    public IReadOnlyDictionary<string, int> Radius { get; }

    /// <summary>버튼 아래쪽 두께(px). 0 이면 평평한 버튼.</summary>
    public int EdgeDepth { get; }

    /// <summary>떠 있는 요소의 CSS box-shadow.</summary>
    public string Shadow { get; }

    public IReadOnlyList<string> DisplayFonts { get; }

    public IReadOnlyList<string> TextFonts { get; }

    public int DisplayWeight { get; }

    /// <summary>테마 JSON 을 읽는다. 빠진 값 · 잘못된 색이 있으면 어느 테마의 무엇인지 알리는 InvalidOperationException.</summary>
    public static NeoTheme Parse(string name, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return new NeoTheme(name, document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            throw new InvalidOperationException($"테마 '{name}' 을 읽지 못했습니다: {ex.Message}", ex);
        }
    }

    /// <summary>CSS 선언 묶음 (선택자 없이). 모든 이름은 --neo- 로 시작한다.</summary>
    public string ToCssDeclarations(string indent = "  ")
    {
        var css = new StringBuilder();
        void Add(string property, string value) => css.Append(indent).Append(property).Append(": ").Append(value).Append(";\n");

        Add("color-scheme", IsDark ? "dark" : "light");
        Add("--neo-theme", Name);
        foreach (var (name, value) in Colors) Add($"--neo-color-{name}", value);
        foreach (var name in RadiusNames) Add($"--neo-radius-{name}", Px(Radius[name]));
        Add("--neo-radius", Px(Radius["md"]));
        Add("--neo-edge-depth", Px(EdgeDepth));
        Add("--neo-shadow-float", Shadow);
        Add("--neo-font-display", FontStack(DisplayFonts));
        Add("--neo-font-display-weight", DisplayWeight.ToString(CultureInfo.InvariantCulture));
        Add("--neo-font-text", FontStack(TextFonts));
        return css.ToString();
    }

    private static string Px(int value) => value.ToString(CultureInfo.InvariantCulture) + "px";   // 0 도 단위를 붙인다 (calc 에서 쓴다)

    private static string FontStack(IEnumerable<string> families)
        => string.Join(", ", families.Select(f => $"\"{f}\"").Concat(["system-ui", "sans-serif"]));

    private static JsonElement Property(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value : throw new FormatException($"'{name}' 이 없습니다.");

    private static string Text(JsonElement element, string name) => Property(element, name).GetString() ?? "";

    private static List<string> Fonts(JsonElement element, string name)
        => Property(element, name).EnumerateArray().Select(x => CssValue(x.GetString() ?? "")).ToList();

    private static string CssValue(string value)
        => value.AsSpan().IndexOfAny(";{}\"<\\") < 0 ? value : throw new FormatException($"쓸 수 없는 문자가 있습니다: '{value}'");
}

internal static class HexSpanExtensions
{
    public static bool ContainsOnlyHex(this ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }

        return true;
    }
}
