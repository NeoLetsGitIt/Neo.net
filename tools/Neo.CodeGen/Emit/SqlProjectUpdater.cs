using System.Text;
using System.Text.RegularExpressions;

namespace Neo.CodeGen.Emit;

/// <summary>
/// 구형(SSDT) .sqlproj 의 &lt;Build Include&gt; 목록에서 생성 폴더 항목만 맞춘다.
/// 손으로 등록한 항목 · 서식 · 인코딩은 건드리지 않는다 (텍스트 단위로 줄을 넣고 뺀다).
/// </summary>
public static partial class SqlProjectUpdater
{
    [GeneratedRegex("""^(?<indent>[ \t]*)<Build Include="(?<path>[^"]+)"\s*/>[ \t]*\r?$""", RegexOptions.Multiline)]
    private static partial Regex BuildLine();

    /// <param name="projectText">.sqlproj 내용</param>
    /// <param name="generatedFolder">프로젝트 기준 생성 폴더 (예: Config\Generated)</param>
    /// <param name="generatedFiles">생성 폴더 안 파일 이름들 (예: ConfigServer.g.sql)</param>
    /// <returns>바뀐 내용 (바뀔 것이 없으면 입력 그대로)</returns>
    public static string Update(string projectText, string generatedFolder, IEnumerable<string> generatedFiles)
    {
        var folder = generatedFolder.Replace('/', '\\').TrimEnd('\\') + "\\";
        var wanted = generatedFiles.Select(f => folder + f.Replace('/', '\\')).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var newline = projectText.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        var matches = BuildLine().Matches(projectText).ToList();
        var existing = matches.Where(m => IsGenerated(m.Groups["path"].Value, folder)).Select(m => m.Groups["path"].Value).ToList();
        if (existing.Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(wanted, StringComparer.OrdinalIgnoreCase))
            return projectText;

        if (matches.Count == 0)
            throw new InvalidOperationException("프로젝트 파일에 <Build Include=\"…\" /> 항목이 없습니다 — 넣을 위치를 정할 수 없습니다.");

        // 1) 기존 생성 항목 줄을 지운다 (뒤에서부터 지워 위치가 밀리지 않게)
        var sb = new StringBuilder(projectText);
        foreach (var m in matches.Where(m => IsGenerated(m.Groups["path"].Value, folder)).OrderByDescending(m => m.Index))
        {
            var start = m.Index;
            var end = m.Index + m.Length;
            if (end < sb.Length && sb[end] == '\n') end++;
            sb.Remove(start, end - start);
        }

        // 2) 남은 마지막 Build 줄 뒤에 생성 항목을 넣는다 (그 줄의 들여쓰기를 따른다)
        var text = sb.ToString();
        var remaining = BuildLine().Matches(text).ToList();
        string indent;
        int insertAt;
        if (remaining.Count > 0)
        {
            var last = remaining[^1];
            indent = last.Groups["indent"].Value;
            insertAt = last.Index + last.Length;
            if (insertAt < text.Length && text[insertAt] == '\n') insertAt++;
        }
        else
        {
            // 모든 Build 항목이 생성 항목이었다면 첫 항목이 있던 자리에 넣는다
            indent = matches[0].Groups["indent"].Value;
            insertAt = matches[0].Index;
        }

        var lines = string.Concat(wanted.Select(p => $"{indent}<Build Include=\"{p}\" />{newline}"));
        return text.Insert(insertAt, lines);
    }

    private static bool IsGenerated(string path, string folder) => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>프로젝트에 다른 경로로 이미 등록된 파일 (손으로 쓴 같은 이름의 객체 등) 확인용: 등록된 모든 Build 경로.</summary>
    public static IReadOnlyList<string> BuildItems(string projectText)
        => [.. BuildLine().Matches(projectText).Select(m => m.Groups["path"].Value)];
}
