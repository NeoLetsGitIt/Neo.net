using System.Data.Common;
using System.Text.RegularExpressions;
using MySqlConnector;

namespace Neo.Dba.Web.Dba;

/// <summary>
/// CommonDB.MySql. 인자는 information_schema 에서, 구역은 프로시저 본문에서 읽는다.
/// MySQL 의 인자에는 기본값이 없다: 모두 순서대로 넘기며 NULL 이 기본값이다. 기본값이 무엇인지는 스크립트의 주석에만 있어 빌드 때 넣어 둔 것을 읽는다.
/// </summary>
internal sealed partial class MySqlDialect : DbaDialect
{
    public override string DisplayName => "MySQL";

    public override string Client => "mysql";

    public override int DefaultCollectMinutes => 30;

    public override string Name(string canonical) => PostgreSqlDialect.Snake(canonical);

    public override string Parameter(string canonical) => "p_" + PostgreSqlDialect.Snake(canonical);

    public override DbConnection Connect(string connectionString, Action<string, bool> onMessage)
    {
        // performance_schema 에는 '0000-00-00' 이 들어 있는 열이 있다. TINYINT(1) 은 숫자 그대로 보여 준다
        var connection = new MySqlConnection(new MySqlConnectionStringBuilder(connectionString) { ConvertZeroDateTime = true, TreatTinyAsBoolean = false }.ConnectionString);
        connection.InfoMessage += (_, e) =>
        {
            foreach (var error in e.Errors) onMessage(error.Message, false);
        };
        return connection;
    }

    public override void AddText(DbCommand command, string name, string value)
        => ((MySqlCommand)command).Parameters.Add("@" + name, MySqlDbType.VarChar).Value = value;

    // 이름은 서버의 카탈로그에서 읽은 것만 문장에 들어간다. 값은 문자열로 넘기고 서버가 바꾼다
    public override void PrepareCall(DbCommand command, ProcedureInfo info, IReadOnlyCollection<KeyValuePair<string, string>> values)
    {
        if (values.FirstOrDefault(v => !info.Arguments.Contains(v.Key, StringComparer.OrdinalIgnoreCase)).Key is { } unknown)
            throw new ArgumentException($"없는 인자입니다: {unknown}", nameof(values));

        var arguments = info.Arguments.Select(name =>
        {
            if (values.FirstOrDefault(v => string.Equals(v.Key, name, StringComparison.OrdinalIgnoreCase)) is not { Key: not null, Value: var value }) return "NULL";
            AddText(command, name, value);
            return "@" + name;
        }).ToList();
        command.CommandText = $"CALL {info.Name}({string.Join(", ", arguments)})";
    }

    // 복제 서버에는 원본에서 점검한 기록도 넘어와 있으므로 이 서버의 것만 본다. 기록은 UTC 로 남는다. 화면에는 서버의 시간대로 보여 준다
    public override string HealthQuery => """
        SELECT DATE_FORMAT(MAX(check_time) + INTERVAL TIMESTAMPDIFF(SECOND, UTC_TIMESTAMP(), NOW()) SECOND, '%Y-%m-%d %H:%i:%s'), TIMESTAMPDIFF(MINUTE, MAX(check_time), UTC_TIMESTAMP(3)) FROM log_health_check WHERE server_name = CONCAT(@@hostname, ':', @@port);
        SELECT check_code, target_name, severity, verdict FROM log_health_check
        WHERE  run_id = (SELECT run_id FROM log_health_check WHERE server_name = CONCAT(@@hostname, ':', @@port) ORDER BY check_time DESC, health_check_id DESC LIMIT 1)
        ORDER  BY severity DESC, check_code, target_name;
        SELECT DATE_FORMAT(start_time + INTERVAL TIMESTAMPDIFF(SECOND, UTC_TIMESTAMP(), NOW()) SECOND, '%Y-%m-%d %H:%i:%s'), procedure_name, database_name, `action`, `status`, error_message
        FROM   log_maintenance WHERE `status` NOT IN ('SUCCESS', 'CHECKED') AND start_time > UTC_TIMESTAMP() - INTERVAL 7 DAY ORDER BY maintenance_log_id DESC LIMIT 20;
        """;

    public override string CollectCommand => "CALL usp_mon_collect_health(NULL, NULL, NULL, NULL)";

    public override string DescribeQuery => """
        SELECT p.PARAMETER_NAME, IF(p.DTD_IDENTIFIER = 'tinyint(1)', 'boolean', p.DTD_IDENTIFIER)
        FROM   information_schema.PARAMETERS AS p WHERE p.SPECIFIC_SCHEMA = DATABASE() AND p.SPECIFIC_NAME = @name AND p.ROUTINE_TYPE = 'PROCEDURE' ORDER BY p.ORDINAL_POSITION;
        SELECT r.ROUTINE_DEFINITION FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND r.ROUTINE_NAME = @name AND r.ROUTINE_TYPE = 'PROCEDURE';
        """;

    public override (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections)? Describe(string name, IReadOnlyList<ResultTable> tables)
    {
        if (tables[1].Rows.Count == 0) return null;

        var script = Script(name);
        var header = script[..Math.Max(0, script.IndexOf("\nBEGIN", StringComparison.Ordinal))];
        var help = HelpComment().Matches(header).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim(), StringComparer.Ordinal);
        var parameters = tables[0].Rows.Select(row => new ProcedureParameter(row[0]!, row[1]!, false, "NULL", help.GetValueOrDefault(row[0]!))).ToList();
        // 본문은 프로시저를 만든 계정이거나 SHOW_ROUTINE 권한이 있어야 보인다. 없으면 스크립트로 대신한다
        var sections = SectionTitle().Matches(tables[1].Rows[0][0] ?? script)
            .Select(m => new ProcedureSection(m.Groups[1].Value, m.Groups[2].Value.Replace("''", "'", StringComparison.Ordinal).Replace("DRILL:", "", StringComparison.Ordinal).Trim()))
            .DistinctBy(s => s.Code).ToList();
        return (parameters, sections);
    }

    private static string Script(string name)
    {
        var assembly = typeof(MySqlDialect).Assembly;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(r => r.StartsWith("MySql/", StringComparison.Ordinal) && r.EndsWith($"_{name}.sql", StringComparison.Ordinal));
        if (resource is null) return "";
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"ufn_perf_section_enabled\(p_section, '([^']+)'\) THEN\s+SELECT '[^']+' AS section, '((?:[^']|'')*)' AS title")]
    private static partial Regex SectionTitle();

    [GeneratedRegex(@"^[ \t]*IN[ \t]+(p_\w+)[ \t][^\r\n]*?--([^\r\n]+)", RegexOptions.Multiline)]
    private static partial Regex HelpComment();
}
