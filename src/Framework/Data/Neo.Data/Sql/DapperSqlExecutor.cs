using System.Data;
using System.Data.Common;
using Dapper;

namespace Neo.Data.Sql;

/// <summary>
/// 직접 SQL / 저장 프로시저 실행기 (Dapper). 복잡한 조회·리포트·대량 처리처럼
/// ORM 이 맞지 않는 경우에 사용한다. EF 저장소와 함께 쓸 수 있다.
/// </summary>
public interface ISqlExecutor
{
    Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    Task<T?> ExecuteScalarAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    Task<int> ExecuteAsync(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    /// <summary>저장 프로시저를 실행하고 결과 집합을 매핑한다.</summary>
    Task<IReadOnlyList<T>> QueryProcedureAsync<T>(string procedure, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    Task<int> ExecuteProcedureAsync(string procedure, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default);

    /// <summary>하나의 트랜잭션 안에서 여러 명령을 실행한다. 예외 발생 시 롤백된다.</summary>
    Task<T> InTransactionAsync<T>(Func<DbConnection, DbTransaction, Task<T>> work, string? connectionName = null, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default);
}

public sealed class DapperSqlExecutor : ISqlExecutor
{
    private readonly IDbConnectionFactory _factory;

    public DapperSqlExecutor(IDbConnectionFactory factory)
    {
        _factory = factory;
    }

    public Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, async c => (IReadOnlyList<T>)(await c.QueryAsync<T>(Command(sql, parameters, CommandType.Text, cancellationToken)).ConfigureAwait(false)).AsList());

    public Task<T?> QuerySingleOrDefaultAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, c => c.QuerySingleOrDefaultAsync<T?>(Command(sql, parameters, CommandType.Text, cancellationToken)));

    public Task<T?> ExecuteScalarAsync<T>(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, c => c.ExecuteScalarAsync<T?>(Command(sql, parameters, CommandType.Text, cancellationToken)));

    public Task<int> ExecuteAsync(string sql, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, c => c.ExecuteAsync(Command(sql, parameters, CommandType.Text, cancellationToken)));

    public Task<IReadOnlyList<T>> QueryProcedureAsync<T>(string procedure, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, async c => (IReadOnlyList<T>)(await c.QueryAsync<T>(Command(procedure, parameters, CommandType.StoredProcedure, cancellationToken)).ConfigureAwait(false)).AsList());

    public Task<int> ExecuteProcedureAsync(string procedure, object? parameters = null, string? connectionName = null, CancellationToken cancellationToken = default)
        => RunAsync(connectionName, c => c.ExecuteAsync(Command(procedure, parameters, CommandType.StoredProcedure, cancellationToken)));

    public async Task<T> InTransactionAsync<T>(Func<DbConnection, DbTransaction, Task<T>> work, string? connectionName = null, IsolationLevel isolationLevel = IsolationLevel.ReadCommitted, CancellationToken cancellationToken = default)
    {
        await using var connection = _factory.Create(connectionName);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await work(connection, transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    private static CommandDefinition Command(string text, object? parameters, CommandType type, CancellationToken ct)
        => new(text, parameters, commandType: type, cancellationToken: ct);

    private async Task<T> RunAsync<T>(string? connectionName, Func<DbConnection, Task<T>> action)
    {
        await using var connection = _factory.Create(connectionName);
        return await action(connection).ConfigureAwait(false);
    }
}
