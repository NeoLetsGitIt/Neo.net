using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.Core.Exceptions;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.Sql;

namespace Neo.Data.Procedures;

/// <summary>
/// <see cref="ProcedureCall"/> 실행기. 생성 코드(Repository)가 부른다.
/// 결과 코드 · 예상된 DB 예외는 <see cref="Result"/> 의 실패로, 그 밖의 실패(코드 1, 모르는 코드, 모르는 예외)는 예외로 돌려준다.
/// </summary>
public interface IProcedureExecutor
{
    /// <summary>결과 행 없이 실행한다 (Delete 등).</summary>
    Task<Result> ExecuteAsync(ProcedureCall call, ProcArgs args, ProcOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>첫 결과 집합의 첫 행. 행이 없으면 <see cref="ErrorType.NotFound"/>.</summary>
    Task<Result<T>> QuerySingleAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default);

    /// <summary>첫 결과 집합의 모든 행.</summary>
    Task<Result<IReadOnlyList<T>>> QueryAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default);
}

public sealed class ProcedureExecutor : IProcedureExecutor
{
    private readonly IDbConnectionFactory _connections;
    private readonly Dictionary<DbProvider, IProcedureDialect> _dialects;
    private readonly ILogger _logger;

    public ProcedureExecutor(IDbConnectionFactory connections, IEnumerable<IProcedureDialect> dialects, ILogger<ProcedureExecutor>? logger = null)
    {
        _connections = connections;
        _dialects = [];
        foreach (var dialect in dialects) _dialects[dialect.Provider] = dialect;   // 나중 등록이 우선
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    public async Task<Result> ExecuteAsync(ProcedureCall call, ProcArgs args, ProcOptions? options = null, CancellationToken cancellationToken = default)
    {
        var outcome = await RunAsync<object?>(call, args, map: null, options, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } error ? Result.Failure(error) : Result.Success();
    }

    public async Task<Result<T>> QuerySingleAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var outcome = await RunAsync(call, args, map, options, cancellationToken).ConfigureAwait(false);
        if (outcome.Error is { } error) return Result.Failure<T>(error);
        return outcome.Rows.Count > 0 ? Result.Success(outcome.Rows[0]) : Result.Failure<T>(NotFound(call, args));
    }

    public async Task<Result<IReadOnlyList<T>>> QueryAsync<T>(ProcedureCall call, ProcArgs args, Func<DbDataReader, T> map, ProcOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(map);
        var outcome = await RunAsync(call, args, map, options, cancellationToken).ConfigureAwait(false);
        return outcome.Error is { } error ? Result.Failure<IReadOnlyList<T>>(error) : Result.Success<IReadOnlyList<T>>(outcome.Rows);
    }

    private async Task<(List<T> Rows, Error? Error)> RunAsync<T>(
        ProcedureCall call, ProcArgs args, Func<DbDataReader, T>? map, ProcOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(args);
        options ??= ProcOptions.Default;

        var transaction = options.Transaction;
        var connection = transaction?.Connection;
        var owned = connection is null;
        connection ??= _connections.Create(options.ConnectionName);
        var dialect = DialectFor(options.ConnectionName);   // 트랜잭션을 넘길 때도 연결 이름은 그 트랜잭션의 연결과 같아야 한다

        try
        {
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            dialect.Prepare(command, call, args);
            if (_logger.IsEnabled(LogLevel.Debug))
                _logger.LogDebug("프로시저 실행 {Call}: {Command}", call, dialect.Describe(command));

            // 결과 행 하나로 오는 OUTPUT (PostgreSQL · MySQL): OUTPUT 논리 이름 → 열 이름. RowOutputs 에 있으면 행이 없을 때 NotFound
            Dictionary<string, string>? rowOutputs = null;
            var rowRequired = false;
            if (dialect.OutputsInRow)
            {
                IReadOnlyDictionary<string, string>? mapped = null;
                rowRequired = call.RowOutputs?.TryGetValue(dialect.Provider, out mapped) == true;
                rowOutputs = call.Parameters
                    .Where(p => p.Direction != ProcParamDirection.Input)
                    .ToDictionary(p => p.Name, p => mapped?.GetValueOrDefault(p.Name) ?? p.Name, StringComparer.Ordinal);
            }

            var rows = new List<T>();
            var sawRow = false;
            try
            {
                await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                {
                    while ((map is not null || ((rowRequired || rowOutputs is { Count: > 0 }) && !sawRow))
                           && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (!sawRow && rowOutputs is { Count: > 0 }) ReadOutputs(reader, rowOutputs, args);
                        sawRow = true;
                        if (map is not null) rows.Add(map(reader));
                    }
                    // 나머지 결과 집합을 비워야 OUTPUT · RETURN 값을 읽을 수 있다
                    while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false))
                    {
                    }
                }
            }
            catch (DbException ex) when (dialect.Translate(ex, call) is { } translated)
            {
                _logger.LogDebug(ex, "프로시저 {Call} 의 DB 오류를 {Code} 로 바꿨습니다.", call, translated.Code);
                return (rows, translated);
            }
            catch (DbException ex)
            {
                // SQL Server: RAISERROR(…, 16) 뒤 RETURN n,  PostgreSQL · MySQL: SQLSTATE <접두어>00n.
                // 필터가 아니라 여기서 묻는다 — SQL Server 의 RETURN 값은 reader 가 닫힌 뒤에야 읽을 수 있다
                if (dialect.Raised(ex, command, call, args) is not { } raised) throw;
                _logger.LogDebug("프로시저 {Call} 이(가) 코드 {Code} 와 메시지를 돌려주었습니다: {Message}", call, raised.Code, raised.Message);
                return ([], ToError(raised.Code, call, args, raised.Message));
            }

