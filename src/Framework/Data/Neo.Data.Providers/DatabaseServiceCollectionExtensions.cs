using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data.InMemory;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.SqlServer;

namespace Neo.Data;

/// <summary>
/// 공급자별 EF 마이그레이션 어셈블리 이름 — EF Core 는 공급자마다 마이그레이션을 따로 둔다 (서비스 템플릿: Neo.&lt;이름&gt;.Migrations.&lt;엔진&gt;).
/// null 이면 DbContext 어셈블리에서 찾는다.
/// </summary>
public sealed record MigrationAssemblies(string? SqlServer = null, string? PostgreSql = null, string? MySql = null, string? MariaDb = null)
{
    /// <summary>템플릿 규칙의 이름: <c>&lt;prefix&gt;.SqlServer</c> · <c>.PostgreSql</c> · <c>.MySql</c> · <c>.MariaDb</c> (예: <c>Neo.Todo.Migrations</c>).</summary>
    public static MigrationAssemblies ByConvention(string prefix)
        => new($"{prefix}.SqlServer", $"{prefix}.PostgreSql", $"{prefix}.MySql", $"{prefix}.MariaDb");
}

public static class DatabaseServiceCollectionExtensions
{
    /// <summary>
    /// 설정(<see cref="DatabaseOptions"/>, <c>Neo:Database</c>)의 공급자로 DbContext · 연결(ISqlExecutor · IProcedureExecutor)을 등록하고
    /// <see cref="DatabaseOptions"/> 를 싱글턴으로 넣는다. 서비스마다 복사하던 공급자 switch 를 대신한다.
    /// <list type="bullet">
    /// <item>SqlServer · PostgreSql · MySql · MariaDb — <c>ConnectionString</c> 필요, 마이그레이션은 <paramref name="migrations"/> 의 어셈블리</item>
    /// <item>SqliteMemory — 개발 · 테스트용 메모리 DB (<c>DatabaseName</c>)</item>
    /// <item>그 밖(InMemory · 파일 저장소)은 EF DbContext 가 없어 쓸 수 없다 (NotSupportedException)</item>
    /// </list>
    /// </summary>
    /// <param name="configure">공급자별 EF 옵션을 더 줄 때 (예: 재시도 실행 전략). 마이그레이션 어셈블리는 이미 정했다.</param>
    public static IServiceCollection AddNeoDatabase<TContext>(
        this IServiceCollection services,
        DatabaseOptions db,
        MigrationAssemblies? migrations = null,
        Action<DbProvider, object>? configure = null)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(db);
        migrations ??= new MigrationAssemblies();
        services.AddSingleton(db);

        switch (db.Provider)
        {
            case DbProvider.SqlServer:
                services.AddNeoSqlServer<TContext>(Require(db), b =>
                {
                    if (migrations.SqlServer is { } assembly) b.MigrationsAssembly(assembly);
                    configure?.Invoke(DbProvider.SqlServer, b);
                });
                break;
            case DbProvider.PostgreSql:
                services.AddNeoPostgreSql<TContext>(Require(db), b =>
                {
                    if (migrations.PostgreSql is { } assembly) b.MigrationsAssembly(assembly);
                    configure?.Invoke(DbProvider.PostgreSql, b);
                });
                break;
            case DbProvider.MySql:
                services.AddNeoMySql<TContext>(Require(db), db.ServerVersion ?? "8.4", b =>
                {
                    if (migrations.MySql is { } assembly) b.MigrationsAssembly(assembly);
                    configure?.Invoke(DbProvider.MySql, b);
                });
                break;
            case DbProvider.MariaDb:
                services.AddNeoMariaDb<TContext>(Require(db), db.ServerVersion ?? "10.11", b =>
                {
                    if (migrations.MariaDb is { } assembly) b.MigrationsAssembly(assembly);
                    configure?.Invoke(DbProvider.MariaDb, b);
                });
                break;
            case DbProvider.SqliteMemory:
                services.AddNeoSqliteMemory<TContext>(db.DatabaseName);
                break;
            default:
                throw new NotSupportedException($"{db.Provider} 공급자는 EF Core DbContext 가 없어 AddNeoDatabase 로 등록할 수 없습니다 (SqlServer · PostgreSql · MySql · MariaDb · SqliteMemory).");
        }
        return services;
    }

    private static string Require(DatabaseOptions db)
        => string.IsNullOrWhiteSpace(db.ConnectionString)
            ? throw new InvalidOperationException($"{DatabaseOptions.SectionName}:ConnectionString 이 필요합니다 ({db.Provider}).")
            : db.ConnectionString;
}
