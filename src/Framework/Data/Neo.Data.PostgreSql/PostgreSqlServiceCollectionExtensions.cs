using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Procedures;
using Neo.Data.EntityFramework;
using Neo.Data.Sql;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Neo.Data.PostgreSql;

public static class PostgreSqlServiceCollectionExtensions
{
    /// <summary>
    /// PostgreSQL 을 EF Core(저장소/UnitOfWork)와 Dapper(ISqlExecutor) 양쪽으로 등록한다.
    /// </summary>
    /// <remarks>
    /// - 테이블·열 이름은 EF 기본값(PascalCase)을 그대로 쓰므로 직접 SQL 에서는 따옴표로 감싼다: <c>SELECT "Name" FROM "Heroes"</c>.
    /// - <see cref="DateTime"/> 은 timestamptz 로 저장되며 UTC(<see cref="DateTimeKind.Utc"/>)만 받는다.
    ///   Neo 의 감사 필드는 IClock.UtcNow 를 쓰므로 그대로 동작한다.
    /// - 재시도 실행 전략(EnableRetryOnFailure)은 사용자 트랜잭션과 함께 쓸 수 없어 기본으로 켜지 않는다.
    /// </remarks>
    public static IServiceCollection AddNeoPostgreSql<TContext>(
        this IServiceCollection services,
        string connectionString,
        Action<NpgsqlDbContextOptionsBuilder>? npgsqlOptions = null)
        where TContext : DbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddNeoDbContext<TContext>((_, options) => options.UseNpgsql(connectionString, npgsqlOptions));
        services.AddNeoPostgreSqlConnection(connectionString);
        return services;
    }

    /// <summary>Dapper · 저장 프로시저 기술자(IProcedureExecutor) 용 PostgreSQL 연결만 등록한다 (추가 DB 연결 시 name 지정).</summary>
    public static IServiceCollection AddNeoPostgreSqlConnection(
        this IServiceCollection services,
        string connectionString,
        string name = DbConnectionNames.Default)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProcedureDialect, PostgreSqlProcedureDialect>());
        return services.AddNeoDbConnection(name, DbProvider.PostgreSql, connectionString, cs => new NpgsqlConnection(cs));
    }
}
