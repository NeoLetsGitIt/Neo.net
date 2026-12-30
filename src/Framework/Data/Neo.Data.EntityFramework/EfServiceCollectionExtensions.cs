using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.DependencyInjection;
using Neo.Data.EntityFramework.Interceptors;
using Neo.Data.EntityFramework.Repositories;
using Neo.Data.Repositories;

namespace Neo.Data.EntityFramework;

public static partial class EfServiceCollectionExtensions
{
    /// <summary>
    /// NeoDbContext 와 범용 저장소(IRepository&lt;,&gt;), UnitOfWork, 인터셉터를 등록한다.
    /// 보통 직접 호출하지 않고 AddNeoSqlServer / AddNeoMariaDb / AddNeoSqliteMemory 를 사용한다.
    /// </summary>
    public static IServiceCollection AddNeoDbContext<TContext>(
        this IServiceCollection services,
        Action<IServiceProvider, DbContextOptionsBuilder> configureProvider)
        where TContext : DbContext
    {
        services.AddNeoCore();
        services.TryAddScoped<AuditingInterceptor>();
        services.TryAddScoped<DomainEventInterceptor>();

        services.AddDbContext<TContext>((sp, options) =>
        {
            configureProvider(sp, options);
            options.AddInterceptors(
                sp.GetRequiredService<AuditingInterceptor>(),
                sp.GetRequiredService<DomainEventInterceptor>());
        });

        services.TryAddScoped<DbContext>(sp => sp.GetRequiredService<TContext>());
        services.TryAddScoped(typeof(IRepository<,>), typeof(EfRepository<,>));
        services.TryAddScoped(typeof(IReadRepository<,>), typeof(EfRepository<,>));
        services.TryAddScoped<IUnitOfWork, EfUnitOfWork>();
        return services;
    }

    /// <summary>DB 를 초기화한다 (EnsureCreated: 개발/테스트, Migrate: 운영).</summary>
    public static async Task InitializeNeoDatabaseAsync<TContext>(
        this IServiceProvider services,
        DatabaseInitializeMode mode,
        CancellationToken cancellationToken = default)
        where TContext : DbContext
    {
        if (mode == DatabaseInitializeMode.None) return;

        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();

        if (mode == DatabaseInitializeMode.Migrate)
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        else
            await context.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 마이그레이션 없이 쓰는 SQLite 파일에, 새 버전에서 생긴 테이블과 인덱스를 더한다 (EnsureCreated 는 DB 가 이미 있으면 아무것도 하지 않는다).
    /// 있던 테이블은 건드리지 않는다 — 열이 바뀌었으면 따로 옮겨야 한다.
    /// </summary>
    public static async Task AddMissingSqliteTablesAsync<TContext>(this IServiceProvider services, CancellationToken cancellationToken = default)
        where TContext : DbContext
    {
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<TContext>().Database;
        var script = MissingOnly().Replace(database.GenerateCreateScript(), "$0IF NOT EXISTS ");
        await database.ExecuteSqlRawAsync(script.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
    }

    [GeneratedRegex("^CREATE (TABLE|INDEX|UNIQUE INDEX) ", RegexOptions.Multiline)]
    private static partial Regex MissingOnly();
}
