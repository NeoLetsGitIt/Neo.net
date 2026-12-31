using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace Neo.Client;

/// <summary>
/// 게임 · 앱 화면의 문구. 코드에는 키만 두고 글은 DLL 에 넣은 JSON({"키": "글"}, <c>//</c> 설명 가능)에 둔다 — 서버의 NeoText 와 같은 형식 · 같은 이름 규칙.
/// 엔진에 기대지 않으므로 Godot · Unity · 콘솔이 같이 쓴다.
/// <code>
/// // csproj: &lt;EmbeddedResource Include="localization/*.json" LogicalName="Neo.Localization.%(Filename)%(Extension)" WithCulture="false" /&gt;
/// internal static class Texts
/// {
///     private static readonly NeoClientText All = NeoClientText.FromEmbedded(typeof(Texts).Assembly);
///     public static string Get(string key, params object?[] args) => All.Get(key, args);
/// }
/// </code>
/// </summary>
public sealed class NeoClientText
{
    private const string Prefix = "Neo.Localization.";
    private static readonly JsonDocumentOptions Json = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private readonly Dictionary<string, Dictionary<string, string>> _catalogs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>지금 언어. 이 언어에 없는 글은 <see cref="DefaultLanguage"/> 에서 찾는다.</summary>
    public string Language { get; set; } = "ko";

    public string DefaultLanguage { get; set; } = "ko";

    /// <summary>기본 언어의 키 (빠진 문구를 찾는 테스트용).</summary>
    public IReadOnlyCollection<string> Keys => Catalog(DefaultLanguage).Keys;

    /// <summary>DLL 안의 <c>Neo.Localization.&lt;이름&gt;.&lt;언어&gt;.json</c> 을 모두 읽는다.</summary>
    public static NeoClientText FromEmbedded(Assembly assembly)
    {
        var texts = new NeoClientText();
        foreach (var name in assembly.GetManifestResourceNames())
        {
            var parts = name.Split('.');
            if (!name.StartsWith(Prefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.Ordinal) || parts.Length < 5) continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            texts.AddJson(parts[^2], reader.ReadToEnd());
        }

        return texts;
    }

    public void AddJson(string language, string json)
    {
        using var document = JsonDocument.Parse(json, Json);
        var catalog = Catalog(language);
        foreach (var entry in document.RootElement.EnumerateObject()) catalog[entry.Name] = entry.Value.GetString() ?? "";
    }

    /// <summary>문구. 없으면 null.</summary>
    public string? Find(string key)
        => Catalog(Language).TryGetValue(key, out var text) || Catalog(DefaultLanguage).TryGetValue(key, out text) ? text : null;

    /// <summary>문구. <c>{0}</c> 자리는 차례대로 채운다. 없으면 키가 그대로 보인다.</summary>
    public string Get(string key, params object?[] args)
    {
        var text = Find(key) ?? key;
        return args.Length == 0 ? text : string.Format(text, args);
    }

    private Dictionary<string, string> Catalog(string language)
        => _catalogs.TryGetValue(language, out var catalog) ? catalog : _catalogs[language] = new Dictionary<string, string>(StringComparer.Ordinal);
}
