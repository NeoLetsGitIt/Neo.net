using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.Files;
using Neo.Data.Files.Serialization;
using Neo.Data.InMemory;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.Repositories;
using Neo.Data.SqlServer;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.Sample.Domain.Products;
using Neo.Sample.Infrastructure.Persistence;

namespace Neo.Sample.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// 설정(Neo:Database:Provider)에 따라 저장소를 선택한다.
    /// 애플리케이션/도메인 코드는 IRepository 에만 의존하므로 공급자를 바꿔도 수정할 필요가 없다.
    /// </summary>
    public static IServiceCollection AddSampleInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        services.AddSingleton(options);

        switch (options.Provider)
        {
            case DbProvider.SqlServer:
                services.AddNeoSqlServer<SampleDbContext>(RequireConnectionString(options), b => b.MigrationsAssembly(MigrationAssemblies.SqlServer));
                break;
            case DbProvider.MariaDb:
                services.AddNeoMariaDb<SampleDbContext>(RequireConnectionString(options), options.ServerVersion ?? "10.11", b => b.MigrationsAssembly(MigrationAssemblies.MariaDb));
                break;
            case DbProvider.PostgreSql:
                services.AddNeoPostgreSql<SampleDbContext>(RequireConnectionString(options), b => b.MigrationsAssembly(MigrationAssemblies.PostgreSql));
                break;
            case DbProvider.MySql:
                services.AddNeoMySql<SampleDbContext>(RequireConnectionString(options), options.ServerVersion ?? "8.4", b => b.MigrationsAssembly(MigrationAssemblies.MySql));
                break;
            case DbProvider.SqliteMemory:
                services.AddNeoSqliteMemory<SampleDbContext>(options.DatabaseName);
                break;
            case DbProvider.InMemory:
                services.AddNeoInMemoryStore();
                break;
            case DbProvider.JsonFile:
            case DbProvider.XmlFile:
                services.AddNeoFileDatabase(o =>
                {
                    o.RootPath = options.FilePath;
                    o.Format = options.Provider == DbProvider.XmlFile ? DataFormat.Xml : DataFormat.Json;
                });
                break;
            default:
                throw new InvalidOperationException($"지원하지 않는 DB 공급자: {options.Provider}");
        }

        services.AddNeoInfrastructure(handlerAssemblies: typeof(DependencyInjection).Assembly);

        // Neo:Redis 가 있으면 캐시·분산 잠금·DataProtection 키 공유를 Redis 로 (여러 인스턴스 운영 시)
        if (configuration.GetSection(RedisOptions.SectionName).Exists())
            services.AddNeoRedis(o => configuration.GetSection(RedisOptions.SectionName).Bind(o));

        return services;
    }

    /// <summary>DB 스키마 생성/마이그레이션 및 초기 데이터 투입.</summary>
    public static async Task InitializeSampleDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var options = services.GetRequiredService<DatabaseOptions>();

        if (options.Provider is DbProvider.SqlServer or DbProvider.MariaDb or DbProvider.PostgreSql or DbProvider.MySql or DbProvider.SqliteMemory)
            await services.InitializeNeoDatabaseAsync<SampleDbContext>(options.InitializeMode, cancellationToken);

        if (!options.Seed) return;

        await using var scope = services.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<IRepository<Product, Guid>>();
        if (await products.AnyAsync(cancellationToken: cancellationToken)) return;

        await products.AddAsync(Product.Create("무선 키보드", 59_000m, 30, "저소음 기계식 스위치"), cancellationToken);
        await products.AddAsync(Product.Create("게이밍 마우스", 45_000m, 50, "16,000 DPI"), cancellationToken);
        await products.AddAsync(Product.Create("27인치 모니터", 329_000m, 10, "QHD 165Hz"), cancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
    }

    private static string RequireConnectionString(DatabaseOptions options)
        => string.IsNullOrWhiteSpace(options.ConnectionString)
            ? throw new InvalidOperationException($"{DatabaseOptions.SectionName}:ConnectionString 이 필요합니다 ({options.Provider}).")
            : options.ConnectionString;
}
