using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Procedures;
using MySqlConnector;
using Neo.Data.EntityFramework;
using Neo.Data.Sql;

namespace Neo.Data.MySql;

public static class MySqlServiceCollectionExtensions
{
    /// <summary>
    /// MySQL 을 EF Core(저장소/UnitOfWork)와 Dapper(ISqlExecutor) 양쪽으로 등록한다.
    /// MariaDB 와 같은 Pomelo 공급자를 쓰지만 서버 버전(SQL 방언)이 달라 마이그레이션은 따로 둔다 (MariaDB 는 Neo.Data.MariaDB).
    /// </summary>
    /// <param name="serverVersion">
    /// MySQL 서버 버전 (예: "8.0", "8.4"). 시작 시 DB 에 접속해 버전을 감지(AutoDetect)하지 않도록 명시한다.
    /// </param>
    public static IServiceCollection AddNeoMySql<TContext>(
        this IServiceCollection services,
        string connectionString,
        string serverVersion = "8.4",
        Action<MySqlDbContextOptionsBuilder>? mySqlOptions = null)
        where TContext : DbContext
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var version = new MySqlServerVersion(Version.Parse(serverVersion));
        services.AddNeoDbContext<TContext>((_, options) => options.UseMySql(connectionString, version, mySqlOptions));
        services.AddNeoMySqlConnection(connectionString);
        return services;
    }

    /// <summary>Dapper · 저장 프로시저 기술자(IProcedureExecutor) 용 MySQL 연결만 등록한다 (추가 DB 연결 시 name 지정).</summary>
    public static IServiceCollection AddNeoMySqlConnection(
        this IServiceCollection services,
        string connectionString,
        string name = DbConnectionNames.Default)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IProcedureDialect, MySqlProcedureDialect>());
        return services.AddNeoDbConnection(name, DbProvider.MySql, connectionString, cs => new MySqlConnection(cs));
    }
}
