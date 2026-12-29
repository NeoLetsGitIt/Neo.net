using System.Data.Common;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;

namespace Neo.Dba.Web.Dba;

/// <summary>
/// CommonDB.PostgreSQL. 인자와 기본값은 카탈로그에서, 구역은 함수 본문에서 읽는다.
/// PostgreSQL 은 인자 선언의 주석을 남기지 않으므로 설명만 빌드 때 넣어 둔 스크립트에서 읽는다.
/// </summary>
internal sealed partial class PostgreSqlDialect : DbaDialect
{
    public override string DisplayName => "PostgreSQL";

    public override string Client => "psql";

    public override int DefaultCollectMinutes => 30;

    public override string Name(string canonical) => Snake(canonical);

    public override string Parameter(string canonical) => "p_" + Snake(canonical);

    /// <summary>uspPerfTempDb → usp_perf_temp_db</summary>
    internal static string Snake(string name) => Upper().Replace(name, m => (m.Index == 0 ? "" : "_") + m.Value.ToLowerInvariant());

    public override DbConnection Connect(string connectionString, Action<string, bool> onMessage)
    {
        var connection = new NpgsqlConnection(connectionString);
        connection.Notice += (_, e) => onMessage(e.Notice.MessageText, false);
        return connection;
    }

    public override void AddText(DbCommand command, string name, string value)
        => ((NpgsqlCommand)command).Parameters.AddWithValue(name, NpgsqlDbType.Text, value);

    // 이름과 형은 서버의 카탈로그에서 읽은 것만 문장에 들어간다. 값은 문자열로 넘기고 서버가 바꾼다 ('1' → boolean 도 된다)
    public override void PrepareCall(DbCommand command, ProcedureInfo info, IReadOnlyCollection<KeyValuePair<string, string>> values)
    {
        var arguments = new List<string>();
        foreach (var (name, value) in values)
        {
            var type = string.Equals(name, ExecuteParameter, StringComparison.OrdinalIgnoreCase)
                ? "boolean"
                : info.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Type ?? throw new ArgumentException($"없는 인자입니다: {name}", nameof(values));
            var lower = name.ToLowerInvariant();
            arguments.Add($"{lower} => CAST(@{lower} AS {type})");
            AddText(command, lower, value);
        }

        command.CommandText = $"SELECT * FROM {info.Name}({string.Join(", ", arguments)})";
    }

    public override string HealthQuery => """
        SELECT to_char(max(check_time), 'YYYY-MM-DD HH24:MI:SS'), floor(extract(epoch FROM clock_timestamp() - max(check_time)) / 60)::integer FROM log_health_check;
        SELECT check_code, target_name, severity, verdict FROM log_health_check
        WHERE  run_id = (SELECT run_id FROM log_health_check ORDER BY check_time DESC, health_check_id DESC LIMIT 1)
        ORDER  BY severity DESC, check_code, target_name;
        SELECT to_char(start_time, 'YYYY-MM-DD HH24:MI:SS'), procedure_name, database_name, action, status, error_message
        FROM   log_maintenance WHERE status <> 'SUCCESS' AND start_time > now() - interval '7 days' ORDER BY maintenance_log_id DESC LIMIT 20;
        """;

    public override string CollectCommand => "SELECT * FROM usp_mon_collect_health()";

    public override string DescribeQuery => """
        SELECT a.name, format_type(p.proargtypes[a.n - 1], NULL), pg_get_function_arg_default(p.oid, a.n::integer), a.n > p.pronargs - p.pronargdefaults
        FROM   pg_proc AS p CROSS JOIN LATERAL unnest(p.proargnames[1:p.pronargs]) WITH ORDINALITY AS a(name, n)
        WHERE  p.oid = (SELECT max(q.oid) FROM pg_proc AS q WHERE q.proname = @name AND pg_function_is_visible(q.oid))
        ORDER  BY a.n;
        SELECT p.prosrc FROM pg_proc AS p
        WHERE  p.oid = (SELECT max(q.oid) FROM pg_proc AS q WHERE q.proname = @name AND pg_function_is_visible(q.oid));
        """;

    public override (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections)? Describe(string name, IReadOnlyList<ResultTable> tables)
    {
        if (tables[1].Rows.Count == 0) return null;

        var help = Help(name);
        var parameters = tables[0].Rows
            .Select(row => new ProcedureParameter(row[0]!, row[1]!, row[3] == "0", row[2] is { } value ? TypeSuffix().Replace(value, "") : null, help.GetValueOrDefault(row[0]!)))
            .ToList();
        return (parameters, Sections(tables[1].Rows[0][0]!));
    }

    public override (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections) Describe(ScriptObject script)
    {
        var header = script.Source[..script.Source.IndexOf("\nRETURNS", StringComparison.Ordinal)];
        var parameters = Declaration().Matches(header)
            .Select(m => new ProcedureParameter(m.Groups["name"].Value, m.Groups["type"].Value.Trim(), !m.Groups["default"].Success,
                m.Groups["default"].Success ? m.Groups["default"].Value : null, m.Groups["help"].Success ? m.Groups["help"].Value.Trim() : null))
            .ToList();
        return (parameters, Sections(script.Source));
    }

    private static List<ProcedureSection> Sections(string source)
        => SectionTitle().Matches(source)
            .Select(m => new ProcedureSection(m.Groups[1].Value, m.Groups[2].Value.Replace("''", "'", StringComparison.Ordinal).Replace("DRILL:", "", StringComparison.Ordinal).Trim()))
            .DistinctBy(s => s.Code).ToList();

    private static Dictionary<string, string> Help(string name)
    {
        var assembly = typeof(PostgreSqlDialect).Assembly;
        // usp_maint_restore_test 는 usp_maint_restore 와 같은 파일에 있다
        var file = name == "usp_maint_restore_test" ? "usp_maint_restore" : name;
        var resource = assembly.GetManifestResourceNames().FirstOrDefault(r => r.StartsWith("PostgreSql/", StringComparison.Ordinal) && r.EndsWith($"_{file}.sql", StringComparison.Ordinal));
        if (resource is null) return [];
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        var source = reader.ReadToEnd();
        // 파일 하나에 함수가 여럿 있을 수 있다
        var start = source.IndexOf($"FUNCTION {name}(", StringComparison.Ordinal);
        var end = start < 0 ? -1 : source.IndexOf("\nRETURNS", start, StringComparison.Ordinal);
        return HelpComment().Matches(end < 0 ? "" : source[start..end]).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim(), StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^[ \t]*(?<name>p_\w+)[ \t]+(?<type>[a-z][a-z ]*?(?:\[\])?)[ \t]*(?:DEFAULT[ \t]+(?<default>'(?:[^']|'')*'|[^\s,]+))?[ \t]*,?[ \t]*(?:--(?<help>[^\r\n]*))?\r?$", RegexOptions.Multiline)]
    private static partial Regex Declaration();

    [GeneratedRegex("[A-Z]")]
    private static partial Regex Upper();

    // 'FULL'::text → 'FULL', NULL::integer → NULL, '10'::numeric → '10'
    [GeneratedRegex(@"::[a-z][a-z ]*(?:\([\d,]+\))?(?:\[\])?$")]
    private static partial Regex TypeSuffix();

    [GeneratedRegex(@"ufn_perf_run\(p_section, '([^']+)', '((?:[^']|'')*)'")]
    private static partial Regex SectionTitle();

    [GeneratedRegex(@"^[ \t]*(p_\w+)[ \t][^\r\n]*?--([^\r\n]+)", RegexOptions.Multiline)]
    private static partial Regex HelpComment();
}
