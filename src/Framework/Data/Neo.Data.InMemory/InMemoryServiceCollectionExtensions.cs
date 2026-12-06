using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.DependencyInjection;
using Neo.Data.EntityFramework;
using Neo.Data.Repositories;
using Neo.Data.Sql;

namespace Neo.Data.InMemory;

public static class InMemoryServiceCollectionExtensions
{
    /// <summary>
    /// SQLite 메모리 DB 를 EF Core + Dapper 로 등록한다. 관계형 DB 와 동일하게 동작하므로
    /// 개발/통합 테스트에서 SQL Server·MariaDB 대신 사용하기 좋다. (프로세스 종료 시 데이터 소멸)
    /// </summary>
    public static IServiceCollection AddNeoSqliteMemory<TContext>(this IServiceCollection services, string databaseName = "NeoMemoryDb")
        where TContext : DbContext
    {
        var database = new SqliteMemoryDatabase(databaseName);
        services.AddSingleton(database);
        services.AddNeoDbContext<TContext>((_, options) => options.UseSqlite(database.ConnectionString));
        services.AddNeoDbConnection(DbConnectionNames.Default, DbProvider.SqliteMemory, database.ConnectionString, cs => new SqliteConnection(cs));
        return services;
    }

    /// <summary>ConcurrentDictionary 기반 순수 메모리 저장소를 IRepository&lt;,&gt; 로 등록한다.</summary>
    public static IServiceCollection AddNeoInMemoryStore(this IServiceCollection services)
    {
        services.AddNeoCore();
        services.TryAddSingleton<InMemoryDataStore>();
        services.TryAddScoped(typeof(InMemoryRepository<,>));
        services.TryAddScoped(typeof(IRepository<,>), typeof(InMemoryRepository<,>));
        services.TryAddScoped(typeof(IReadRepository<,>), typeof(InMemoryRepository<,>));
        services.TryAddScoped<IUnitOfWork, InMemoryUnitOfWork>();
        return services;
    }
}