            var code = dialect.Complete(command, call, args);
            if (code == ErrorDomain.Success && rowRequired && !sawRow) return (rows, NotFound(call, args));
            return (rows, ToError(code, call, args));
        }
        finally
        {
            if (owned) await connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private IProcedureDialect DialectFor(string? connectionName)
    {
        var provider = _connections.GetProvider(connectionName);
        if (_dialects.TryGetValue(provider, out var dialect)) return dialect;

        throw new InvalidOperationException(
            $"{provider} 의 저장 프로시저 dialect 가 등록되지 않았습니다. 공급자 패키지의 연결 등록 메서드(예: AddNeoSqlServerConnection)로 연결을 등록하세요.");
    }

    /// <summary>
    /// 결과 코드 → 실패. 0 은 null. 잘못된 인자(2)는 프로시저가 알린 메시지가 있으면 그것을 쓴다 (어느 인자가 왜 틀렸는지).
    /// 나머지 코드는 문구 키의 (지역화된) 문구를 쓴다.
    /// </summary>
    internal static Error? ToError(int code, ProcedureCall call, ProcArgs args, string? message = null) => code switch
    {
        ErrorDomain.Success => null,
        ErrorDomain.InvalidParameter => Error.Validation(message ?? NeoText.Get("neo.error.validation")),
        ErrorDomain.NotFound => NotFound(call, args),
        ErrorDomain.VersionMismatch => Error.VersionMismatch(),
        ErrorDomain.ReferenceViolation => Error.Conflict("reference", NeoText.Get("neo.error.reference")),
        _ when call.Errors.Codes.TryGetValue(code, out var domainError)
            => new Error(domainError.Key, NeoText.Get(domainError.Key), domainError.Type),
        ErrorDomain.Exception => throw new NeoException(
            $"저장 프로시저 {call} 이(가) 실패했습니다 (코드 1 — DB 오류 로그를 확인하세요).", "procedure_failed"),
        _ => throw new NeoException($"저장 프로시저 {call} 이(가) 알 수 없는 코드 {code} 를 돌려주었습니다.", "procedure_failed"),
    };

    /// <summary>첫 결과 행의 열 → OUTPUT 값 (열 이름은 대소문자 무시, 없는 열은 건너뛴다).</summary>
    private static void ReadOutputs(DbDataReader reader, Dictionary<string, string> outputs, ProcArgs args)
    {
        var ordinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++) ordinals.TryAdd(reader.GetName(i), i);
        foreach (var (name, column) in outputs)
        {
            if (ordinals.TryGetValue(column, out var ordinal))
                args[name] = reader.IsDBNull(ordinal) ? null : reader.GetValue(ordinal);
        }
    }

    private static Error NotFound(ProcedureCall call, ProcArgs args)
    {
        var keys = call.Parameters
            .Where(p => p.Direction != ProcParamDirection.Output && args.TryGetValue(p.Name, out var v) && v is not null)
            .Select(p => Convert.ToString(args[p.Name], System.Globalization.CultureInfo.InvariantCulture));
        return Error.NotFound("not_found", NeoText.Get("neo.error.not_found", call.Subject ?? call.Name, string.Join(", ", keys)));
    }
}
