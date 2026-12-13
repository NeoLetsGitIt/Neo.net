using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.EntityFramework;
using Neo.Data.Procedures;
using Neo.Data.Sql;

namespace Neo.Data.SqlServer;

public static class SqlServerServiceCollectionExtensions
{
    /// <summary>
    /// SQL Server 를 EF Core(저장소/UnitOfWork)와 Dapper(ISqlExecutor) 양쪽으로 등록한다.
    /// </summary>
    /// <remarks>
    /// 재시도 실행 전략(EnableRetryOnFailure)은 사용자 트랜잭션(BeginTransaction)과 함께 쓸 수 없으므로
    /// 기본으로 켜지 않는다. 필요하면 <paramref name="sqlServerOptions"/> 에서 켠다.
    /// </remarks>
    public static IServiceCollection AddNeoSqlServer<TContext>(
        this IServiceCollection services,
        string connectionString,
        Action<SqlServerDbContextOptionsBuilder>? sqlServerOptions = null)
        where TContext : DbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddNeoDbContext<TContext>((_, options) => options.UseSqlServer(connectionString, sqlServerOptions));
        services.AddNeoSqlServerConnection(connectionString);
        return services;
    }

    /// <summary>Dapper · 저장 프로시저 기술자(IProcedureExecutor) 용 SQL Server 연결만 등록한다 (추가 DB 연결 시 name 지정).</summary>
    public static IServiceCollection AddNeoSqlServerConnection(
        this IServiceCollection services,
        string connectionString,
        string name = DbConnectionNames.Default)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProcedureDialect, SqlServerProcedureDialect>());
        return services.AddNeoDbConnection(name, DbProvider.SqlServer, connectionString, cs => new SqlConnection(cs));
    }
}
