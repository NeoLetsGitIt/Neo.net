using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Neo.Dba.Web.Dba;

/// <summary>CommonDB.SQLServer. 인자의 기본값 · 설명 · 구역은 프로시저 본문에서 읽는다.</summary>
internal sealed partial class SqlServerDialect : DbaDialect
{
    public override string DisplayName => "SQL Server";

    public override string Client => "SSMS 나 sqlcmd";

    public override int DefaultCollectMinutes => 0;   // Agent 작업(uspMonInstallJobs)이 점검한다

    public override string Name(string canonical) => canonical;

    public override string Parameter(string canonical) => "@" + canonical;

    public override DbConnection Connect(string connectionString, Action<string, bool> onMessage)
    {
        var connection = new SqlConnection(connectionString);
        connection.InfoMessage += (_, e) =>
        {
            foreach (SqlError line in e.Errors)
            {
                if (line.Number is 5701 or 5703 or 8153) continue;   // DB · 언어 변경 알림, 집계의 NULL 경고
                onMessage(line.Message, true);
            }
        };
        return connection;
    }

    // 값은 문자열로 넘기고 형 변환은 서버에 맡긴다 (bit '1', int '30', datetime2 '2026-01-02 03:04')
    public override void AddText(DbCommand command, string name, string value)
        => ((SqlCommand)command).Parameters.Add(name, SqlDbType.NVarChar, -1).Value = value;

    public override void PrepareCall(DbCommand command, ProcedureInfo info, IReadOnlyCollection<KeyValuePair<string, string>> values)
    {
        command.CommandText = "dbo." + info.Name;
        command.CommandType = CommandType.StoredProcedure;
        foreach (var (name, value) in values) AddText(command, name, value);
    }

    public override string HealthQuery => """
        DECLARE @run UNIQUEIDENTIFIER, @time DATETIME2(3);
        SELECT TOP (1) @run = RunID, @time = CheckTime FROM dbo.LogHealthCheck WHERE CheckCode <> 'MONITOR' ORDER BY CheckTime DESC, HealthCheckID DESC;
        SELECT CONVERT(NVARCHAR(19), @time, 120), DATEDIFF(MINUTE, @time, SYSDATETIME());
        SELECT CheckCode, TargetName, Severity, Verdict FROM dbo.LogHealthCheck WHERE RunID = @run AND CheckTime = @time ORDER BY Severity DESC, CheckCode, TargetName;
        SELECT TOP (20) CONVERT(NVARCHAR(19), StartTime, 120), ProcedureName, DatabaseName, Action, Status, ErrorMessage
        FROM dbo.LogMaintenance WHERE Status <> 'SUCCESS' AND StartTime > DATEADD(DAY, -7, SYSDATETIME()) ORDER BY MaintenanceLogID DESC;
        """;

    public override string CollectCommand => "EXEC dbo.uspMonCollectHealth";

    public override string DescribeQuery => """
        SELECT	p.name, t = TYPE_NAME(p.user_type_id)
        FROM	sys.parameters AS p
        WHERE	p.object_id = OBJECT_ID(N'dbo.' + @name) AND p.parameter_id > 0 AND p.is_output = 0
        ORDER BY p.parameter_id;
        SELECT	OBJECT_DEFINITION(OBJECT_ID(N'dbo.' + @name)), IIF(OBJECT_ID(N'dbo.' + @name) IS NULL, 0, 1);
        """;

    public override (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections)? Describe(string name, IReadOnlyList<ResultTable> tables)
    {
        if (tables[1].Rows[0][1] == "0") return null;

        var source = tables[1].Rows[0][0] ?? "";
        var described = DescribeHeader(source);
        var parameters = tables[0].Rows
            .Select(row => described.GetValueOrDefault(row[0]!) is { } d ? d with { Name = row[0]!, Type = row[1]! } : new ProcedureParameter(row[0]!, row[1]!, false, null, null))
            .ToList();
        return (parameters, Sections(source));
    }

    public override (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections) Describe(ScriptObject script)
        => ([.. DescribeHeader(script.Source).Values.Select(p => p with { Type = p.Type.Split('(')[0].ToLowerInvariant() })], Sections(script.Source));

    private static List<ProcedureSection> Sections(string source)
        => SectionTitle().Matches(source).Select(m => new ProcedureSection(m.Groups[1].Value, Tidy(m.Groups[2].Value))).DistinctBy(s => s.Code).ToList();

    // 제목 뒤에 변수가 이어 붙는 PRINT 는 괄호가 닫히기 전에 끊긴다: "Query Store 상위 (최근 " → "Query Store 상위"
    private static string Tidy(string title)
    {
        var open = title.LastIndexOf('(');
        if (open > title.LastIndexOf(')')) title = title[..open];
        return title.Replace("DRILL:", "", StringComparison.Ordinal).Trim(' ', '/', '-', ':');
    }

    /// <summary>CREATE PROCEDURE 와 AS 사이의 인자 선언에서 기본값과 주석을 읽는다.</summary>
    internal static Dictionary<string, ProcedureParameter> DescribeHeader(string source)
    {
        var found = new Dictionary<string, ProcedureParameter>(StringComparer.OrdinalIgnoreCase);
        var header = Header().Match(source);
        if (!header.Success) return found;
        foreach (Match m in Declaration().Matches(header.Groups[1].Value))
        {
            var help = m.Groups["help"].Value.Trim();
            found[m.Groups["name"].Value] = new ProcedureParameter(m.Groups["name"].Value, m.Groups["type"].Value, !m.Groups["default"].Success,
                m.Groups["default"].Success ? m.Groups["default"].Value : null, help.Length == 0 ? null : help);
        }

        return found;
    }

    [GeneratedRegex(@"CREATE\s+(?:OR\s+ALTER\s+)?PROCEDURE\s+\S+(.*?)^\s*AS\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Header();

    [GeneratedRegex(@"^[ \t]*(?<name>@\w+)[ \t]+(?<type>\w+(?:\([^)]*\))?)[ \t]*(?:=[ \t]*(?<default>N?'(?:[^']|'')*'|[^\s,]+))?[ \t]*(?:OUTPUT)?[ \t]*,?[ \t]*(?:--(?<help>[^\r\n]*))?\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Declaration();

    // "=== [A] 제목" 만 구역이다. "===== [05] …" 는 프로시저 전체의 제목. 동적 SQL 안에서는 따옴표가 두 개다
    [GeneratedRegex(@"PRINT\s*\(?\s*N'{1,2}=== \[([A-Z0-9]+)\] (?!건너뜀)([^'=]*)")]
    private static partial Regex SectionTitle();
}
