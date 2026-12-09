using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Procedures;
using MySqlConnector;
using Neo.Data.EntityFramework;
using Neo.Data.Sql;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Neo.Data.MariaDB;

public static class MariaDbServiceCollectionExtensions
{
    /// <summary>
    /// MariaDB 를 EF Core(저장소/UnitOfWork)와 Dapper(ISqlExecutor) 양쪽으로 등록한다.
    /// </summary>
    /// <param name="serverVersion">
    /// MariaDB 서버 버전 (예: "10.11", "11.4"). 시작 시 DB 에 접속해 버전을 감지(AutoDetect)하지 않도록 명시한다.
    /// </param>
    public static IServiceCollection AddNeoMariaDb<TContext>(
        this IServiceCollection services,
        string connectionString,
        string serverVersion = "10.11",
        Action<MySqlDbContextOptionsBuilder>? mySqlOptions = null)
        where TContext : DbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var version = new MariaDbServerVersion(Version.Parse(serverVersion));
        services.AddNeoDbContext<TContext>((_, options) => options.UseMySql(connectionString, version, mySqlOptions));
        services.AddNeoMariaDbConnection(connectionString);
        return services;
    }

    /// <summary>Dapper · 저장 프로시저 기술자(IProcedureExecutor) 용 MariaDB 연결만 등록한다 (추가 DB 연결 시 name 지정).</summary>
    public static IServiceCollection AddNeoMariaDbConnection(
        this IServiceCollection services,
        string connectionString,
        string name = DbConnectionNames.Default)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProcedureDialect, MariaDbProcedureDialect>());
        return services.AddNeoDbConnection(name, DbProvider.MariaDb, connectionString, cs => new MySqlConnection(cs));
    }
}
