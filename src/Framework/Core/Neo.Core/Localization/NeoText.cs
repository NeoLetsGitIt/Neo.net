using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Neo.Core.Configuration;

namespace Neo.Core.Localization;

/// <summary>
/// 다국어 문자열 카탈로그. 사용자에게 보이는 메시지(검증·오류·메일·화면)를 현재 UI 문화권으로 돌려준다.
/// <list type="bullet">
/// <item>카탈로그: "키": "문자열" 형식의 JSON (문화권별 파일). 프레임워크 기본 메시지는 Neo.Core 에 내장(ko, en)</item>
/// <item>조회 순서: 현재 UI 문화권(en-US) → 상위 문화권(en) → 기본 문화권(ko) → 키 자체</item>
/// <item>인자: string.Format 자리표시자 {0}, {1} …</item>
/// </list>
/// DI 없이 어디서나(검증기, 도메인 규칙, ViewModel) 쓸 수 있도록 정적 클래스로 둔다.
/// 웹에서는 IStringLocalizer 로도 같은 카탈로그를 쓸 수 있다 (Neo.Web).
/// </summary>
public static partial class NeoText
{
    private const string EmbeddedPrefix = "Neo.Localization.";
    private static readonly JsonSerializerOptions Json = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Catalogs = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<Assembly, bool> LoadedAssemblies = new();

    /// <summary>파일에서 읽은 문구 (문화권 → 키 → 글). 등록된 문구를 이기고, 통째로 바꿔 끼운다.</summary>
    private static volatile Dictionary<string, Dictionary<string, string>> _overrides = new(StringComparer.OrdinalIgnoreCase);

    private static int _version;

    /// <summary>파일의 문구를 다시 읽을 때마다 커진다. 문구로 만들어 둔 것이 낡았는지 견준다.</summary>
    public static int Version => Volatile.Read(ref _version);

    static NeoText()
    {
        AddEmbedded(typeof(NeoText).Assembly);
    }

    /// <summary>찾는 문화권에 문자열이 없을 때 쓰는 문화권.</summary>
    public static string DefaultCulture { get; set; } = "ko";

    /// <summary>카탈로그가 있는 문화권 목록.</summary>
    public static IReadOnlyCollection<string> Cultures => Catalogs.Keys.Union(_overrides.Keys, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>현재 UI 문화권의 문자열. 없으면 기본 문화권, 그래도 없으면 키를 그대로 돌려준다.</summary>
    public static string Get(string key, params object?[] args) => Get(CultureInfo.CurrentUICulture, key, args);

    public static string Get(CultureInfo culture, string key, params object?[] args)
    {
        var value = Find(culture, key) ?? key;
        return args.Length == 0 ? value : string.Format(culture, value, args);
    }

    /// <summary>문자열을 찾는다 (없으면 null). 기본 문화권까지 거슬러 올라간다.</summary>
    public static string? Find(CultureInfo culture, string key)
    {
        var overrides = _overrides;
        foreach (var name in CultureChain(culture))
        {
            if (overrides.TryGetValue(name, out var file) && file.TryGetValue(key, out var text))
                return text;
            if (Catalogs.TryGetValue(name, out var catalog) && catalog.TryGetValue(key, out var value))
                return value;
        }

        return null;
    }

    /// <summary>해당 문화권에서 볼 수 있는 모든 문자열 (기본 문화권 값으로 빈 곳을 채움).</summary>
    public static IReadOnlyDictionary<string, string> All(CultureInfo culture)
    {
        var (result, overrides) = (new Dictionary<string, string>(StringComparer.Ordinal), _overrides);
        foreach (var name in CultureChain(culture).Reverse())
        {
            if (Catalogs.TryGetValue(name, out var catalog))
                foreach (var (key, value) in catalog) result[key] = value;
            if (overrides.TryGetValue(name, out var file))
                foreach (var (key, value) in file) result[key] = value;
        }

        return result;
    }

    /// <param name="overwrite">false 면 이미 있는 키는 그대로 둔다 (프레임워크 기본 문구: 등록 순서와 상관없이 서비스 문구가 이긴다).</param>
    public static void Add(string culture, IEnumerable<KeyValuePair<string, string>> entries, bool overwrite = true)
    {
        var catalog = Catalogs.GetOrAdd(culture, _ => new ConcurrentDictionary<string, string>(StringComparer.Ordinal));
        foreach (var (key, value) in entries)
        {
            if (overwrite) catalog[key] = value;
            else catalog.TryAdd(key, value);
        }
    }

    /// <summary>{"키": "문자열"} JSON 을 추가한다. 설명(//)을 쓸 수 있다 (기본: 같은 키는 덮어쓴다 → 서비스가 프레임워크 문구를 바꿀 수 있다).</summary>
    public static void AddJson(string culture, string json, bool overwrite = true)
        => Add(culture, JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json) ?? new Dictionary<string, string>(), overwrite);

