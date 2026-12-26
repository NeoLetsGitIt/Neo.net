using System.Diagnostics.CodeAnalysis;

namespace Neo.Core.Theming;

/// <summary>고를 수 있는 테마 목록: 프레임워크 테마 + (있으면) 서비스 폴더의 테마.</summary>
public sealed class NeoThemeCatalog
{
    /// <summary>설정이 없을 때 쓰는 테마.</summary>
    public const string DefaultName = "gallery";

    private const string EmbeddedPrefix = "Neo.Themes.";
    private readonly Dictionary<string, NeoTheme> _themes;

    private NeoThemeCatalog(Dictionary<string, NeoTheme> themes) => _themes = themes;

    /// <summary>프레임워크 테마만.</summary>
    public static NeoThemeCatalog BuiltIn { get; } = new(LoadEmbedded());

    public IReadOnlyCollection<NeoTheme> Themes => _themes.Values;

    public NeoTheme Default => _themes[DefaultName];

    /// <summary>폴더의 *.json 테마를 더한 목록 (파일 이름 = 테마 이름, 같은 이름이면 폴더가 이긴다). 폴더가 없으면 그대로.</summary>
    public NeoThemeCatalog WithDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return this;
        var themes = new Dictionary<string, NeoTheme>(_themes, StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            themes[name] = NeoTheme.Parse(name, File.ReadAllText(file));
        }

        return new NeoThemeCatalog(themes);
    }

    public bool TryGet(string? name, [NotNullWhen(true)] out NeoTheme? theme)
    {
        theme = null;
        return !string.IsNullOrWhiteSpace(name) && _themes.TryGetValue(name.Trim(), out theme);
    }

    /// <summary>이름의 테마. 비었거나 없는 이름이면 기본 테마.</summary>
    public NeoTheme GetOrDefault(string? name) => TryGet(name, out var theme) ? theme : Default;

    private static Dictionary<string, NeoTheme> LoadEmbedded()
    {
        var assembly = typeof(NeoThemeCatalog).Assembly;
        var themes = new Dictionary<string, NeoTheme>(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(EmbeddedPrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(resource[EmbeddedPrefix.Length..]);
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            themes[name] = NeoTheme.Parse(name, reader.ReadToEnd());
        }

        return themes;
    }
}
