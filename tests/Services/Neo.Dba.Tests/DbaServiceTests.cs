using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo.Config.Tests;
using Neo.Dba.Web.Dba;

namespace Neo.Dba.Tests;

/// <summary>프로시저 읽기, 계획 → 승인 → 실행 규칙. CommonDB.SQLServer 를 임시 DB 에 설치해 확인한다.</summary>
public sealed class DbaServiceTests
{
    [Fact]
    public void Parameters_are_read_from_the_procedure_header()
    {
        var found = SqlServerDialect.DescribeHeader("""
            -- [Maintenance] 설명
            CREATE PROCEDURE [dbo].[uspIt]
            	@Name		SYSNAME,						-- 이름, 필수
            	@Type		VARCHAR(4)		= 'FULL',		-- FULL / DIFF
            	@Quote		NVARCHAR(10)	= N'a''b, c',
            	@Ratio		DECIMAL(5,2)	= 2.0,
            	@Execute	BIT				= 0
            AS
            BEGIN
            	DECLARE @Other INT = 1;
            END
            """);
        Assert.Equal(["@Name", "@Type", "@Quote", "@Ratio", "@Execute"], found.Keys);
        Assert.Equal(new ProcedureParameter("@Name", "SYSNAME", true, null, "이름, 필수"), found["@Name"]);
        Assert.Equal(new ProcedureParameter("@Type", "VARCHAR(4)", false, "'FULL'", "FULL / DIFF"), found["@Type"]);
        Assert.Equal("N'a''b, c'", found["@Quote"].Default);
        Assert.Equal("2.0", found["@Ratio"].Default);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Every_listed_procedure_exists_and_is_described()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        var (servers, catalog, _, _) = Create(db.ConnectionString);
        foreach (var (name, _) in ProcedureCatalog.List(servers.All[0], ProcedureKind.Diagnostic).Concat(ProcedureCatalog.List(servers.All[0], ProcedureKind.Maintenance)))
        {
            var (info, error) = await catalog.GetAsync(servers.All[0], name);
            Assert.True(info is not null, $"{name}: {error}");
            Assert.DoesNotContain(info.Parameters, p => p.Name == "@Execute");
            // 기본값을 하나도 못 읽었으면 본문 형식이 바뀐 것
            Assert.Contains(info.Parameters, p => p.Default is not null);
            if (info.Parameters.Any(p => p.Name == "@Section")) Assert.NotEmpty(info.Sections);
            if (name == "uspPerfQueryStore") Assert.Equal(Enumerable.Range(1, 13).Select(i => $"{i}"), info.Sections.Select(x => x.Code));
            Assert.All(info.Sections, s => Assert.False(string.IsNullOrWhiteSpace(s.Title), $"{name} [{s.Code}]"));
        }

        Assert.NotNull((await catalog.GetAsync(servers.All[0], "uspLogErrorHandle")).Error);
        Assert.NotNull((await catalog.GetAsync(servers.All[0], "uspPerfCpu; DROP TABLE x")).Error);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Dashboard_reads_the_last_check()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        var (servers, _, _, health) = Create(db.ConnectionString);
        var before = await health.ReadAsync(servers.All[0]);
        Assert.Null(before.Error);
        Assert.True(before is { MinutesAgo: null, IsStale: true, Rows.Count: 0 });

        Assert.Null(await health.CollectAsync(servers.All[0]));
        var after = await health.ReadAsync(servers.All[0]);
        Assert.False(after.IsStale);
        Assert.Contains(after.Of("BACKUP_FULL"), r => r.Target == db.Name && r.Severity > 0);

        // 연결할 수 없는 서버는 예외가 아니라 오류로 보인다
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", ConnectionString = "Server=127.0.0.1,1;Connect Timeout=1;User Id=a;Password=b" })).Error);
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", ConnectionString = "nonsense" })).Error);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Maintenance_runs_only_an_approved_plan_once()
    {
        await using var db = await ConfigTestDatabase.CreateCommonAsync(project: true);
        var clock = new Clock();
        var (servers, _, runner, _) = Create(db.ConnectionString, clock);
        var server = servers.All[0];
        var option = new Dictionary<string, string> { ["@Databases"] = db.Name };
        await ExecuteAsync(db.ConnectionString, $"ALTER DATABASE [{db.Name}] SET AUTO_SHRINK ON");
        async Task<bool> ShrinkAsync() => (bool)(await ScalarAsync(db.ConnectionString, "SELECT is_auto_shrink_on FROM sys.databases WHERE name = DB_NAME()"))!;

        // 화면이 @Execute 나 없는 인자를 끼워 넣을 수 없고, 진단 프로시저는 부를 수 없다
        Assert.NotNull((await runner.PlanAsync(server, "uspMaintDatabaseOption", new Dictionary<string, string> { ["@Execute"] = "1" })).Error);
        Assert.NotNull((await runner.PlanAsync(server, "uspPerfCpu", new Dictionary<string, string>())).Error);

        var plan = (await runner.PlanAsync(server, "uspMaintDatabaseOption", option)).Plan!;
        Assert.True(plan.CanApprove, plan.Result.Error);
        Assert.True(await ShrinkAsync());   // 계획만으로는 바뀌지 않는다

        // 실행이 꺼진 서버, 오래된 계획은 거절한다
        server.AllowExecute = false;
        Assert.NotNull(runner.Approve(plan.Id).Error);
        server.AllowExecute = true;
        clock.Now += TimeSpan.FromMinutes(11);
        Assert.NotNull(runner.Approve(plan.Id).Error);

        plan = (await runner.PlanAsync(server, "uspMaintDatabaseOption", option)).Plan!;
        option["@Databases"] = "USER_DATABASES";   // 승인 뒤에는 화면 쪽 값을 바꿔도 소용없다
        var (run, error) = runner.Approve(plan.Id);
        Assert.Null(error);
        Assert.NotNull(runner.Approve(plan.Id).Error);   // 한 번만
        for (var i = 0; i < 300 && run!.IsRunning; i++) await Task.Delay(100);
        Assert.Null(run!.Result!.Error);
        Assert.Equal(db.Name, run.Values["@Databases"]);
        Assert.NotEmpty(run.Messages);
        Assert.False(await ShrinkAsync());

        // 실패한 계획은 승인할 수 없다
        var missing = (await runner.PlanAsync(server, "uspMaintRestore", new Dictionary<string, string> { ["@DatabaseName"] = "neo_it_no_such_db" })).Plan!;
        Assert.NotNull(missing.Result.Error);
        Assert.False(missing.CanApprove);
        Assert.NotNull(runner.Approve(missing.Id).Error);
    }

    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Results_keep_titles_partial_data_and_row_limit()
    {
        var servers = Create(Environment.GetEnvironmentVariable(ConfigTestDatabase.Variable)!).Servers;
        var result = await servers.ExecuteAsync(servers.All[0], "PRINT N'=== [A] 제목 ==='; SELECT TOP (600) n = ROW_NUMBER() OVER (ORDER BY (SELECT 1)), x = NULL FROM sys.all_objects; SELECT b = CAST(1 AS bit); THROW 50000, N'뒤에서 실패', 1;");
        Assert.Equal("=== [A] 제목 ===", result.Tables[0].Title);
        Assert.True(result.Tables[0] is { Truncated: true, Rows.Count: 500 });
        Assert.Null(result.Tables[0].Rows[0][1]);
        Assert.Equal("1", result.Tables[1].Rows[0][0]);
        Assert.Equal("뒤에서 실패", result.Error);
    }

    [Theory]
    [InlineData("uspPerfTempDb", "usp_perf_temp_db")]
    [InlineData("uspMaintDatabaseOption", "usp_maint_database_option")]
    public void Names_are_translated_between_engines(string sqlServer, string postgreSql)
    {
        var (ms, pg) = (new DbaServer(), new DbaServer { Engine = DbaEngine.PostgreSql });
        Assert.Equal(postgreSql, ProcedureCatalog.Translate(ms, pg, sqlServer));
        Assert.Equal(sqlServer, ProcedureCatalog.Translate(pg, ms, postgreSql));
        Assert.Null(ProcedureCatalog.Translate(ms, pg, "uspMonInstallJobs"));   // PostgreSQL 에 없는 작업
        Assert.Null(ProcedureCatalog.Translate(ms, pg, null));
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task PostgreSql_procedures_exist_and_are_described()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        var (servers, catalog, _, _) = Create(db.ConnectionString, engine: DbaEngine.PostgreSql);
        var server = servers.All[0];
        foreach (var (name, _) in ProcedureCatalog.List(server, ProcedureKind.Diagnostic).Concat(ProcedureCatalog.List(server, ProcedureKind.Maintenance)))
        {
            var (info, error) = await catalog.GetAsync(server, name);
            Assert.True(info is not null, $"{name}: {error}");
            Assert.DoesNotContain(info.Parameters, p => p.Name == "p_execute");
            if (info.Parameters.Any(p => p.Name == "p_section")) Assert.NotEmpty(info.Sections);
        }

        var backup = (await catalog.GetAsync(server, "usp_maint_backup")).Info!;
        Assert.Equal(new ProcedureParameter("p_backup_type", "text", false, "'FULL'", null), backup.Parameters[1]);
        Assert.Contains("FULL / DIFF 에 필요", backup.Parameters.Single(p => p.Name == "p_directory").Help);
        var restore = (await catalog.GetAsync(server, "usp_maint_restore")).Info!;
        Assert.All(restore.Parameters, p => Assert.True(p is { Required: true, Help: not null }, p.Name));
        Assert.Equal(["p_databases"], (await catalog.GetAsync(server, "usp_maint_restore_test")).Info!.Parameters.Select(p => p.Name));
        Assert.NotNull((await catalog.GetAsync(server, "usp_log_error_handle")).Error);
        Assert.NotNull((await catalog.GetAsync(server, "uspPerfCpu")).Error);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task PostgreSql_sections_become_separate_tables()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        var (servers, catalog, _, _) = Create(db.ConnectionString, engine: DbaEngine.PostgreSql);
        var server = servers.All[0];
        var health = (await catalog.GetAsync(server, "usp_perf_health")).Info!;
        var result = await servers.CallAsync(server, health, new Dictionary<string, string> { ["p_section"] = "B,E,G" });
        Assert.Null(result.Error);
        Assert.Equal(["[B]", "[E]", "[G]"], result.Tables.Select(t => t.Title![..3]));
        Assert.Equal(["datname", "datallowconn"], result.Tables[0].Columns.Take(2));
        Assert.Contains(result.Tables[0].Rows, r => r[0] == "postgres" && r[1] == "true");
        Assert.Equal(["note"], result.Tables[1].Columns);   // pg_cron 이 없다는 안내

        // 형 변환 실패와 없는 인자는 오류로 보이고, 값은 문장에 섞이지 않는다
        var delta = (await catalog.GetAsync(server, "usp_perf_snapshot_delta")).Info!;
        Assert.NotNull((await servers.CallAsync(server, delta, new Dictionary<string, string> { ["p_sample_seconds"] = "1); DROP TABLE log_error; --" })).Error);
        Assert.NotNull((await servers.CallAsync(server, delta, new Dictionary<string, string> { ["p_nope => 1, p_section"] = "A" })).Error);
        Assert.Null((await servers.ExecuteAsync(server, "SELECT 1 FROM log_error")).Error);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task PostgreSql_dashboard_is_filled_by_the_collector()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        var (servers, _, _, health) = Create(db.ConnectionString, engine: DbaEngine.PostgreSql);
        var server = servers.All[0];
        Assert.True(await health.ReadAsync(server) is { Error: null, MinutesAgo: null, IsStale: true, Rows.Count: 0 });
        async Task<string?> RunsAsync() => (await servers.ExecuteAsync(server, "SELECT count(DISTINCT run_id) FROM log_health_check")).Tables[0].Rows[0][0];

        using var collector = new HealthCollector(servers, health, NullLogger<HealthCollector>.Instance);
        server.CollectMinutes = 0;
        await collector.CollectDueAsync(default);
        Assert.Equal("0", await RunsAsync());
        server.CollectMinutes = null;   // PostgreSQL 의 기본은 30분
        await collector.CollectDueAsync(default);
        await collector.CollectDueAsync(default);   // 간격 안이면 다시 하지 않는다
        Assert.Equal("1", await RunsAsync());
        var after = await health.ReadAsync(server);
        Assert.False(after.IsStale);
        Assert.Single(after.Of("BACKUP_LOG"));

        // 연결할 수 없는 서버는 예외가 아니라 오류로 보인다
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", Engine = DbaEngine.PostgreSql, ConnectionString = "Host=127.0.0.1;Port=1;Timeout=1;Username=a" })).Error);
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", Engine = DbaEngine.PostgreSql, ConnectionString = "nonsense" })).Error);
    }

    [IntegrationFact(EngineTestDatabase.PostgreSqlVariable)]
    public async Task PostgreSql_maintenance_reports_failed_commands()
    {
        await using var db = await EngineTestDatabase.CreateAsync(EngineTestDatabase.PostgreSqlVariable, "CommonDB.PostgreSQL");
        var (servers, _, runner, _) = Create(db.ConnectionString, engine: DbaEngine.PostgreSql);
        var server = servers.All[0];
        await servers.ExecuteAsync(server, """
            INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict) VALUES (gen_random_uuid(), now() - interval '300 days', 's', 'XID', 't', 0, 'v');
            INSERT INTO log_error (error_time, sql_state, error_message) VALUES (now() - interval '300 days', '00000', 'old');
            CREATE FUNCTION it_refuse() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RAISE EXCEPTION ''지울 수 없음''; END';
            CREATE TRIGGER it_refuse BEFORE DELETE ON log_error FOR EACH ROW EXECUTE FUNCTION it_refuse();
            """);
        async Task<string?> OldAsync() => (await servers.ExecuteAsync(server, "SELECT count(*) FROM log_health_check WHERE target_name = 't'")).Tables[0].Rows[0][0];
        async Task<MaintenanceRun> RunAsync(Dictionary<string, string> values)
        {
            var (plan, error) = await runner.PlanAsync(server, "usp_maint_cleanup_history", values);
            Assert.True(plan is { CanApprove: true }, error ?? plan?.Result.Error);
            Assert.Equal("1", await OldAsync());   // 계획만으로는 바뀌지 않는다
            var run = runner.Approve(plan!.Id).Run!;
            for (var i = 0; i < 300 && run.IsRunning; i++) await Task.Delay(100);
            return run;
        }

        Assert.NotNull((await runner.PlanAsync(server, "usp_maint_cleanup_history", new Dictionary<string, string> { ["p_execute"] = "1" })).Error);
        // 하나가 실패해도 나머지는 실행되고, 화면에는 실패로 보인다
        var failed = await RunAsync(new() { ["p_error_log_days"] = "100" });
        Assert.StartsWith("1건이 실패했습니다", failed.Result!.Error);
        Assert.Equal("0", await OldAsync());

        // 백업은 서버 밖에서 실행할 명령만 만든다
        var backup = (await runner.PlanAsync(server, "usp_maint_backup", new Dictionary<string, string> { ["p_directory"] = "/backup" })).Plan!;
        Assert.True(backup is { Commands: 0, ManualCommands: > 0, CanApprove: false }, backup.Result.Error);
        Assert.Contains("pg_dump ", backup.ManualScript);
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public Task MySql_procedures_are_described_and_run() => MySqlProceduresAsync(DbaEngine.MySql);

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public Task MariaDb_procedures_are_described_and_run() => MySqlProceduresAsync(DbaEngine.MariaDb);

    private static async Task MySqlProceduresAsync(DbaEngine engine)
    {
        await using var db = await CreateMySqlAsync(engine);
        var (servers, catalog, _, _) = Create(db.ConnectionString, engine: engine);
        var server = servers.All[0];
        foreach (var (name, _) in ProcedureCatalog.List(server, ProcedureKind.Diagnostic).Concat(ProcedureCatalog.List(server, ProcedureKind.Maintenance)))
        {
            var (info, error) = await catalog.GetAsync(server, name);
            Assert.True(info is not null, $"{name}: {error}");
            Assert.DoesNotContain(info.Parameters, p => p.Name == "p_execute");
            if (info.Kind == ProcedureKind.Maintenance)
            {
                Assert.Contains("p_execute", info.Arguments);
                continue;
            }

            // 구역마다 제목이 붙은 표가 하나씩 나온다
            Assert.All(info.Parameters, p => Assert.False(string.IsNullOrEmpty(p.Help), $"{name}.{p.Name}"));
            if (info.Parameters.All(p => p.Name != "p_section"))
            {
                Assert.Null((await servers.CallAsync(server, info, [])).Error);
                continue;
            }

            var values = new Dictionary<string, string> { ["p_section"] = "ALL" };
            if (info.Parameters.Any(p => p.Name == "p_sample_seconds")) values["p_sample_seconds"] = "1";
            var result = await servers.CallAsync(server, info, values);
            Assert.True(result.Error is null, $"{name}: {result.Error}");
            var codes = result.Tables.Where(t => t.Title is not null).Select(t => t.Title![1..t.Title!.IndexOf(']')].Split('-')[0]).ToHashSet();
            Assert.Superset(info.Sections.Select(s => s.Code).ToHashSet(), codes);
            Assert.DoesNotContain(result.Tables, t => t.IndexOf("section") >= 0);
        }

        var backup = (await catalog.GetAsync(server, "usp_maint_backup")).Info!;
        Assert.Contains("NULL = FULL", backup.Parameters.Single(p => p.Name == "p_backup_type").Help);
        Assert.Equal("boolean", backup.Parameters.Single(p => p.Name == "p_compress").Type);
        Assert.All((await catalog.GetAsync(server, "usp_maint_restore")).Info!.Parameters, p => Assert.NotNull(p.Help));
        Assert.All((await catalog.GetAsync(server, "usp_sec_grant_access")).Info!.Parameters, p => Assert.NotNull(p.Help));
        Assert.NotNull((await catalog.GetAsync(server, "usp_maint_run_queue")).Error);

        // 형이 맞지 않는 값과 없는 인자는 오류로 보이고, 값은 문장에 섞이지 않는다
        var delta = (await catalog.GetAsync(server, "usp_perf_snapshot_delta")).Info!;
        Assert.NotNull((await servers.CallAsync(server, delta, new Dictionary<string, string> { ["p_sample_seconds"] = "1); DROP TABLE log_error; --" })).Error);
        Assert.NotNull((await servers.CallAsync(server, delta, new Dictionary<string, string> { ["p_nope"] = "1" })).Error);
        Assert.Null((await servers.ExecuteAsync(server, "SELECT 1 FROM log_error")).Error);
    }

    [IntegrationFact(EngineTestDatabase.MySqlVariable)]
    public Task MySql_dashboard_and_maintenance() => MySqlDashboardAsync(DbaEngine.MySql);

    [IntegrationFact(EngineTestDatabase.MariaDbVariable)]
    public Task MariaDb_dashboard_and_maintenance() => MySqlDashboardAsync(DbaEngine.MariaDb);

    private static async Task MySqlDashboardAsync(DbaEngine engine)
    {
        await using var db = await CreateMySqlAsync(engine);
        var (servers, _, runner, health) = Create(db.ConnectionString, engine: engine);
        var server = servers.All[0];
        Assert.True(await health.ReadAsync(server) is { Error: null, MinutesAgo: null, IsStale: true, Rows.Count: 0 });
        using var collector = new HealthCollector(servers, health, NullLogger<HealthCollector>.Instance);
        await collector.CollectDueAsync(default);
        // 복제 원본에서 넘어온 기록은 이 서버의 상태가 아니다
        await servers.ExecuteAsync(server, "INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict) VALUES (UUID(), UTC_TIMESTAMP(3) + INTERVAL 1 SECOND, 'source:1', 'X', 'source', 2, 'v'), (UUID(), UTC_TIMESTAMP(3) - INTERVAL 300 DAY, 's', 'X', 't', 0, 'v')");
        var after = await health.ReadAsync(server);
        Assert.False(after.IsStale);
        Assert.Equal(0, after.MinutesAgo);
        Assert.Single(after.Of("BACKUP_LOG"));
        Assert.Empty(after.Of("X"));

        Assert.Null((await servers.ExecuteAsync(server, "INSERT INTO log_error (error_time, sql_state, error_number, error_message, user_name) VALUES (UTC_TIMESTAMP() - INTERVAL 300 DAY, '00000', 0, 'old', 'it')")).Error);
        Assert.Null((await servers.ExecuteAsync(server, "CREATE TRIGGER it_refuse BEFORE DELETE ON log_error FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = '지울 수 없음'")).Error);
        async Task<string?> OldAsync() => (await servers.ExecuteAsync(server, "SELECT COUNT(*) FROM log_health_check WHERE target_name = 't'")).Tables[0].Rows[0][0];
        var (plan, error) = await runner.PlanAsync(server, "usp_maint_cleanup_history", new Dictionary<string, string> { ["p_health_log_days"] = "100", ["p_error_log_days"] = "100" });
        Assert.True(plan is { Commands: 2, CanApprove: true }, error ?? plan?.Result.Error);
        Assert.Equal("1", await OldAsync());   // 계획만으로는 바뀌지 않는다
        var run = runner.Approve(plan!.Id).Run!;
        for (var i = 0; i < 300 && run.IsRunning; i++) await Task.Delay(100);
        Assert.StartsWith("1건이 실패했습니다", run.Result!.Error);
        Assert.Equal("0", await OldAsync());

        var backup = (await runner.PlanAsync(server, "usp_maint_backup", new Dictionary<string, string> { ["p_directory"] = "/backup" })).Plan!;
        Assert.True(backup is { Commands: 0, ManualCommands: > 0, CanApprove: false }, backup.Result.Error);
        Assert.Contains(engine == DbaEngine.MySql ? "mysqldump " : "mariadb-dump ", backup.ManualScript);
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", Engine = engine, ConnectionString = "Server=127.0.0.1;Port=1;Connection Timeout=1" })).Error);
        Assert.NotNull((await health.ReadAsync(new DbaServer { Name = "x", Engine = engine, ConnectionString = "nonsense" })).Error);
    }

    private static Task<EngineTestDatabase> CreateMySqlAsync(DbaEngine engine) => engine == DbaEngine.MySql
        ? EngineTestDatabase.CreateAsync(EngineTestDatabase.MySqlVariable, "CommonDB.MySql")
        : EngineTestDatabase.CreateAsync(EngineTestDatabase.MariaDbVariable, "CommonDB.MariaDB");

    private static (DbaServers Servers, ProcedureCatalog Catalog, MaintenanceRunner Runner, HealthReader Health) Create(string connectionString, TimeProvider? time = null, DbaEngine engine = DbaEngine.SqlServer)
    {
        var servers = new DbaServers(new Monitor(new DbaOptions { Servers = [new DbaServer { Name = "it", Engine = engine, ConnectionString = connectionString, AllowExecute = true }] }));
        var catalog = new ProcedureCatalog(servers);
        return (servers, catalog, new MaintenanceRunner(servers, catalog, NullLogger<MaintenanceRunner>.Instance, time), new HealthReader(servers));
    }

    private static async Task ExecuteAsync(string connectionString, string sql) => await ScalarAsync(connectionString, sql);

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        return await command.ExecuteScalarAsync();
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Monitor(DbaOptions value) : IOptionsMonitor<DbaOptions>
    {
        public DbaOptions CurrentValue => value;

        public DbaOptions Get(string? name) => value;

        public IDisposable? OnChange(Action<DbaOptions, string?> listener) => null;
    }
}
