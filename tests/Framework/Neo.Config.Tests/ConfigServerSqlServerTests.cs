using Neo.Data.Procedures;
using Neo.Data.SqlServer;

namespace Neo.Config.Tests;

/// <summary>
/// 생성 결과 전체(SQL 스크립트 → SP → Repository → Service → 엔드포인트)를 실제 SQL Server 로 검증한다.
/// 임시 DB 에 database/CommonDB.SQLServer/Config/Generated 의 ConfigServer 스크립트를 실행하고, 끝나면 DB 를 지운다.
/// 시나리오는 다른 엔진과 같다 (<see cref="ConfigScenarios"/>).
/// </summary>
[Collection(ConfigTestDatabase.Collection)]
public sealed class ConfigServerSqlServerTests
{
    [IntegrationFact(ConfigTestDatabase.Variable)]
    public async Task Crud_through_the_endpoints()
    {
        await using var db = await ConfigTestDatabase.CreateAsync();
        await db.DeployAsync(
            "Generated/ConfigServer.g.sql",
            "Generated/uspConfigGetServer.g.sql",
            "Generated/uspConfigGetServerByHostNameServerType.g.sql",
            "Generated/uspConfigListServers.g.sql",
            "Generated/uspConfigInsertServer.g.sql",
            "Generated/uspConfigUpdateServer.g.sql",
            "Generated/uspConfigDeleteServer.g.sql",
            "Generated/uspConfigSchemaVersion.g.sql");

        await using var app = await ConfigTestHost.StartAsync(services =>
        {
            services.AddNeoSqlServerConnection(db.ConnectionString, "CommonDB");
            services.AddNeoConfig("CommonDB");
            services.SetNeoSchemaVersionMode(SchemaVersionMode.Fail);   // 배포한 버전 프로시저 = 패키지 버전이어야 시작한다
        });
        await ConfigScenarios.CrudAsync(app.Client());
    }
}
