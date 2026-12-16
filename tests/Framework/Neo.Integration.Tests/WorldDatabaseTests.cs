using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.SqlServer;
using Neo.Economy;
using Neo.Testing;
using Neo.World.Tests;
using Npgsql;

namespace Neo.Integration.Tests;

/// <summary>
/// 월드 캐릭터 · 원장 (M4) 을 실제 DB 엔진 4종에서: 이름 고유(동시 생성) · 계정 상한 · 낙관적 동시성 저장(동시 저장 중 하나만) ·
/// 거래 한 작업(상대 잔액 부족이면 아무것도 안 바뀜 · 같은 자원 동시 거래) · 골드 반영 재시도 한 번만. 점검은 Neo.Framework.Tests 의 WorldDatabaseChecks (SQLite 와 같은 것).
/// </summary>
public class WorldDatabaseTests
{
    [IntegrationFact("NEO_IT_SQLSERVER")]
    public Task SqlServer() => RunAsync(s => s.AddNeoSqlServer<WorldDbTestContext>(
        new SqlConnectionStringBuilder(Env.Get("NEO_IT_SQLSERVER")) { InitialCatalog = Env.Unique("neo_world_") }.ConnectionString));

    [IntegrationFact("NEO_IT_MARIADB")]
    public Task MariaDb() => RunAsync(s => s.AddNeoMariaDb<WorldDbTestContext>(
        new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MARIADB")) { Database = Env.Unique("neo_world_") }.ConnectionString, "11.4"));

    [IntegrationFact("NEO_IT_POSTGRES")]
    public Task PostgreSql() => RunAsync(s => s.AddNeoPostgreSql<WorldDbTestContext>(
        new NpgsqlConnectionStringBuilder(Env.Get("NEO_IT_POSTGRES")) { Database = Env.Unique("neo_world_") }.ConnectionString));

    [IntegrationFact("NEO_IT_MYSQL")]
    public Task MySql() => RunAsync(s => s.AddNeoMySql<WorldDbTestContext>(
        new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MYSQL")) { Database = Env.Unique("neo_world_") }.ConnectionString, "8.4"));

    private static async Task RunAsync(Action<IServiceCollection> provider)
    {
        await using var sp = TestServices.Build(s =>
        {
            provider(s);
            s.AddNeoEconomy<WorldDbTestContext>(configure: o => o.MaxConcurrencyRetries = 200);
        });
        await sp.InitializeNeoDatabaseAsync<WorldDbTestContext>(DatabaseInitializeMode.EnsureCreated);
        try
        {
            await WorldDatabaseChecks.RunAsync(sp);
        }
        finally
        {
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<WorldDbTestContext>().Database.EnsureDeletedAsync();
        }
    }
}
