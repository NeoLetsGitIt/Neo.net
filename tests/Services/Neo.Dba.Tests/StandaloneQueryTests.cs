using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Neo.Config.Tests;
using Neo.Dba.Web.Dba;
using Npgsql;

namespace Neo.Dba.Tests;

/// <summary>Query 버튼이 보여 주는 쿼리가 CommonDB 없는 서버에서 정말 실행되는지.</summary>
public sealed partial class StandaloneQueryTests
{
    // 표본을 기다리는 시간은 줄이고, 필수인 것은 채운다
    private static readonly Dictionary<string, string> Samples = new()
    {
        ["Seconds"] = "1", ["SampleSeconds"] = "1", ["DurationSeconds"] = "1",
        ["Recipients"] = "dba@example.com", ["LoginName"] = "someone",
    };

    public static TheoryData<DbaEngine> Engines => [.. Enum.GetValues<DbaEngine>()];

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public Task Runs_on_sql_server_without_CommonDB() => RunAllAsync(DbaEngine.SqlServer, ConfigTestDatabase.Variable);

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public Task Runs_on_postgresql_without_CommonDB() => RunAllAsync(DbaEngine.PostgreSql, EngineTestDatabase.PostgreSqlVariable);

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public Task Runs_on_mysql_without_CommonDB() => RunAllAsync(DbaEngine.MySql, EngineTestDatabase.MySqlVariable);

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public Task Runs_on_mariadb_without_CommonDB() => RunAllAsync(DbaEngine.MariaDb, EngineTestDatabase.MariaDbVariable);

    [Theory, MemberData(nameof(Engines))]
    public void Every_feature_has_a_query_that_does_not_need_CommonDB(DbaEngine engine)
    {
        foreach (var info in Features(engine))
        {
            var sql = StandaloneQuery.Build(Server(engine), info, new Dictionary<string, string>());
            var code = Regex.Replace(sql, "--[^\n]*", "");
            Assert.False(Regex.IsMatch(code, @"\bdbo\.(usp|ufn|Log)\w+|\{\{"), $"{info.Name}\n{sql}");
        }
    }

    [Theory, MemberData(nameof(Engines))]
    public void Every_feature_has_background(DbaEngine engine)
    {
        var product = DbaDialect.Of(Server(engine)).DisplayName;
        foreach (var info in Features(engine))
        {
            var lines = Background.Read(Server(engine), info.Name);
            Assert.True(lines.Any(l => l.Text == product + " 에서") && lines.Count > 5, $"{engine} {info.Name}");
            Assert.All(lines, l => Assert.True(l.Pieces.Count % 2 == 1 && !l.Text.StartsWith('#'), l.Text));   // ` 의 짝
        }

        // 다른 DB 의 것은 섞이지 않는다
        Assert.Equal(engine == DbaEngine.SqlServer, Background.Read(Server(engine), DbaDialect.Of(Server(engine)).Name("uspPerfWaits")).Any(l => l.Text.Contains("WRITELOG", StringComparison.Ordinal)));
    }

    [Fact]
    public void Chosen_sections_and_values_are_in_the_query()
    {
        var server = Server(DbaEngine.SqlServer);
        var info = ProcedureCatalog.Offline(server, "uspMaintBackup")!;
        var sql = StandaloneQuery.Build(server, info, new Dictionary<string, string> { ["@Databases"] = "a'; DROP TABLE x --", ["@Execute"] = "1" });
        Assert.Contains("N'a''; DROP TABLE x --'", sql);
        Assert.Contains("@Execute BIT = 0;", sql);   // 화면이 만든 쿼리는 언제나 계획만

        server = Server(DbaEngine.MySql);
        info = ProcedureCatalog.Offline(server, "usp_perf_index")!;
        var one = StandaloneQuery.Build(server, info, new Dictionary<string, string> { ["p_section"] = info.Sections[1].Code });
        Assert.Contains($"[{info.Sections[1].Code}]", one);
        Assert.DoesNotContain($"[{info.Sections[0].Code}]", one);
        Assert.Contains(@"'a\\''b'", StandaloneQuery.Literal(DbaEngine.MySql, null, @"a\'b"));
    }

    private static DbaServer Server(DbaEngine engine) => DbaServers.Offline.Single(s => s.Engine == engine);

    private static IEnumerable<ProcedureInfo> Features(DbaEngine engine)
    {
        var server = Server(engine);
        return Enum.GetValues<ProcedureKind>().SelectMany(kind => ProcedureCatalog.List(server, kind)).Select(p => p.Name)
            .Append(DbaDialect.Of(server).Name(ProcedureCatalog.CollectHealth))
            .Select(name => ProcedureCatalog.Offline(server, name) ?? throw new InvalidOperationException($"{engine} {name}"));
    }

