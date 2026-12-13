using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.Data.Sql;

namespace Neo.Data.Procedures;

/// <summary>
/// 패키지가 기대하는 DB 스키마 버전 (docs/ENTITY_CODEGEN.md §10.2). 생성 코드가 <c>&lt;도메인&gt;Schema.Version</c> 으로 만든다.
/// 버전 = 그 엔진용으로 생성한 DB 객체(테이블 · CRUD) 스크립트의 해시. DB 쪽은 같은 값을 돌려주는 프로시저
/// (<c>usp&lt;도메인&gt;SchemaVersion</c> / <c>usp_&lt;도메인&gt;_schema_version</c>, 결과 열 <c>schema_version</c>)로 함께 배포된다.
/// </summary>
/// <param name="Domain">도메인 이름 (예: Config)</param>
/// <param name="Call">버전 프로시저 기술자</param>
/// <param name="Expected">공급자 → 기대하는 버전. 없는 공급자는 검사하지 않는다 (그 엔진 출력을 만들지 않은 모델).</param>
public sealed record SchemaVersion(string Domain, ProcedureCall Call, IReadOnlyDictionary<DbProvider, string> Expected);

/// <summary>스키마 버전이 어긋났을 때: 끔 · 경고 로그(기본) · 시작 실패.</summary>
public enum SchemaVersionMode
{
    Off,
    Warn,
    Fail,
}

public sealed class NeoSchemaVersionOptions
{
    public SchemaVersionMode Mode { get; set; } = SchemaVersionMode.Warn;
}

/// <summary>검사할 도메인 하나: 버전 + 연결 이름 (등록 시점에는 모를 수 있어 서비스에서 읽는다).</summary>
public sealed record SchemaVersionRegistration(SchemaVersion Version, Func<IServiceProvider, string?> ConnectionName);

/// <summary>한 도메인의 검사 결과. Actual 이 null 이면 DB 에 버전 프로시저가 없다 (배포 전 · 이전 버전).</summary>
public sealed record SchemaVersionResult(string Domain, string? ConnectionName, DbProvider Provider, string Expected, string? Actual)
{
    public bool Matches => string.Equals(Expected, Actual, StringComparison.Ordinal);

    public override string ToString()
        => $"{Domain} 스키마 버전이 다릅니다 (연결 '{ConnectionName ?? DbConnectionNames.Default}', {Provider}): 패키지 {Expected}, DB {Actual ?? "없음 (버전 프로시저가 없다 — 배포 전이거나 이전 버전)"}. 이 패키지 버전의 DB 스크립트를 배포하세요.";
}

public static class SchemaVersionServiceCollectionExtensions
{
    /// <summary>
    /// 시작할 때 DB 스키마 버전을 확인한다 (생성 코드의 Add&lt;도메인&gt;Generated 가 부른다).
    /// 어긋나면 기본은 경고 로그 — <see cref="SetNeoSchemaVersionMode"/> 로 실패 · 끔을 고른다.
    /// </summary>
    public static IServiceCollection AddNeoSchemaVersionCheck(this IServiceCollection services, SchemaVersion version, Func<IServiceProvider, string?> connectionName)
    {
        ArgumentNullException.ThrowIfNull(version);
        services.TryAddSingleton(new NeoSchemaVersionOptions());
        services.AddSingleton(new SchemaVersionRegistration(version, connectionName));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, SchemaVersionCheckService>());
        return services;
    }

    /// <summary>스키마 버전이 어긋났을 때의 동작 (기본 <see cref="SchemaVersionMode.Warn"/>).</summary>
    public static IServiceCollection SetNeoSchemaVersionMode(this IServiceCollection services, SchemaVersionMode mode)
    {
        services.RemoveAll<NeoSchemaVersionOptions>();
        services.AddSingleton(new NeoSchemaVersionOptions { Mode = mode });
        return services;
    }
}

/// <summary>
/// 등록된 도메인마다 버전 프로시저를 불러 패키지의 버전과 비교한다. 어긋나거나 확인하지 못하면 Warn = 로그, Fail = 시작 실패.
/// </summary>
public sealed class SchemaVersionCheckService(
    IServiceProvider services,
    IEnumerable<SchemaVersionRegistration> registrations,
    NeoSchemaVersionOptions options,
    ILogger<SchemaVersionCheckService>? logger = null) : IHostedService
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Mode == SchemaVersionMode.Off) return;

        var problems = new List<string>();
        foreach (var registration in registrations)
        {
            try
            {
                if (await CheckAsync(services, registration, cancellationToken).ConfigureAwait(false) is { Matches: false } result)
                    problems.Add(result.ToString());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var message = $"{registration.Version.Domain} 스키마 버전을 확인하지 못했습니다: {ex.Message}";
                if (options.Mode == SchemaVersionMode.Fail) throw new InvalidOperationException(message, ex);
                _logger.LogWarning(ex, "{Message}", message);
            }
        }

        if (problems.Count == 0) return;
        if (options.Mode == SchemaVersionMode.Fail) throw new InvalidOperationException(string.Join(Environment.NewLine, problems));
        foreach (var problem in problems) _logger.LogWarning("{Problem}", problem);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>한 도메인을 검사한다. 이 공급자의 기대 버전이 없으면 null (검사하지 않음).</summary>
    public static async Task<SchemaVersionResult?> CheckAsync(IServiceProvider services, SchemaVersionRegistration registration, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var connectionName = registration.ConnectionName(provider);
        var dbProvider = provider.GetRequiredService<IDbConnectionFactory>().GetProvider(connectionName);
        if (!registration.Version.Expected.TryGetValue(dbProvider, out var expected)) return null;

        string? actual;
        try
        {
            var result = await provider.GetRequiredService<IProcedureExecutor>()
                .QuerySingleAsync(registration.Version.Call, [], r => r.GetString(0), new ProcOptions(connectionName), cancellationToken)
                .ConfigureAwait(false);
            actual = result.IsSuccess ? result.Value : null;
        }
        catch (DbException)
        {
            actual = null;   // 프로시저가 없다 (그 외 연결 오류도 여기로 오지만, 연결이 안 되면 앱의 다른 호출도 실패한다)
        }

        return new SchemaVersionResult(registration.Version.Domain, connectionName, dbProvider, expected, actual);
    }
}
