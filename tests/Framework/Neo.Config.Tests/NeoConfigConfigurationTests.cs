using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Neo.Config.Configuration;
using Neo.Config.Contracts;
using Neo.Core.Results;

namespace Neo.Config.Tests;

/// <summary>IConfiguration 공급자 (builder.Configuration.AddNeoConfig) — DB 없이 설정 목록을 직접 준다.</summary>
public sealed class NeoConfigConfigurationTests
{
    private static ConfigEntry Entry(string fullKey, string type, string? value, string channel = "config")
        => new(channel, fullKey, fullKey[(fullKey.LastIndexOf('/') + 1)..], type, value, "global", DateTime.UtcNow, "tester");

    private static readonly ConfigEntry[] Document =
    [
        Entry("/db/host", "string", "10.0.0.1"),
        Entry("/db/port", "number", "1433"),
        Entry("/log/enabled", "bool", "true"),
        Entry("/log/retry", "null", null),
        Entry("/db/password", "secret", "p@ss"),
        Entry("/log/targets", "list", """["console", {"kind": "file", "path": "c:/logs"}, 3, null]"""),
    ];

    /// <summary>읽을 때마다 현재 목록을 돌려주는 가짜 DB. 받은 옵션을 기록한다.</summary>
    private sealed class FakeStore
    {
        public List<ConfigEntry> Entries { get; set; } = [.. Document];

        public Result<IReadOnlyList<ConfigEntry>>? Failure { get; set; }

        public NeoConfigSourceOptions? Seen { get; private set; }

        public int Reads { get; private set; }

        public Task<Result<IReadOnlyList<ConfigEntry>>> ReadAsync(NeoConfigSourceOptions options, CancellationToken _)
        {
            Seen = options;
            Reads++;
            return Task.FromResult(Failure ?? Result.Success<IReadOnlyList<ConfigEntry>>([.. Entries]));
        }
    }

    private static IConfigurationRoot Build(FakeStore store, Action<NeoConfigSourceOptions>? configure = null)
        => new ConfigurationBuilder().AddNeoConfig(o =>
        {
            o.ServerType = 1;
            o.Reader = store.ReadAsync;
            configure?.Invoke(o);
        }).Build();

    [Fact]
    public void Paths_become_configuration_keys_and_lists_become_indexes()
    {
        var config = Build(new FakeStore());

        Assert.Equal("10.0.0.1", config["db:host"]);
        Assert.Equal("1433", config["DB:Port"]);                     // 키는 대소문자를 가리지 않는다
        Assert.Equal("true", config["log:enabled"]);
        Assert.Null(config["log:retry"]);
        Assert.Equal("p@ss", config["db:password"]);                  // 비밀 값은 실제 값
        Assert.Equal("console", config["log:targets:0"]);
        Assert.Equal("file", config["log:targets:1:kind"]);           // 배열 안의 객체
        Assert.Equal("c:/logs", config["log:targets:1:path"]);
        Assert.Equal("3", config["log:targets:2"]);

        var db = config.GetSection("db").Get<DbSettings>()!;          // 옵션 바인딩 그대로
        Assert.Equal(("10.0.0.1", 1433), (db.Host, db.Port));
        Assert.Equal(["console", "file", "3", null], config.GetSection("log:targets").GetChildren().Select(c => c.Value ?? c["kind"]));
    }

    private sealed class DbSettings
    {
        public string Host { get; set; } = "";

        public int Port { get; set; }
    }

    [Fact]
    public void Reader_gets_the_source_options_with_machine_name_as_default_host()
    {
        var store = new FakeStore();
        Build(store, o => { o.Path = "/db"; o.Channel = "config"; });

        Assert.Equal((byte)1, store.Seen!.ServerType);
        Assert.Equal(Environment.MachineName, store.Seen.HostName);   // 이 호스트의 지역 값이 이긴다
        Assert.Equal(("/db", "config"), (store.Seen.Path, store.Seen.Channel));
    }

    [Fact]
    public void Missing_path_is_empty_but_other_errors_stop_startup_unless_optional()
    {
        var notFound = new FakeStore { Failure = Result.Failure<IReadOnlyList<ConfigEntry>>(Error.NotFound("config.not_found", "없음")) };
        Assert.Empty(Build(notFound).AsEnumerable());                // 아직 등록한 설정이 없다

        var broken = new FakeStore { Failure = Result.Failure<IReadOnlyList<ConfigEntry>>(Error.Failure("db", "연결 실패")) };
        var ex = Assert.Throws<InvalidOperationException>(() => Build(broken));
        Assert.Contains("연결 실패", ex.Message);

        Assert.Empty(Build(broken, o => o.Optional = true).AsEnumerable());
    }

    [Fact]
    public void Same_key_in_two_channels_must_be_disambiguated()
    {
        var store = new FakeStore { Entries = [Entry("/db/host", "string", "a", "config"), Entry("/db/host", "string", "b", "batch")] };

        var ex = Assert.Throws<InvalidOperationException>(() => Build(store));
        Assert.Contains("Channel", ex.Message);
    }

    [Fact]
    public async Task Reload_notifies_only_when_values_change()
    {
        var store = new FakeStore();
        var config = Build(store);
        var provider = config.Providers.OfType<NeoConfigConfigurationProvider>().Single();
        var changes = 0;
        ChangeToken.OnChange(config.GetReloadToken, () => changes++);

        Assert.False(await provider.ReloadNowAsync());               // 같은 값 — 알리지 않는다
        store.Entries[1] = Entry("/db/port", "number", "5432");
        Assert.True(await provider.ReloadNowAsync());

        Assert.Equal("5432", config["db:port"]);
        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Reload_interval_polls_and_keeps_old_values_on_error()
    {
        var store = new FakeStore();
        var errors = new List<Exception>();
        var config = Build(store, o => { o.ReloadInterval = TimeSpan.FromMilliseconds(50); o.OnReloadError = errors.Add; });
        var changed = new TaskCompletionSource();
        using var _ = ChangeToken.OnChange(config.GetReloadToken, () => changed.TrySetResult());

        store.Entries[0] = Entry("/db/host", "string", "10.0.0.2");
        await changed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("10.0.0.2", config["db:host"]);

        store.Failure = Result.Failure<IReadOnlyList<ConfigEntry>>(Error.Failure("db", "끊김"));
        var reads = store.Reads;
        while (store.Reads < reads + 2) await Task.Delay(20);
        Assert.Equal("10.0.0.2", config["db:host"]);                 // 실패하면 이전 값 그대로
        Assert.NotEmpty(errors);

        (config as IDisposable)?.Dispose();                          // 타이머도 멈춘다
        reads = store.Reads;
        await Task.Delay(200);
        Assert.InRange(store.Reads, reads, reads + 1);
    }

    [Fact]
    public void Server_type_and_database_are_required()
    {
        Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddNeoConfig(o => o.Reader = new FakeStore().ReadAsync));
        Assert.Throws<ArgumentException>(() => new ConfigurationBuilder().AddNeoConfig(o => o.ServerType = 1));
    }
}
