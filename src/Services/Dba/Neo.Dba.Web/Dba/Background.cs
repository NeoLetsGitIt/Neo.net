namespace Neo.Dba.Web.Dba;

public enum BackgroundKind { Heading, Text, Bullet }

/// <param name="Text">`이렇게` 감싼 것은 코드로 보여 준다.</param>
public sealed record BackgroundLine(BackgroundKind Kind, string Text)
{
    /// <summary>글과 코드가 번갈아 나온다. 홀수 번째가 코드.</summary>
    public IReadOnlyList<string> Pieces => Text.Split('`');
}

/// <summary>
/// 기능마다의 배경지식 (Dba/Background/{SQL Server 기준 이름}.md). "## 제목", "- 항목", 문단만 쓴다.
/// "### SQL Server" · "### PostgreSQL" · "### MySQL, MariaDB" 아래는 다음 "##" 까지 그 DB 에서만 보인다.
/// </summary>
public static class Background
{
    public static IReadOnlyList<BackgroundLine> Read(DbaServer server, string name)
    {
        if (ProcedureCatalog.Canonical(server, name) is not { } canonical) return [];
        using var stream = typeof(Background).Assembly.GetManifestResourceStream($"Background/{canonical}.md");
        if (stream is null) return [];
        using var reader = new StreamReader(stream);

        var product = DbaDialect.Of(server).DisplayName;
        var lines = new List<BackgroundLine>();
        var visible = true;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                visible = line[4..].Split(',', StringSplitOptions.TrimEntries).Contains(product);
                if (visible) lines.Add(new(BackgroundKind.Heading, product + " 에서"));
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                visible = true;
                lines.Add(new(BackgroundKind.Heading, line[3..]));
            }
            else if (visible && line.StartsWith("- ", StringComparison.Ordinal)) lines.Add(new(BackgroundKind.Bullet, line[2..]));
            else if (visible && line.Length > 0) lines.Add(new(BackgroundKind.Text, line));
        }

        return lines;
    }
}
