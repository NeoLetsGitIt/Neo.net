using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Neo.Dba.Web.Dba;

/// <summary>
/// 화면의 기능을 CommonDB 가 없는 서버에서도 그대로 실행할 수 있는 스크립트로 만든다. 만든 것은 보여 주기만 하고 실행하지 않는다.
/// 프로시저 본문에서 만들므로 프로시저를 고치면 따라간다. 옮길 수 없는 것만 Dba/Standalone 에 따로 쓴다.
/// 지금 화면에서 고른 인자와 구역이 들어간다. 실행 여부는 언제나 "계획만"이다.
/// </summary>
public static partial class StandaloneQuery
{
    private const string Scratch = "neo_dba_temp";

    public static string Build(DbaServer server, ProcedureInfo info, IReadOnlyDictionary<string, string> values)
    {
        var library = ScriptLibrary.Of(server.Engine);
        var dialect = DbaDialect.Of(server);
        string Value(string name) => Literal(server.Engine, info.Parameters.FirstOrDefault(p => Same(p.Name, name)), values.FirstOrDefault(v => Same(v.Key, name)).Value);

        string body;
        if (library.Override(info.Name) is { } custom) body = Placeholder().Replace(custom, m => Value(m.Groups[1].Value));
        else
        {
            var script = library.Find(info.Name) ?? throw new InvalidOperationException($"스크립트가 없습니다: {info.Name}");
            var section = values.FirstOrDefault(v => Same(v.Key, dialect.Parameter("Section"))).Value;
            body = server.Engine switch
            {
                DbaEngine.SqlServer => SqlServer(script, info, Value, section, values),
                DbaEngine.PostgreSql => PostgreSql(library, script, info, Value, section),
                _ => MySql(library, script, info, Value, section),
            };
        }

        return $"-- {info.Title} · {dialect.DisplayName}\n-- CommonDB 가 없어도 {dialect.Client} 에서 그대로 실행할 수 있다.\n{body.Trim()}\n";
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>구역을 고르는 규칙 (CommonDB 의 ufnPerfSectionEnabled 와 같다).</summary>
    internal static bool Enabled(string? section, string code)
    {
        var drill = code is ['D', >= '0' and <= '9', ..];
        var chosen = section?.Replace(" ", "", StringComparison.Ordinal).Replace(';', ',').ToUpperInvariant();
        return chosen switch
        {
            null or "" => !drill,
            "ALL" => true,
            "DRILL" => drill,
            _ => chosen.Split(',').Contains(code),
        };
    }

    /// <summary>인자 값을 그 DB 의 상수로. 값이 없으면 기본값, 기본값도 없으면 NULL.</summary>
    internal static string Literal(DbaEngine engine, ProcedureParameter? parameter, string? value)
    {
        var type = parameter?.Type.ToLowerInvariant() ?? "";
        var pg = engine == DbaEngine.PostgreSql && type.Length > 0 ? "::" + type : "";
        if (string.IsNullOrEmpty(value)) return (parameter?.Default ?? "NULL") + pg;

        var number = !type.Contains("char") && !type.Contains("text") && !type.Contains("sysname") && Number().IsMatch(value);
        if (number && pg.Length == 0) return value;
        var text = value.Replace("'", "''", StringComparison.Ordinal);
        return engine switch
        {
            DbaEngine.SqlServer => $"N'{text}'",
            DbaEngine.PostgreSql => $"'{text}'{pg}",
            _ => $"'{text.Replace(@"\", @"\\", StringComparison.Ordinal)}'",
        };
    }

    private static string Dedent(string text, int size, char indent)
        => string.Join('\n', text.Split('\n').Select(l => l[Math.Min(size, l.Length - l.TrimStart(indent).Length)..].TrimEnd()));

    // ── SQL Server: 본문을 배치로 풀고, 부르는 프로시저와 기록 표는 임시 개체로 만든다 ─────────────────────

    private static string SqlServer(ScriptObject script, ProcedureInfo info, Func<string, string> value, string? section, IReadOnlyDictionary<string, string> values)
    {
        var sectioned = script.Source.Contains("@Section", StringComparison.Ordinal);
        if (info.Name == "uspPerfQueryStore" && string.IsNullOrWhiteSpace(section))
        {
            // 이 프로시저만 기본 구역이 다르다: 인자를 준 상세 구역이 저절로 들어간다
            section = "1,3,4,5,6,9,11,12";
            foreach (var (name, code) in new[] { ("@ObjectName", "7"), ("@QueryId", "8"), ("@PlanId", "10") })
                if (values.Any(v => Same(v.Key, name))) section += "," + code;
        }

        var main = SqlServerBody(script);
        if (sectioned) main = SqlServerSections(QueryStoreDefault().Replace(main, ""), section);
        var helpers = new StringBuilder();
        var temporary = new List<string>();
        AddHelpers(main);
        main = Localize(main, info.Name);

        var sql = new StringBuilder();
        if (temporary.Count > 0) sql.Append("DROP PROCEDURE IF EXISTS ").AppendJoin(", ", temporary.Select(t => "#" + t)).Append(";\n");
        var tables = TempTable().Matches(main).Select(m => m.Value).Distinct().ToList();
        foreach (var (table, columns) in SqlServerTables)
        {
            if (!main.Contains(table, StringComparison.Ordinal) && !helpers.ToString().Contains(table, StringComparison.Ordinal)) continue;
            tables.Add(table);
            helpers.Insert(0, $"CREATE TABLE {table} ({columns});\nGO\n");
        }

        if (main.Contains("#IgnoredWaitTypes", StringComparison.Ordinal)) tables.Add("#IgnoredWaitTypes");
        if (tables.Count > 0) sql.Append("DROP TABLE IF EXISTS ").AppendJoin(", ", tables.Distinct()).Append(";\n");
        if (sql.Length > 0) sql.Append("GO\n");
        if (helpers.Length > 0) sql.Append("\n-- 준비: 이 연결에만 있는 임시 프로시저와 표. 연결을 닫으면 사라진다\n").Append(helpers).Append('\n');

        var arguments = SqlServerDialect.DescribeHeader(script.Source).Values.Where(p => !Same(p.Name, "@Section")).ToList();
        if (arguments.Count > 0)
        {
            sql.Append("-- 인자\n");
            foreach (var p in arguments)
            {
                var execute = Same(p.Name, "@Execute");
                var help = execute ? "0 = 계획만, 1 = 실행. 계획을 먼저 확인한다" : p.Required && value(p.Name) == "NULL" ? "필수: 값을 넣는다" : p.Help;
                sql.Append(CultureInfo.InvariantCulture, $"DECLARE {p.Name} {p.Type} = {(execute ? "0" : value(p.Name))};{(help is null ? "" : "  -- " + help)}\n");
            }

            sql.Append('\n');
        }

        if (main.Contains("#IgnoredWaitTypes", StringComparison.Ordinal)) sql.Append(IgnoredWaitTypes()).Append("\n\n");
        return sql.Append(main.Trim('\n')).ToString();

        void AddHelpers(string text)
        {
            foreach (var name in new[] { "uspMaintDatabaseList", "uspMaintRunQueue", "uspMaintRestore" })
            {
                if (temporary.Contains(name) || !Regex.IsMatch(text, $@"\bdbo\.{name}\b")) continue;
                var source = LogTail().Replace(ScriptLibrary.Of(DbaEngine.SqlServer).Find(name)!.Source, "THROW;");
                temporary.Add(name);
                AddHelpers(source);
                helpers.Append(Localize(source.Replace($"[dbo].[{name}]", "#" + name, StringComparison.Ordinal), name)).Append("\nGO\n");
            }
        }

        static string Localize(string text, string self)
            => Helper().Replace(text.Replace("OBJECT_NAME(@@PROCID)", $"N'{self}'", StringComparison.Ordinal), "#$1").Replace("dbo.ufnPerfIgnoredWaitTypes()", "#IgnoredWaitTypes", StringComparison.Ordinal);
    }

    private static readonly (string Name, string Columns)[] SqlServerTables =
    [
        ("#LogMaintenance", """

            	MaintenanceLogID BIGINT IDENTITY(1,1) PRIMARY KEY, RunID UNIQUEIDENTIFIER, ProcedureName SYSNAME COLLATE DATABASE_DEFAULT, DatabaseName SYSNAME COLLATE DATABASE_DEFAULT,
            	ObjectName NVARCHAR(512) COLLATE DATABASE_DEFAULT NULL, Action VARCHAR(40) COLLATE DATABASE_DEFAULT, Detail NVARCHAR(4000) COLLATE DATABASE_DEFAULT NULL, Command NVARCHAR(MAX) COLLATE DATABASE_DEFAULT,
            	StartTime DATETIME2(3), EndTime DATETIME2(3) NULL, Status VARCHAR(20) COLLATE DATABASE_DEFAULT, ErrorNumber INT NULL, ErrorMessage NVARCHAR(4000) COLLATE DATABASE_DEFAULT NULL

            """),
        ("#LogHealthCheck", """

            	RunID UNIQUEIDENTIFIER, CheckTime DATETIME2(3), ServerName SYSNAME COLLATE DATABASE_DEFAULT, CheckCode VARCHAR(20) COLLATE DATABASE_DEFAULT,
            	TargetName NVARCHAR(400) COLLATE DATABASE_DEFAULT, Severity TINYINT, Verdict NVARCHAR(400) COLLATE DATABASE_DEFAULT, Value DECIMAL(18,2) NULL

            """),
    ];

    /// <summary>BEGIN … END 안쪽만. 오류를 기록하는 CATCH 는 뺀다 (배치에서는 오류가 그대로 보인다).</summary>
    private static string SqlServerBody(ScriptObject script)
    {
        var source = script.Source;
        var start = source.IndexOf("\nAS\nBEGIN\n", StringComparison.Ordinal) + "\nAS\nBEGIN\n".Length;
        var body = source[start..source.LastIndexOf("\nEND", StringComparison.Ordinal)] + "\n";
        body = ErrorVariables().Replace(body, "");
        body = Try().Replace(body, m => Dedent(m.Groups[1].Value, 1, '\t'));
        body = Dedent(body, 1, '\t');
        body = LastReturn().Replace(ReturnCode().Replace(body, "RETURN;"), "\n");
        return (body.Contains("@INIT_TRANCOUNT", StringComparison.Ordinal) ? "DECLARE @INIT_TRANCOUNT INT = @@TRANCOUNT;\n" : "") + body;
    }

    private static string SqlServerSections(string body, string? section)
    {
        // IF … BEGIN … END 한 덩어리, 앞의 설명 주석까지
        body = SqlServerBlock().Replace(body, m =>
        {
            if (!Enabled(section, m.Groups["code"].Value)) return "";
            return m.Groups["note"].Value + Dedent(m.Groups["body"].Value, 1, '\t');
        });
        // BEGIN 없이 문장 하나만 있는 것
        while (SqlServerSingle().Match(body) is { Success: true } m)
        {
            var end = StatementEnd(body, m.Index + m.Length);
            var keep = Enabled(section, m.Groups["code"].Value) ? m.Groups["note"].Value + body[(m.Index + m.Length)..end] : "";
            body = body[..m.Index] + keep + body[end..];
        }

        body = body.Replace("dbo.ufnPerfSectionEnabled(@Section, s.value) = 1", "1 = 1", StringComparison.Ordinal);
        body = SqlServerFlag().Replace(body, m => Enabled(section, m.Groups[1].Value) ? "1" : "0");
        return BlankLines().Replace(body, "\n\n");
    }

    /// <summary>문자열과 주석 밖의 첫 ';' 다음 줄.</summary>
    private static int StatementEnd(string text, int at)
    {
        for (; at < text.Length; at++)
        {
            if (text[at] == '\'') at = text.IndexOf('\'', at + 1);
            else if (text[at] == '-' && text[at + 1] == '-') at = text.IndexOf('\n', at);
            else if (text[at] == ';') return text.IndexOf('\n', at) + 1;
        }

        return text.Length;
    }

    private static string IgnoredWaitTypes()
    {
        var assembly = typeof(StandaloneQuery).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream("SqlServer/ufnPerfIgnoredWaitTypes.sql")!);
        var source = reader.ReadToEnd().ReplaceLineEndings("\n");
        return "-- 무해한(idle / background) 대기 유형: 통계에서 뺀다\nSELECT\tx.wait_type\nINTO\t#IgnoredWaitTypes\n" + Dedent(IgnoredValues().Match(source).Value, 1, '\t') + ";";
    }