    /// <summary>폴더의 "*.{문화권}.json" 파일을 모두 읽는다 (예: Resources/heroes.en.json).</summary>
    public static void AddJsonDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            if (CultureOf(Path.GetFileName(file)) is { } culture)
                AddJson(culture, File.ReadAllText(file));
        }
    }

    /// <summary>
    /// 폴더의 "*.{문화권}.json" 을 모두 읽고 검사한다. Apply 하면 등록된 문구 위에 덮는다 (파일에서 지운 문구는 등록된 것으로 돌아간다).
    /// 서버는 Neo.Web 의 AddNeoTexts 가 설정 폴더로 부른다.
    /// </summary>
    public static NeoSettings.Prepared PrepareOverrides(string directory)
    {
        var next = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        foreach (var path in Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json").Order(StringComparer.Ordinal) : Enumerable.Empty<string>())
        {
            var file = Path.GetFileName(path);
            if (CultureOf(file) is not { } culture) continue;
            try
            {
                var catalog = next.TryGetValue(culture, out var same) ? same : next[culture] = new(StringComparer.Ordinal);
                foreach (var (key, value) in JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), Json) ?? new())
                {
                    if (Problem(culture, key, value) is { } problem) problems.Add($"{file}: {key}: {problem}");
                    else if (Catalogs.TryGetValue(culture, out var own) && own.TryGetValue(key, out var text) && text == value) catalog.Remove(key);   // 고치지 않은 글
                    else catalog[key] = value;
                }
            }
            catch (JsonException e)
            {
                problems.Add($"{file}: {e.Message}");
            }
        }

        if (problems.Count > 0) throw new InvalidOperationException(string.Join('\n', problems));
        foreach (var culture in next.Where(c => c.Value.Count == 0).Select(c => c.Key).ToList()) next.Remove(culture);
        var now = _overrides;
        var changed = next.Count != now.Count || next.Any(c => !now.TryGetValue(c.Key, out var old) || old.Count != c.Value.Count || c.Value.Any(e => !old.TryGetValue(e.Key, out var text) || text != e.Value));
        return new(changed, () =>
        {
            _overrides = next;
            Interlocked.Increment(ref _version);
        });
    }

    /// <summary>코드가 찾지 않는 키, 코드가 채워 주지 않는 자리({0}, {이름})는 고치다 생긴 잘못이다.</summary>
    private static string? Problem(string culture, string key, string? value)
    {
        if (value is null) return "글이 없습니다";
        var known = Catalogs.TryGetValue(culture, out var own) && own.TryGetValue(key, out var text) ? text
            : Catalogs.Values.Select(c => c.GetValueOrDefault(key)).FirstOrDefault(v => v is not null);
        if (known is null) return "없는 문구 코드입니다";
        return SlotProblem(known, value);
    }

    /// <summary>고친 글에, 원래 글에 없어서 코드가 채워 주지 않는 자리가 있거나 중괄호의 짝이 맞지 않으면 까닭을 돌려준다.</summary>
    public static string? SlotProblem(string known, string value)
    {
        var slots = Slot().Matches(known).Select(m => m.Value).ToHashSet();
        if (Slot().Matches(value).FirstOrDefault(m => !slots.Contains(m.Value)) is { } extra) return $"{extra.Value} 자리는 쓸 수 없습니다";
        return Slot().Replace(value, "").AsSpan().ContainsAny('{', '}') && !Slot().Replace(known, "").AsSpan().ContainsAny('{', '}') ? "중괄호의 짝이 맞지 않습니다" : null;
    }

    /// <summary>원래 글에 없는 {이름} 자리. 이름이 아닌 중괄호(JSON 등)는 넘어간다.</summary>
    public static string? ExtraSlot(string known, string value)
    {
        var slots = NamedSlot().Matches(known).Select(m => m.Value).ToHashSet();
        return NamedSlot().Matches(value).FirstOrDefault(m => !slots.Contains(m.Value))?.Value;
    }

    [GeneratedRegex(@"\{[A-Za-z]\w*\}")]
    private static partial Regex NamedSlot();

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex Slot();

    /// <summary>
    /// 어셈블리에 포함된 카탈로그를 읽는다. 리소스 이름 규칙: "Neo.Localization.{이름}.{문화권}.json"
    /// (csproj: &lt;EmbeddedResource Include="Localization\*.json" LogicalName="Neo.Localization.%(Filename)%(Extension)" WithCulture="false" /&gt;
    ///  — WithCulture="false" 가 없으면 MSBuild 가 "*.ko.json" 을 위성 어셈블리(ko/*.resources.dll)로 옮겨 찾지 못한다)
    /// </summary>
    /// <param name="assembly">카탈로그가 들어 있는 어셈블리</param>
    /// <param name="overwrite">
    /// 프레임워크 패키지(예: Neo.Identity.Blazor 의 화면 문구)는 false — 서비스가 같은 키를 이미 넣었거나 나중에 넣어도 서비스 문구가 남는다.
    /// </param>
    public static void AddEmbedded(Assembly assembly, bool overwrite = true)
    {
        if (!LoadedAssemblies.TryAdd(assembly, true)) return;

        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(EmbeddedPrefix, StringComparison.Ordinal)))
        {
            if (CultureOf(name) is not { } culture) continue;
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            AddJson(culture, reader.ReadToEnd(), overwrite);
        }
    }

    private static IEnumerable<string> CultureChain(CultureInfo culture)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var c = culture; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            if (seen.Add(c.Name)) yield return c.Name;
        }

        if (seen.Add(DefaultCulture)) yield return DefaultCulture;
    }

    /// <summary>"heroes.en.json" → "en", "neo.ko-KR.json" → "ko-KR"</summary>
    private static string? CultureOf(string fileName)
    {
        var withoutExtension = fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? fileName[..^5] : null;
        var dot = withoutExtension?.LastIndexOf('.') ?? -1;
        return dot < 0 ? null : withoutExtension![(dot + 1)..];
    }
}
