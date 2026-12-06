using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Neo.Core.Specifications;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Npgsql;
using Neo.Data.Repositories;
using Neo.Data.Sql;
using Neo.Data.SqlServer;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Neo.Core.Domain;
using Neo.Testing;

namespace Neo.Integration.Tests;

/// <summary>
/// 실제 SQL Server / MariaDB / PostgreSQL / MySQL 에서 저장소·Dapper·감사·소프트 삭제·트랜잭션을 검증한다 (테스트 전용 DbContext, EnsureCreated).
/// 서비스별 마이그레이션 적용은 각 서비스 테스트가 맡는다 (예: Neo.Heroes.Tests 의 HeroesDatabaseIntegrationTests).
/// 테스트마다 새 데이터베이스를 만들고 끝나면 삭제한다.
/// </summary>
public class DatabaseTests
{
    [IntegrationFact("NEO_IT_SQLSERVER")]
    public Task SqlServer_repositories_audit_and_soft_delete() => RunAsync(services =>
    {
        var cs = new SqlConnectionStringBuilder(Env.Get("NEO_IT_SQLSERVER")) { InitialCatalog = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoSqlServer<ItDbContext>(cs);
    });

    [IntegrationFact("NEO_IT_MARIADB")]
    public Task MariaDb_repositories_audit_and_soft_delete() => RunAsync(services =>
    {
        var cs = new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MARIADB")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoMariaDb<ItDbContext>(cs, "11.4");
    });

    [IntegrationFact("NEO_IT_POSTGRES")]
    public Task PostgreSql_repositories_audit_and_soft_delete() => RunAsync(services =>
    {
        var cs = new NpgsqlConnectionStringBuilder(Env.Get("NEO_IT_POSTGRES")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoPostgreSql<ItDbContext>(cs);
    }, postgres: true);

    [IntegrationFact("NEO_IT_MYSQL")]
    public Task MySql_repositories_audit_and_soft_delete() => RunAsync(services =>
    {
        var cs = new MySqlConnectionStringBuilder(Env.Get("NEO_IT_MYSQL")) { Database = Env.Unique("neo_it_") }.ConnectionString;
        services.AddNeoMySql<ItDbContext>(cs, "8.4");
    });

    /// <summary>직접 SQL: PostgreSQL 은 EF 가 만든 PascalCase 이름을 따옴표로 감싸고, bool 은 true/false 로 비교한다.</summary>
    private static string CountArticles(bool deleted, bool postgres) => postgres
        ? $"SELECT COUNT(*) FROM \"Articles\" WHERE \"IsDeleted\" = {(deleted ? "true" : "false")}"
        : $"SELECT COUNT(*) FROM Articles WHERE IsDeleted = {(deleted ? 1 : 0)}";

    private static async Task RunAsync(Action<IServiceCollection> configureProvider, bool postgres = false)
    {
        var clock = new FakeClock();
        await using var sp = TestServices.Build(configureProvider, clock);

        await sp.InitializeNeoDatabaseAsync<ItDbContext>(DatabaseInitializeMode.EnsureCreated);
        try
        {
            int articleId;
            await using (var scope = sp.CreateAsyncScope())
            {
                var articles = scope.ServiceProvider.GetRequiredService<IRepository<Article, int>>();
                var article = Article.Create("통합테스트");
                await articles.AddAsync(article);
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

                articleId = article.Id;
                Assert.True(articleId > 0);                       // DB 가 키 생성
                Assert.Equal(clock.UtcNow, article.CreatedAtUtc);  // 감사 필드
                Assert.Equal("test-user", article.CreatedBy);
            }

            await using (var scope = sp.CreateAsyncScope())
            {
                var articles = scope.ServiceProvider.GetRequiredService<IRepository<Article, int>>();
                var page = await articles.PageAsync(new(1, 10), new WhereSpecification<Article>(a => a.Title == "통합테스트"));
                Assert.Equal("통합테스트", Assert.Single(page.Items).Title);   // 한글 저장/조회

                var sql = scope.ServiceProvider.GetRequiredService<ISqlExecutor>();
                var count = await sql.ExecuteScalarAsync<long>(CountArticles(deleted: false, postgres));
                Assert.Equal(1, count);

                await articles.RemoveAsync((await articles.GetByIdAsync(articleId))!);
                await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
            }

            await using (var scope = sp.CreateAsyncScope())
            {
                Assert.Null(await scope.ServiceProvider.GetRequiredService<IRepository<Article, int>>().GetByIdAsync(articleId));
                var raw = await scope.ServiceProvider.GetRequiredService<ISqlExecutor>().ExecuteScalarAsync<long>(CountArticles(deleted: true, postgres));
                Assert.Equal(1, raw); // 소프트 삭제: 행은 남아 있다

                // 트랜잭션 롤백
                var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
                await using (var tx = await uow.BeginTransactionAsync())
                {
                    await scope.ServiceProvider.GetRequiredService<IRepository<Article, int>>().AddAsync(Article.Create("롤백"));
                    await uow.SaveChangesAsync();
                    await tx.RollbackAsync();
                }
            }

            await using (var scope = sp.CreateAsyncScope())
            {
                var any = await scope.ServiceProvider.GetRequiredService<IRepository<Article, int>>().AnyAsync(new WhereSpecification<Article>(a => a.Title == "롤백"));
                Assert.False(any);
            }
        }
        finally
        {
            await using var scope = sp.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ItDbContext>().Database.EnsureDeletedAsync();
        }
    }
}

/// <summary>통합 테스트 전용 엔터티: DB 생성 키, 감사 필드, 소프트 삭제.</summary>
public sealed class Article : AggregateRoot<int>, IAuditable, ISoftDeletable
{
    private Article()
    {
    }

    public string Title { get; private set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }

    public static Article Create(string title) => new() { Title = title };
}

public sealed class ItDbContext(DbContextOptions<ItDbContext> options) : NeoDbContext(options)
{
    public DbSet<Article> Articles => Set<Article>();
}

internal sealed class ArticleConfiguration : IEntityTypeConfiguration<Article>
{
    public void Configure(EntityTypeBuilder<Article> b)
    {
        b.ToTable("Articles");
        b.Property(a => a.Title).IsRequired().HasMaxLength(100);
        b.Property(a => a.CreatedBy).HasMaxLength(450);
        b.Property(a => a.UpdatedBy).HasMaxLength(450);
        b.Property(a => a.DeletedBy).HasMaxLength(450);
    }
}