    // ── PostgreSQL: 진단은 구역의 조회를 꺼내고, 나머지는 pg_temp 의 임시 함수로 만든다 ───────────────────

    private static string PostgreSql(ScriptLibrary library, ScriptObject script, ProcedureInfo info, Func<string, string> value, string? section)
    {
        // 표본을 모으느라 반복하는 것은 조회만으로 옮길 수 없다
        if (script.Source.Contains("ufn_perf_run(", StringComparison.Ordinal) && !script.Source.Contains("pg_sleep", StringComparison.Ordinal))
        {
            var sql = new StringBuilder();
            foreach (Match m in PostgreSqlSection().Matches(script.Source))
            {
                var code = m.Groups["code"].Value;
                if (!Enabled(section, code.Split('-')[0]) && !Enabled(section, code)) continue;
                var arguments = m.Groups["args"].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(a => value(a.Split("::")[0]) + "::text").ToList();
                var query = m.Groups["sql"].Value.Trim();
                query = PostgreSqlArgument().Replace(query, a => $"({arguments[int.Parse(a.Groups[1].Value, CultureInfo.InvariantCulture) - 1]})");
                var extension = m.Groups["ext"].Success ? $"  ({m.Groups["ext"].Value} 확장 필요)" : "";
                sql.Append(CultureInfo.InvariantCulture, $"\n-- [{code}] {m.Groups["title"].Value.Replace("''", "'", StringComparison.Ordinal)}{extension}\n");
                if (query.Contains("log_error", StringComparison.Ordinal))
                {
                    sql.Append("-- CommonDB 의 오류 기록을 보는 구역이라 CommonDB 가 없으면 서버의 로그 파일을 읽는다 목록을 본다 (logging_collector 가 켜져 있을 때). 내용은 pg_read_file 로 읽는다\n");
                    query = "SELECT name, size, modification FROM pg_ls_logdir() WHERE current_setting('logging_collector') = 'on' ORDER BY modification DESC LIMIT 10";
                }

                if (query.Contains("{checkpointer}", StringComparison.Ordinal))
                {
                    sql.Append("-- PostgreSQL 16 이하에는 pg_stat_checkpointer 가 없다: 그 줄을 '{}'::jsonb 로 바꾼다\n");
                    query = query.Replace("{checkpointer}", "\n  (SELECT to_jsonb(c) FROM pg_stat_checkpointer AS c)\n", StringComparison.Ordinal);
                }

                sql.Append(query).Append(";\n");
            }

            if (info.Name == "usp_perf_query_store" && Enabled(section, "10") && value("p_query_id") is var id && !id.StartsWith("NULL", StringComparison.Ordinal))
                sql.Append(CultureInfo.InvariantCulture, $"\n-- [10] 실행 계획: 아래에서 나온 문장 앞에 EXPLAIN (GENERIC_PLAN, VERBOSE) 를 붙여 실행한다 (16+, 문장은 실행되지 않는다)\nSELECT query FROM pg_stat_statements WHERE queryid = {id} LIMIT 1;\n");

            foreach (var extension in PostgreSqlSection().Matches(script.Source).Where(m => m.Groups["ext"].Success && sql.ToString().Contains($"({m.Groups["ext"].Value} 확장", StringComparison.Ordinal)).Select(m => m.Groups["ext"].Value).Distinct())
                sql.Insert(0, extension == "pg_buffercache"
                    ? "-- pg_buffercache 확장이 없으면 그 구역은 오류가 난다. 켜기: CREATE EXTENSION pg_buffercache;\n"
                    : $"-- {extension} 확장이 없으면 그 구역은 오류가 난다. 켜기: shared_preload_libraries 에 넣고 다시 시작한 뒤 CREATE EXTENSION {extension};\n");

            var text = IgnoredCall().Replace(sql.ToString(), $"({PostgreSqlIgnored(library)}) AS $1(wait_event_type, wait_event)");
            return Temporary(library, text, null);
        }

        var call = string.Join(",\n", info.Arguments.Select(a =>
            $"  {a} => " + (Same(a, "p_execute") ? "false" : Same(a, "p_record") && value(a).StartsWith("true", StringComparison.Ordinal) ? "false" : value(a))));
        var notes = info.Arguments.Any(a => Same(a, "p_execute")) ? "-- p_execute = false 는 계획만 보여 준다. status 가 MANUAL 인 명령은 직접 실행한다.\n" : "";
        return Temporary(library, $"\n{notes}SELECT * FROM {script.Name}(\n{call}\n);", script);
    }

    private static string Temporary(ScriptLibrary library, string text, ScriptObject? main)
    {
        var (objects, tables) = library.Dependencies(main is null ? text : main.Source, main?.Name);
        if (main is not null) objects = [.. objects, main];
        if (objects.Count == 0 && tables.Count == 0) return text;

        var sql = new StringBuilder("-- 준비: 이 연결에만 있는 임시 함수와 표 (pg_temp). 연결을 닫으면 사라진다\n");
        foreach (var table in tables)
        {
            var name = Word().Match(table["CREATE TABLE ".Length..]).Value;
            sql.Append(CultureInfo.InvariantCulture, $"DROP TABLE IF EXISTS pg_temp.{name};\n").Append(table.Replace("CREATE TABLE", "CREATE TEMP TABLE", StringComparison.Ordinal)).Append("\n\n");
        }

        foreach (var o in objects) sql.Append(o.Source).Append("\n\n");
        sql.Append(text.TrimStart('\n'));
        var names = string.Join('|', objects.Select(o => o.Name).OrderByDescending(n => n.Length));
        return names.Length == 0 ? sql.ToString() : Regex.Replace(sql.ToString(), $@"\b({names})\(", "pg_temp.$1(");
    }

    private static string PostgreSqlIgnored(ScriptLibrary library)
    {
        var source = library.Find("ufn_perf_ignored_wait_types")!.Source;
        return source[source.IndexOf("VALUES", StringComparison.Ordinal)..source.LastIndexOf(';', source.Length - 4)].Trim();
    }

    // ── MySQL · MariaDB: 진단은 구역의 조회를 꺼내고, 나머지는 잠깐 만들었다 지우는 DB 에서 부른다 ────────────

    private static string MySql(ScriptLibrary library, ScriptObject script, ProcedureInfo info, Func<string, string> value, string? section)
    {
        if (!script.Source.Contains("ufn_perf_section_enabled(", StringComparison.Ordinal)) return MySqlScratch(library, script, info, value);

        var body = script.Source[(script.Source.IndexOf("\n  END;\n\n", StringComparison.Ordinal) + "\n  END;\n\n".Length)..script.Source.LastIndexOf("\n  END;", StringComparison.Ordinal)] + "\n";
        body = MySqlSection().Replace(body, m =>
        {
            if (!Enabled(section, m.Groups["code"].Value)) return "";
            var query = m.Groups["body"].Value;
            var note = "";
            if (query.Contains("log_error", StringComparison.Ordinal))
            {
                note = "-- CommonDB 의 오류 기록을 보는 구역이라 CommonDB 가 없으면 서버의 오류 로그를 본다\n";
                query = library == ScriptLibrary.Of(DbaEngine.MySql)
                    ? "    SELECT LOGGED, PRIO, ERROR_CODE, SUBSYSTEM, DATA FROM performance_schema.error_log WHERE PRIO IN ('Error', 'Warning') AND LOGGED >= NOW() - INTERVAL 7 DAY ORDER BY LOGGED DESC LIMIT 100;\n"
                    : "    SELECT @@log_error AS error_log_file, @@datadir AS data_dir;   -- 이 파일을 서버에서 연다 (비어 있으면 systemd 로그: journalctl -u mariadb)\n";
            }

            return $"\n-- [{m.Groups["code"].Value}] {m.Groups["title"].Value.Replace("''", "'", StringComparison.Ordinal)}\n{note}{Dedent(query, 4, ' ')}";
        });
        body = Dedent(body, 2, ' ');
        body = Sleep().Replace(body, "DO SLEEP(v_sec);");

        // 변수는 선언의 기본값으로, 인자는 값으로. LIMIT 에는 식을 쓸 수 없어 값 하나로 줄인다
        foreach (Match m in MySqlVariable().Matches(script.Source))
        {
            var given = value(m.Groups["parameter"].Value);
            body = Regex.Replace(body, $@"\b{m.Groups["name"].Value}\b", (given == "NULL" ? m.Groups["default"].Value : given).Replace("$", "$$", StringComparison.Ordinal));
        }

        foreach (var p in info.Parameters) body = Regex.Replace(body, $@"\b{p.Name}\b", value(p.Name).Replace("$", "$$", StringComparison.Ordinal));
        body = MySqlStatus().Replace(body, m => library.Find("ufn_perf_status")!.Source.Contains("information_schema.GLOBAL_STATUS", StringComparison.Ordinal)
            ? $"(SELECT CAST(g.VARIABLE_VALUE AS DECIMAL(30,2)) FROM information_schema.GLOBAL_STATUS AS g WHERE g.VARIABLE_NAME = '{m.Groups[1].Value}')"
            : m.Groups[1].Value.StartsWith("Com_", StringComparison.Ordinal)
                ? $"(SELECT e.COUNT_STAR FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME = '{MySqlEvent(m.Groups[1].Value)}')"
                : $"(SELECT CAST(g.VARIABLE_VALUE AS DECIMAL(30,2)) FROM performance_schema.global_status AS g WHERE g.VARIABLE_NAME = '{m.Groups[1].Value}')");
        body = MySqlIgnored().Replace(body, "($1 = 'idle' OR $1 LIKE 'wait/synch/cond/%' OR $1 LIKE 'wait/io/socket/%/server_%' OR $1 LIKE 'wait/lock/table/sql/handler')");
        return BlankLines().Replace(body, "\n\n");
    }

    private static string MySqlEvent(string status) => status switch
    {
        "Com_stmt_prepare" => "statement/com/Prepare",
        "Com_stmt_execute" => "statement/com/Execute",
        _ => "statement/sql/" + status[4..],
    };

    private static string MySqlScratch(ScriptLibrary library, ScriptObject script, ProcedureInfo info, Func<string, string> value)
    {
        var (objects, tables) = library.Dependencies(script.Source, script.Name);
        var sql = new StringBuilder($"""
            -- 이 DB 는 프로시저 밖에서 IF · 반복을 쓸 수 없어, 임시 DB({Scratch})에 만들어 부르고 끝나면 지운다. CREATE · DROP 권한이 필요하다.
            -- 중간에 실패하면 맨 아래의 DROP DATABASE 를 직접 실행한다. 복제 중이면 이 DB 를 만들고 지우는 것도 복제된다.
            SET @neo_db = DATABASE();
            CREATE DATABASE {Scratch};
            USE {Scratch};


            """.ReplaceLineEndings("\n"));
        foreach (var table in tables) sql.Append(table).Append("\n\n");
        sql.Append("DELIMITER //\n");
        foreach (var o in objects.Append(script)) sql.Append(o.Source).Append("//\n\n");
        sql.Append("DELIMITER ;\n\n");
        if (info.Arguments.Any(a => Same(a, "p_execute"))) sql.Append("-- p_execute = FALSE 는 계획만 보여 준다. status 가 MANUAL 인 명령은 직접 실행한다.\n");
        var arguments = info.Arguments.Select(a => (Name: a, Value: value(a) switch
        {
            _ when Same(a, "p_execute") => "FALSE",
            "NULL" when Same(a, "p_databases") && info.Name != "usp_maint_restore_test" => "@neo_db",
            "NULL" when Same(a, "p_record") => "FALSE",
            var v => v,
        })).ToList();
        sql.Append(CultureInfo.InvariantCulture, $"CALL {script.Name}(\n")
            .AppendJoin('\n', arguments.Select((a, i) => $"  {a.Value}{(i < arguments.Count - 1 ? "," : "")}  -- {a.Name}")).Append("\n);\n\n")
            .Append(CultureInfo.InvariantCulture, $"DROP DATABASE {Scratch};\n");
        return sql.ToString();
    }

    [GeneratedRegex(@"\{\{([@\w]+)\}\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^-?\d+(\.\d+)?$")]
    private static partial Regex Number();

    [GeneratedRegex(@"\w+")]
    private static partial Regex Word();

    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)+")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"^\t--#+\n\tDECLARE @INIT_TRANCOUNT.*?^\t--#+\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex ErrorVariables();

