using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Npgsql;
using Neo.Data.Repositories;
using Neo.Data.Sql;
using Neo.Data.SqlServer;
using Neo.Heroes.Domain;
using Neo.Heroes.Infrastructure;
using Neo.Heroes.Infrastructure.Persistence;
using Neo.Testing;

namespace Neo.Heroes.Tests;

/// <summary>
/// 실제 SQL Server / MariaDB / PostgreSQL / MySQL 에 Heroes 마이그레이션을 적용하고 저장소로 읽고 쓴다 (CI integration 작업 — 환경 변수가 없으면 건너뜀).
/// 프레임워크 저장소·감사·소프트 삭제 자체는 Neo.Integration.Tests 가 검증한다. 테스트마다 새 데이터베이스를 만들고 끝나면 삭제한다.
/// </summary>
[Trait("Category", "Integration")]
public class HeroesDatabaseIntegrationTests
{
    [HeroesIntegrationFact("NEO_IT_SQLSERVER")]
    public Task SqlServer_migrations_and_repositories() => RunAsync(services =>
    {
        var cs = new SqlConnectionStringBuilder(Env.Get("NEO_IT_SQLSERVER")) { InitialCatalog = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoSqlServer<HeroesDbContext>(cs, b => b.MigrationsAssembly(MigrationAssemblies.SqlServer));
    });

    [HeroesIntegrationFact("NEO_IT_MARIADB")]
    public Task MariaDb_migrations_and_repositories() => RunAsync(services =>
    {
        var cs = new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MARIADB")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoMariaDb<HeroesDbContext>(cs, "11.4", b => b.MigrationsAssembly(MigrationAssemblies.MariaDb));
    });

    [HeroesIntegrationFact("NEO_IT_POSTGRES")]
    public Task PostgreSql_migrations_and_repositories() => RunAsync(services =>
    {
        var cs = new NpgsqlConnectionStringBuilder(Env.Get("NEO_IT_POSTGRES")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoPostgreSql<HeroesDbContext>(cs, b => b.MigrationsAssembly(MigrationAssemblies.PostgreSql));
    }, postgres: true);

    [HeroesIntegrationFact("NEO_IT_MYSQL")]
    public Task MySql_migrations_and_repositories() => RunAsync(services =>
    {
        var cs = new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MYSQL")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoMySql<HeroesDbContext>(cs, "8.4", b => b.MigrationsAssembly(MigrationAssemblies.MySql));
    });

    private static async Task RunAsync(Action<IServiceCollection> configureProvider, bool postgres = false)
    {
        var clock = new FakeClock();
        await using var sp = TestServices.Build(configureProvider, clock);

        await sp.InitializeNeoDatabaseAsync<HeroesDbContext>(DatabaseInitializeMode.Migrate);
        try
        {
            int heroId;
            await using (var scope = sp.CreateAsyncScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<HeroesDbContext>();
                Assert.Empty(await context.Database.GetPendingMigrationsAsync());

                var comics = scope.ServiceProvider.GetRequiredService<IRepository<Comic, int>>();
                var heroes = scope.ServiceProvider.GetRequiredService<IRepository<Hero, int>>();
                await comics.AddAsync(new Comic(1, "Marvel"));
                var hero = Hero.Create("통합테스트", "길동", "홍", 1);
                await heroes.AddAsync(hero);
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

                heroId = hero.Id;
                Assert.True(heroId > 0);                       // DB 가 키 생성
                Assert.Equal(clock.UtcNow, hero.CreatedAtUtc);  // 감사 필드
                Assert.Equal("test-user", hero.CreatedBy);
            }

            await using (var scope = sp.CreateAsyncScope())
            {
                var hero = await scope.ServiceProvider.GetRequiredService<IRepository<Hero, int>>().GetByIdAsync(heroId);
                Assert.Equal("통합테스트", hero!.HeroName);   // 한글 저장/조회
                var count = await scope.ServiceProvider.GetRequiredService<ISqlExecutor>().ExecuteScalarAsync<long>(postgres
                    ? "SELECT COUNT(*) FROM \"Heroes\" WHERE \"IsDeleted\" = false"   // PostgreSQL: 따옴표 이름, bool
                    : "SELECT COUNT(*) FROM Heroes WHERE IsDeleted = 0");
                Assert.Equal(1, count);
            }
        }
        finally
        {
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<HeroesDbContext>().Database.EnsureDeletedAsync();
        }
    }
}

/// <summary>환경 변수가 설정된 경우에만 실행 (CI 의 integration 작업 또는 docker compose 로 DB 를 띄운 로컬).</summary>
public sealed class HeroesIntegrationFactAttribute : FactAttribute
{
    public HeroesIntegrationFactAttribute(string environmentVariable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(environmentVariable)))
            Skip = $"{environmentVariable} 미설정 — 실제 DB 통합 테스트를 건너뜁니다.";
    }
}

internal static class Env
{
    public static string Get(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidOperationException($"{name} 환경 변수가 필요합니다.");

    public static string Unique(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..(prefix.Length + 12)];
}
