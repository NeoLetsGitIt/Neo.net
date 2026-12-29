using Neo.Data.SqlServer;

namespace Neo.Config.Tests;

/// <summary>
/// 손으로 쓴 SP 연결 (단계 4) 을 실제 SQL Server 로 검증한다: 손코드 SP(.sql) → 생성 기술자(.sql 시그니처) → IConfigStoredProcedures → 엔드포인트.
/// 결과 코드: RAISERROR(…, 16) 뒤 RETURN n 인 SP 도 예외가 아니라 코드로 매핑되어야 한다 (2 → 400, 3 → 404, 4 → 409).
/// 시나리오는 다른 엔진과 같다 (<see cref="ConfigScenarios"/>).
/// </summary>
[Collection(ConfigTestDatabase.Collection)]
public sealed class ConfigValuesSqlServerTests
{
    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Values_through_the_endpoints()
    {
        await using var db = await CreateDatabaseAsync();

        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoSqlServerConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
        });
        await ConfigScenarios.ValuesAsync(app);
        await ConfigScenarios.SecretsAsync(app);
    }

    /// <summary>생성 CRUD SP (rowversion 동시성 포함) — 다른 엔진과 같은 시나리오.</summary>
    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Crud_and_concurrency_through_the_endpoints()
    {
        await using var db = await CreateDatabaseAsync();
        await db.DeployAsync(
            "Generated/uspConfigGetServer.g.sql",
            "Generated/uspConfigGetServerByHostNameServerType.g.sql",
            "Generated/uspConfigListServers.g.sql",
            "Generated/uspConfigInsertServer.g.sql",
            "Generated/uspConfigUpdateServer.g.sql",
            "Generated/uspConfigDeleteServer.g.sql");

        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoSqlServerConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
        });
        await ConfigScenarios.CrudAsync(app.Client());
        await ConfigScenarios.ConcurrencyAsync(app.Client());
    }

    /// <summary>워커가 builder.Configuration.AddNeoConfig() 로 설정을 읽는다 (지역 값 · list · 다시 읽기).</summary>
    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Worker_reads_settings_through_IConfiguration()
    {
        await using var db = await CreateDatabaseAsync();
        await ConfigWorkerScenario.RunAsync(services => services.AddNeoSqlServerConnection(db.ConnectionString, "CommonDB"));
    }

    private static async Task<ConfigTestDatabase> CreateDatabaseAsync()
    {
        var db = await ConfigTestDatabase.CreateAsync();
        await db.DeployAsync(
            "Generated/ConfigServer.g.sql",
            "Generated/ConfigKeyValue.g.sql",
            "Generated/LogConfigRequest.g.sql",
            "ufnConfigServer.sql",
            "ufnConfigEffective.sql",
            "uspConfigRegisterServer.sql",
            "uspConfigImportJson.sql",
            "uspConfigGetValue.sql",
            "uspConfigGetList.sql",
            "uspConfigSetValue.sql",
            "uspConfigDeleteLocal.sql");
        return db;
    }
}