    [GeneratedRegex(@"^\tBEGIN TRY\n(.*?)^\tEND TRY\n\tBEGIN CATCH\n.*?^\tEND CATCH\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Try();

    [GeneratedRegex(@"RETURN @ERROR_\w+;")]
    private static partial Regex ReturnCode();

    [GeneratedRegex(@"\s*\nRETURN;\s*\z")]
    private static partial Regex LastReturn();

    [GeneratedRegex(@"DECLARE\s+@ERROR_NUMBER.*?RETURN @ERROR_SQL_EXCEPTION;", RegexOptions.Singleline)]
    private static partial Regex LogTail();

    [GeneratedRegex(@"\bdbo\.(uspMaintDatabaseList|uspMaintRunQueue|uspMaintRestore|LogMaintenance|LogHealthCheck)\b")]
    private static partial Regex Helper();

    [GeneratedRegex(@"(?<=CREATE TABLE )#\w+")]
    private static partial Regex TempTable();

    [GeneratedRegex(@"^-- 기본 세트[^\n]*\nIF @Section IS NULL\n.*?;\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex QueryStoreDefault();

    [GeneratedRegex(@"(?<note>^\t*/\*(?:(?!\*/).)*\*/\n)?^(?<tab>\t*)IF dbo\.ufnPerfSectionEnabled\(@Section, N'(?<code>\w+)'\) = 1\n\k<tab>BEGIN\n(?<body>.*?)^\k<tab>END\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex SqlServerBlock();

    [GeneratedRegex(@"(?<note>^\t*-- \[[^\n]*\n)?^\t*IF dbo\.ufnPerfSectionEnabled\(@Section, N'(?<code>\w+)'\) = 1\n(?!\t*BEGIN\n)", RegexOptions.Multiline)]
    private static partial Regex SqlServerSingle();

    [GeneratedRegex(@"dbo\.ufnPerfSectionEnabled\(@Section, N'(\w+)'\)")]
    private static partial Regex SqlServerFlag();

    [GeneratedRegex(@"\tFROM\t\(VALUES.*?AS x\(wait_type\)", RegexOptions.Singleline)]
    private static partial Regex IgnoredValues();

    [GeneratedRegex(@"ufn_perf_run\(p_section, '(?<code>[^']+)', '(?<title>(?:[^']|'')*)', (?:replace\()?\$q\$(?<sql>.*?)\$q\$(?:, (?:'(?<ext>\w+)'|NULL)(?:, ARRAY\[(?<args>[^\]]*)\])?)?", RegexOptions.Singleline)]
    private static partial Regex PostgreSqlSection();

    [GeneratedRegex(@"\(\$1\)\[(\d+)\]")]
    private static partial Regex PostgreSqlArgument();

    [GeneratedRegex(@"ufn_perf_ignored_wait_types\(\) AS (\w+)")]
    private static partial Regex IgnoredCall();

    [GeneratedRegex(@"^  IF ufn_perf_section_enabled\(p_section, '(?<code>\w+)'\) THEN\n    SELECT '[^']+' AS section, '(?<title>(?:[^']|'')*)' AS title[^\n]*\n(?<body>.*?)^  END IF;\n", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex MySqlSection();

    [GeneratedRegex(@"DECLARE (?<name>v_\w+)\s+[^\n]*? DEFAULT COALESCE\((?<parameter>p_\w+), (?<default>.*)\);")]
    private static partial Regex MySqlVariable();

    [GeneratedRegex(@"SET v_dummy = SLEEP\(v_sec\);")]
    private static partial Regex Sleep();

    [GeneratedRegex(@"ufn_perf_status\('(\w+)'\)")]
    private static partial Regex MySqlStatus();

    [GeneratedRegex(@"ufn_perf_ignored_wait_types\(([\w.]+)\)")]
    private static partial Regex MySqlIgnored();
}
