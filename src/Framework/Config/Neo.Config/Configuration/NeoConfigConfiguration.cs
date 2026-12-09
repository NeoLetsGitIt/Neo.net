using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Config.Contracts;
using Neo.Core.Results;

namespace Neo.Config.Configuration;

/// <summary>
/// CommonDB 설정 값을 <see cref="IConfiguration"/> 으로 읽는 옵션 (<c>builder.Configuration.AddNeoConfig(...)</c>).
/// 값은 uspConfigGetList 결과 — 이 호스트의 지역 값이 있으면 지역, 없으면 전역 (등록되지 않은 호스트는 전역만).
/// </summary>
public sealed class NeoConfigSourceOptions
{
    /// <summary>서버 종류 (ConfigServer.server_type). 필수.</summary>
    public byte ServerType { get; set; }

    /// <summary>지역 값을 고를 호스트 이름. 기본 <see cref="Environment.MachineName"/>. null 이면 전역 값만.</summary>
    public string? HostName { get; set; } = Environment.MachineName;

    /// <summary>채널. null 이면 모든 채널 — 채널끼리 같은 경로가 있으면 어느 값인지 정할 수 없어 읽기가 실패한다.</summary>
    public string? Channel { get; set; }

    /// <summary>읽을 경로 (그 아래 전부). 키는 경로 그대로다: <c>/db/port</c> → <c>db:port</c>.</summary>
    public string Path { get; set; } = "/";

    /// <summary>다시 읽는 간격. null 이면 시작할 때 한 번만. 값이 바뀌었을 때만 변경 알림(IOptionsMonitor 등)을 보낸다.</summary>
    public TimeSpan? ReloadInterval { get; set; }

    /// <summary>true 면 시작할 때 DB 를 읽지 못해도 빈 설정으로 계속한다 (기본: 예외 — 설정 없이 뜨지 않게).</summary>
    public bool Optional { get; set; }

    /// <summary>다시 읽다가 실패했을 때 (값은 이전 그대로 둔다). 로그를 남기려면 여기서.</summary>
    public Action<Exception>? OnReloadError { get; set; }

    /// <summary>
    /// 설정을 읽을 DB 연결 등록 — 예: <c>s =&gt; s.AddNeoSqlServerConnection(cs, "CommonDB")</c>.
    /// 앱의 DI 가 만들어지기 전이라 공급자가 따로 작은 서비스 공급자를 만든다.
    /// </summary>
    public Action<IServiceCollection>? Database { get; set; }

    /// <summary>연결 이름 (<see cref="Database"/> 에서 등록한 이름, 없으면 기본 연결).</summary>
    public string? ConnectionName { get; set; }

    /// <summary>시험 · 특수 용도: 설정 목록을 읽는 함수를 직접 준다 (<see cref="Database"/> 대신).</summary>
    public Func<NeoConfigSourceOptions, CancellationToken, Task<Result<IReadOnlyList<ConfigEntry>>>>? Reader { get; set; }
}

public static class NeoConfigConfigurationExtensions
{
    /// <summary>
    /// CommonDB 설정(Neo.Config)을 설정 공급자로 더한다. 나중에 더한 공급자가 이기므로, 파일 · 환경 변수보다 DB 를 우선하려면 마지막에 부른다.
    /// <code>
    /// builder.Configuration.AddNeoConfig(o =>
    /// {
    ///     o.ServerType = 1;
    ///     o.Database = s => s.AddNeoSqlServerConnection(builder.Configuration.GetConnectionString("CommonDB")!, "CommonDB");
    ///     o.ConnectionName = "CommonDB";
    ///     o.ReloadInterval = TimeSpan.FromMinutes(1);
    /// });
    /// </code>
    /// </summary>
    public static IConfigurationBuilder AddNeoConfig(this IConfigurationBuilder builder, Action<NeoConfigSourceOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var options = new NeoConfigSourceOptions();
        configure(options);
        if (options.ServerType == 0) throw new ArgumentException("NeoConfigSourceOptions.ServerType 이 필요합니다.", nameof(configure));
        if (options.Reader is null && options.Database is null)
            throw new ArgumentException("NeoConfigSourceOptions.Database (DB 연결 등록) 가 필요합니다.", nameof(configure));
        return builder.Add(new NeoConfigConfigurationSource(options));
    }
}

public sealed class NeoConfigConfigurationSource(NeoConfigSourceOptions options) : IConfigurationSource
{
    public NeoConfigSourceOptions Options { get; } = options;

    public IConfigurationProvider Build(IConfigurationBuilder builder) => new NeoConfigConfigurationProvider(Options);
}

/// <summary>
/// CommonDB 설정 → IConfiguration. 경로 <c>/a/b</c> 는 키 <c>a:b</c>, list(JSON 배열)는 <c>a:b:0</c> · <c>a:b:1</c> …,
/// 배열 안의 객체는 <c>a:b:0:x</c>. null 값은 null. 객체 노드 자체는 키가 아니다 (자식으로만).
/// 비밀(secret) 값은 실제 값으로 읽는다 (uspConfigGetList 의 RevealSecrets) — API 응답에서만 가려진다.
/// </summary>
public sealed class NeoConfigConfigurationProvider : ConfigurationProvider, IDisposable
{
    private readonly NeoConfigSourceOptions _options;
    private readonly Func<NeoConfigSourceOptions, CancellationToken, Task<Result<IReadOnlyList<ConfigEntry>>>> _reader;
    private readonly ServiceProvider? _services;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Timer? _timer;
    private bool _disposed;

