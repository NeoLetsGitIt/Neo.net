using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Procedures;

namespace Neo.Data.Sql;

/// <summary>이름으로 구분되는 DB 연결 등록 정보. 한 서비스가 여러 DB 를 사용할 수 있다.</summary>
public sealed record DbConnectionRegistration(
    string Name,
    DbProvider Provider,
    string ConnectionString,
    Func<string, DbConnection> Factory);

public interface IDbConnectionFactory
{
    /// <summary>새 (열리지 않은) 연결을 만든다. 호출자가 Dispose 해야 한다.</summary>
    DbConnection Create(string? name = null);

    DbProvider GetProvider(string? name = null);

    IReadOnlyCollection<string> Names { get; }
}

internal sealed class DbConnectionFactory : IDbConnectionFactory
{
    private readonly Dictionary<string, DbConnectionRegistration> _registrations;

    public DbConnectionFactory(IEnumerable<DbConnectionRegistration> registrations)
    {
        _registrations = new Dictionary<string, DbConnectionRegistration>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in registrations) _registrations[r.Name] = r; // 나중 등록이 우선
    }

    public IReadOnlyCollection<string> Names => _registrations.Keys;

    public DbConnection Create(string? name = null)
    {
        var r = Get(name);
        return r.Factory(r.ConnectionString);
    }

    public DbProvider GetProvider(string? name = null) => Get(name).Provider;

    private DbConnectionRegistration Get(string? name)
    {
        name ??= DbConnectionNames.Default;
        return _registrations.TryGetValue(name, out var r)
            ? r
            : throw new InvalidOperationException($"DB 연결 '{name}' 이(가) 등록되지 않았습니다. AddNeoSqlServer/AddNeoMariaDb 등으로 등록하세요.");
    }
}

public static class DbConnectionServiceCollectionExtensions
{
    /// <summary>Dapper 기반 SQL 실행을 위한 DB 연결을 등록한다. 공급자 패키지의 확장 메서드가 내부적으로 호출한다.</summary>
    public static IServiceCollection AddNeoDbConnection(
        this IServiceCollection services,
        string name,
        DbProvider provider,
        string connectionString,
        Func<string, DbConnection> factory)
    {
        services.AddSingleton(new DbConnectionRegistration(name, provider, connectionString, factory));
        services.TryAddSingleton<IDbConnectionFactory, DbConnectionFactory>();
        services.TryAddScoped<ISqlExecutor, DapperSqlExecutor>();
        services.TryAddScoped<IProcedureExecutor, ProcedureExecutor>();   // 저장 프로시저 기술자 실행 (dialect 는 공급자 패키지가 등록)
        return services;
    }
}