    private static async Task RunAllAsync(DbaEngine engine, string variable)
    {
        var admin = Environment.GetEnvironmentVariable(variable)!;
        var name = $"neo_it_plain_{Guid.NewGuid():N}"[..28];
        await using var connection = Connect(admin);
        await connection.OpenAsync();
        await RunAsync(connection, $"CREATE DATABASE {name}");
        if (engine == DbaEngine.PostgreSql)
        {
            await using var session = Connect(new DbConnectionStringBuilder { ConnectionString = admin, ["Database"] = name }.ConnectionString);
            await session.OpenAsync();
            // pg_cron 은 시험 서버에 없어 쿼리가 읽는 표만 만든다
            await RunAsync(session, """
                CREATE EXTENSION pg_stat_statements; CREATE EXTENSION pg_buffercache; CREATE EXTENSION amcheck; CREATE SCHEMA cron;
                CREATE TABLE cron.job (jobid bigint, schedule text, command text, nodename text, nodeport int, database text, username text, active boolean, jobname text);
                CREATE TABLE cron.job_run_details (jobid bigint, runid bigint, job_pid int, database text, username text, command text, status text, return_message text, start_time timestamptz, end_time timestamptz);
                """);
        }

        // 복원 계획은 백업 이력이 있어야 나온다
        if (engine == DbaEngine.SqlServer) await RunAsync(connection, $"BACKUP DATABASE {name} TO DISK = N'neo_it_plain.bak' WITH INIT");

        var dialect = DbaDialect.Of(Server(engine));
        var section = dialect.Parameter("Section");
        var failures = new List<string>();
        try
        {
            foreach (var info in Features(engine))
            {
                var values = Samples.Select(s => (Name: dialect.Parameter(s.Key), s.Value)).Where(s => info.Parameters.Any(p => p.Name == s.Name)).ToDictionary(s => s.Name, s => s.Value);
                if (info.Name == "uspMaintRestore") values["@DatabaseName"] = name;
                if (info.Name == "uspMaintRestoreTest") values["@Databases"] = name;
                if (info.Name == "usp_maint_restore") (values["p_dump_file"], values["p_target_database"]) = ("/tmp/a.dump", name + "_copy");
                if (info.Name == "usp_maint_backup") values["p_directory"] = "/tmp";
                foreach (var chosen in info.Sections.Count == 0 ? [null] : info.Sections.Select(s => (string?)s.Code).Prepend("ALL").Prepend(null))
                {
                    if (chosen is not null) values[section] = chosen;
                    var sql = StandaloneQuery.Build(Server(engine), info, values);
                    if (Environment.GetEnvironmentVariable("NEO_DUMP") is { } dump) await File.WriteAllTextAsync($"{dump}/{engine}.{info.Name}.{chosen}.sql", sql);
                    // 연결 하나가 SSMS · psql · mysql 창 하나다. 사용자 DB 에서 연다
                    await using var session = Connect(new DbConnectionStringBuilder { ConnectionString = admin, ["Database"] = name }.ConnectionString);
                    await session.OpenAsync();
                    try
                    {
                        foreach (var batch in Batches(engine, sql)) await RunAsync(session, batch);
                    }
                    // pg_stat_statements 는 서버 설정에 있어야 읽힌다. 문장이 맞는지는 그 전에 확인된다
                    catch (PostgresException e) when (e.SqlState == "55000" && e.MessageText.Contains("shared_preload_libraries", StringComparison.Ordinal)) { }
                    catch (DbException e)
                    {
                        failures.Add($"{info.Name} [{chosen}]: {e.Message}");
                        if (engine is DbaEngine.MySql or DbaEngine.MariaDb) await RunAsync(connection, "DROP DATABASE IF EXISTS neo_dba_temp");
                    }
                }
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            NpgsqlConnection.ClearAllPools();
            MySqlConnection.ClearAllPools();
            await RunAsync(connection, engine == DbaEngine.SqlServer
                ? $"ALTER DATABASE {name} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {name}"
                : $"DROP DATABASE {name}");
        }

        Assert.True(failures.Count == 0, string.Join('\n', failures));

        DbConnection Connect(string cs) => engine switch
        {
            DbaEngine.SqlServer => new SqlConnection(cs),
            DbaEngine.PostgreSql => new NpgsqlConnection(cs),
            _ => new MySqlConnection(new MySqlConnectionStringBuilder(cs) { AllowUserVariables = true, ConvertZeroDateTime = true }.ConnectionString),
        };
    }

    private static async Task RunAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await using var reader = await command.ExecuteReaderAsync();
        do
        {
            while (await reader.ReadAsync()) { }
        }
        while (await reader.NextResultAsync());
    }

    private static IEnumerable<string> Batches(DbaEngine engine, string sql) => (engine switch
    {
        DbaEngine.SqlServer => GoLine().Split(sql),
        DbaEngine.PostgreSql => [sql],
        _ => DelimiterLine().Split(sql).SelectMany((part, i) => i % 2 == 1 ? part.Split("//\n") : [part]),
    }).Where(b => Regex.Replace(b, "--[^\n]*", "").Trim().Length > 0);

    [GeneratedRegex(@"^GO$", RegexOptions.Multiline)]
    private static partial Regex GoLine();

    [GeneratedRegex(@"^DELIMITER \S+$", RegexOptions.Multiline)]
    private static partial Regex DelimiterLine();
}