    public NeoConfigConfigurationProvider(NeoConfigSourceOptions options)
    {
        _options = options;
        if (options.Reader is not null)
        {
            _reader = options.Reader;
        }
        else
        {
            var services = new ServiceCollection();
            options.Database!(services);
            services.AddNeoConfig(options.ConnectionName);
            _services = services.BuildServiceProvider();
            _reader = ReadFromDatabaseAsync;
        }
    }

    public override void Load()
    {
        try
        {
            Data = LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (Exception) when (_options.Optional)
        {
            Data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }

        if (_options.ReloadInterval is { } interval && _timer is null && !_disposed)
            _timer = new Timer(_ => _ = ReloadAsync(), null, interval, interval);
    }

    /// <summary>지금 다시 읽는다. 값이 바뀌었으면 true (변경 알림을 보냈다). 실패하면 이전 값을 두고 예외를 그대로 던진다.</summary>
    public async Task<bool> ReloadNowAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var data = await LoadAsync(cancellationToken).ConfigureAwait(false);
            if (SameAs(data)) return false;
            Data = data;
        }
        finally
        {
            _gate.Release();
        }
        OnReload();
        return true;
    }

    private async Task ReloadAsync()
    {
        if (_disposed) return;
        try
        {
            await ReloadNowAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _options.OnReloadError?.Invoke(ex);
        }
    }

    private bool SameAs(IDictionary<string, string?> data)
        => data.Count == Data.Count && data.All(x => Data.TryGetValue(x.Key, out var old) && old == x.Value);

    private async Task<IDictionary<string, string?>> LoadAsync(CancellationToken cancellationToken)
    {
        var result = await _reader(_options, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            // 경로가 없으면 (아직 등록한 설정이 없으면) 빈 설정 — 그 밖의 오류는 실패
            if (result.Error.Type == ErrorType.NotFound) return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            throw new InvalidOperationException($"CommonDB 설정을 읽지 못했습니다 (서버 종류 {_options.ServerType}, 경로 {_options.Path}): {result.Error.Message}");
        }
        return Flatten(result.Value);
    }

    private async Task<Result<IReadOnlyList<ConfigEntry>>> ReadFromDatabaseAsync(NeoConfigSourceOptions options, CancellationToken cancellationToken)
    {
        await using var scope = _services!.CreateAsyncScope();
        var procedures = scope.ServiceProvider.GetRequiredService<IConfigStoredProcedures>();
        return await procedures.GetConfigListAsync(options.ServerType, options.Path, options.HostName, options.Channel,
            recursive: true, includeObjects: false,
            revealSecrets: true,   // 앱이 쓸 설정이라 비밀 값도 그대로 (API 응답에서만 가린다)
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>설정 목록 → 키/값. 같은 키가 둘 이상(여러 채널)이면 어느 값인지 정할 수 없어 실패한다.</summary>
    public static IDictionary<string, string?> Flatten(IEnumerable<ConfigEntry> entries)
    {
        var data = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var key = ToKey(entry.FullKey);
            if (key.Length == 0) continue;
            if (owners.TryGetValue(key, out var channel) && channel != entry.Channel)
                throw new InvalidOperationException($"설정 키 '{key}' 가 채널 '{channel}' 과 '{entry.Channel}' 에 모두 있습니다. NeoConfigSourceOptions.Channel 로 채널을 고르세요.");
            owners[key] = entry.Channel;

            switch (entry.TypeDesc)
            {
                case "null":
                    data[key] = null;
                    break;
                case "list" when entry.Value is not null:
                    using (var document = JsonDocument.Parse(entry.Value))
                        AddJson(data, key, document.RootElement);
                    break;
                default:
                    data[key] = entry.Value;
                    break;
            }
        }
        return data;
    }

    /// <summary>/db/port → db:port (앞의 / 를 떼고 / 를 : 로).</summary>
    public static string ToKey(string fullKey) => fullKey.Trim('/').Replace('/', ConfigurationPath.KeyDelimiter[0]);

    private static void AddJson(IDictionary<string, string?> data, string key, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                var i = 0;
                foreach (var item in element.EnumerateArray())
                    AddJson(data, ConfigurationPath.Combine(key, (i++).ToString(System.Globalization.CultureInfo.InvariantCulture)), item);
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    AddJson(data, ConfigurationPath.Combine(key, property.Name), property.Value);
                break;
            case JsonValueKind.String:
                data[key] = element.GetString();
                break;
            case JsonValueKind.Null:
                data[key] = null;
                break;
            default:
                data[key] = element.GetRawText();   // 숫자 · true / false 원문
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Dispose();
        _services?.Dispose();
        _gate.Dispose();
    }
}
