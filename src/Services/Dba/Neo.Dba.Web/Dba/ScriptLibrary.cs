using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Neo.Dba.Web.Dba;

/// <param name="Notes">스크립트 맨 앞의 설명 주석 (-- 를 뗀 것).</param>
public sealed record ScriptObject(string Name, string Source, string Notes);

/// <summary>
/// 빌드 때 넣어 둔 CommonDB 스크립트. 서버에 연결하지 않아도, 서버에 CommonDB 가 없어도 프로시저의 인자와 본문을 알 수 있다.
/// </summary>
public sealed partial class ScriptLibrary
{
    private static readonly ConcurrentDictionary<DbaEngine, ScriptLibrary> Loaded = new();
    private readonly Dictionary<string, ScriptObject> _objects = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _tables = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);

    public static ScriptLibrary Of(DbaEngine engine) => Loaded.GetOrAdd(engine, e => new ScriptLibrary(e));

    private ScriptLibrary(DbaEngine engine)
    {
        var assembly = typeof(ScriptLibrary).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(r => r.EndsWith(".sql", StringComparison.Ordinal)))
        {
            var (folder, file) = resource.LastIndexOf('/') is var at and > 0 ? (resource[..at], resource[(at + 1)..^4]) : ("", resource);
            if (folder == $"Standalone/{engine}") _overrides[file] = Read(resource);
            else if (folder == engine.ToString())
            {
                var text = Read(resource);
                var notes = string.Join('\n', Leading().Match(text).Groups[1].Value.Split('\n').Where(l => l.StartsWith("--", StringComparison.Ordinal)).Select(l => l[2..].TrimEnd()));
                foreach (Match m in (engine switch { DbaEngine.SqlServer => SqlServerObject(), DbaEngine.PostgreSql => PostgreSqlObject(), _ => MySqlObject() }).Matches(text))
                    _objects[m.Groups["name"].Value] = new ScriptObject(m.Groups["name"].Value, m.Value, notes);
            }
            else if (folder == engine + "/schema")
            {
                foreach (Match m in Table().Matches(Read(resource))) _tables[m.Groups["name"].Value] = m.Value;
            }
        }

        string Read(string resource)
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            return reader.ReadToEnd().ReplaceLineEndings("\n");
        }
    }

    public ScriptObject? Find(string name) => _objects.GetValueOrDefault(name);

    /// <summary>CommonDB 의 것을 그대로 옮길 수 없어 따로 쓴 단독 쿼리. {{인자}} 자리에 값이 들어간다.</summary>
    public string? Override(string name) => _overrides.GetValueOrDefault(name);

    /// <summary><paramref name="source"/> 가 쓰는 함수 · 프로시저와 테이블. 쓰이는 것이 먼저 나온다.</summary>
    public (IReadOnlyList<ScriptObject> Objects, IReadOnlyList<string> Tables) Dependencies(string source, string? self = null)
    {
        var objects = new List<ScriptObject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tables = new List<string>();
        if (self is not null) seen.Add(self);
        Visit(source);
        return (objects, tables);

        void Visit(string text)
        {
            foreach (Match m in Word().Matches(Comment().Replace(text, "")))
            {
                if (!seen.Contains(m.Value) && _objects.TryGetValue(m.Value, out var found) && IsCall(text, m.Value))
                {
                    seen.Add(m.Value);
                    Visit(found.Source);
                    objects.Add(found);
                }
                else if (_tables.TryGetValue(m.Value, out var table) && seen.Add(m.Value)) tables.Add(table);
            }
        }

        // 문자열에 이름만 들어 있는 것('usp_maint_backup')은 부르는 것이 아니다
        static bool IsCall(string text, string name) => Regex.IsMatch(text, $@"(?<!')\b{name}\b(?!')");
    }

    [GeneratedRegex(@"\A\uFEFF?(?:DELIMITER //\n)?((?:--[^\n]*\n)*)")]
    private static partial Regex Leading();

    [GeneratedRegex(@"^CREATE PROCEDURE \[dbo\]\.\[(?<name>\w+)\].*?^END$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex SqlServerObject();

    [GeneratedRegex(@"^CREATE OR REPLACE FUNCTION (?<name>\w+)\(.*?^\$\$;", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex PostgreSqlObject();

    [GeneratedRegex(@"^CREATE (?:OR REPLACE )?(?:PROCEDURE|FUNCTION) (?<name>\w+)\(.*?^END(?=//)", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex MySqlObject();

    [GeneratedRegex(@"^CREATE TABLE (?<name>\w+) \(.*?^\)[^;]*;", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Table();

    [GeneratedRegex(@"\b(?:usp|ufn|log)_\w+")]
    private static partial Regex Word();

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex Comment();
}
