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
        var found = ProcedureCatalog.Describe("""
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
        foreach (var (name, _) in ProcedureCatalog.List(ProcedureKind.Diagnostic).Concat(ProcedureCatalog.List(ProcedureKind.Maintenance)))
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

    private static (DbaServers Servers, ProcedureCatalog Catalog, MaintenanceRunner Runner, HealthReader Health) Create(string connectionString, TimeProvider? time = null)
    {
        var servers = new DbaServers(new Monitor(new DbaOptions { Servers = [new DbaServer { Name = "it", ConnectionString = connectionString, AllowExecute = true }] }));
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
