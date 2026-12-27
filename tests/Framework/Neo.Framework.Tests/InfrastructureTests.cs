using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Neo.Data.Files.Azure;
using Neo.Data.Files.S3;
using Neo.Data.Files.Storage;
using Neo.Infrastructure;
using Neo.Infrastructure.Caching;
using Neo.Infrastructure.Locking;
using Neo.Infrastructure.Messaging;
using Neo.Infrastructure.Notifications;
using Neo.Infrastructure.RabbitMQ;
using Neo.Infrastructure.Redis;
using Neo.Infrastructure.Smtp;
using Neo.Testing;

namespace Neo.Framework.Tests;

[IntegrationEventName("tests.order-placed")]
public sealed record OrderPlaced(string OrderNo) : IntegrationEvent;

public sealed class OrderPlacedRecorder : IIntegrationEventHandler<OrderPlaced>
{
    public static readonly List<string> Received = new();

    public Task HandleAsync(OrderPlaced e, CancellationToken cancellationToken)
    {
        lock (Received) Received.Add(e.OrderNo);
        return Task.CompletedTask;
    }
}

public sealed class OrderPlacedFailingHandler : IIntegrationEventHandler<OrderPlaced>
{
    public Task HandleAsync(OrderPlaced e, CancellationToken cancellationToken) => throw new InvalidOperationException("boom");
}

public class CacheServiceTests
{
    private static ICacheService Create(string kind, IServiceProvider services)
        => kind == "memory"
            ? new MemoryCacheService(services.GetRequiredService<IMemoryCache>(), new CacheOptions())
            : new DistributedCacheService(services.GetRequiredService<IDistributedCache>(), new CacheOptions());

    private static ServiceProvider Services() => new ServiceCollection().AddMemoryCache().AddDistributedMemoryCache().BuildServiceProvider();

    [Theory]
    [InlineData("memory")]
    [InlineData("distributed")]
    public async Task Concurrent_get_or_create_runs_the_factory_once_per_key(string kind)
    {
        await using var services = Services();
        var cache = Create(kind, services);
        var calls = 0;

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => cache.GetOrCreateAsync("hot", async ct =>
        {
            await Task.Delay(50, ct);
            return Interlocked.Increment(ref calls);
        })));

        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal(1, r));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("distributed")]
    public async Task Failed_factory_releases_the_key_and_factories_can_use_other_keys(string kind)
    {
        await using var services = Services();
        var cache = Create(kind, services);

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetOrCreateAsync<int>("k", _ => throw new InvalidOperationException()));
        var value = await cache.GetOrCreateAsync("k", ct => cache.GetOrCreateAsync("inner", _ => Task.FromResult(7), cancellationToken: ct))
            .WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Keyed_lock_keeps_no_entry_after_use_or_cancellation()
    {
        var locks = new KeyedLock();
        for (var i = 0; i < 100; i++) (await locks.AcquireAsync("k" + i, CancellationToken.None)).Dispose();
        Assert.Equal(0, locks.Count);

        var held = await locks.AcquireAsync("a", CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var waiting = locks.AcquireAsync("a", cancel.Token).AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        Assert.Equal(1, locks.Count);

        held.Dispose();
        held.Dispose(); // 두 번 풀어도 한 번만
        Assert.Equal(0, locks.Count);
    }
}

public class MessagingAndLockTests
{
    [Fact]
    public async Task InMemory_bus_delivers_to_all_handlers_even_if_one_fails()
    {
        await using var sp = TestServices.Build(s => s.AddNeoInfrastructure(handlerAssemblies: typeof(MessagingAndLockTests).Assembly));
        var orderNo = Guid.NewGuid().ToString("N");

        await sp.GetRequiredService<IEventBus>().PublishAsync(new OrderPlaced(orderNo));

        lock (OrderPlacedRecorder.Received) Assert.Contains(orderNo, OrderPlacedRecorder.Received);
    }

    [Fact]
    public async Task Dispatcher_throws_without_error_callback_so_brokers_can_retry()
    {
        await using var sp = TestServices.Build(s => s.AddNeoInfrastructure(handlerAssemblies: typeof(MessagingAndLockTests).Assembly));
        await using var scope = sp.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            IntegrationEventDispatcher.DispatchAsync(scope.ServiceProvider, new OrderPlaced("x"), onHandlerError: null, CancellationToken.None));
    }

    [Fact]
    public void Event_registry_uses_attribute_names()
    {
        var services = new ServiceCollection();
        services.AddNeoIntegrationEventHandlers(typeof(MessagingAndLockTests).Assembly);
        var registry = (IntegrationEventTypeRegistry)services.Single(d => d.ServiceType == typeof(IntegrationEventTypeRegistry)).ImplementationInstance!;

        Assert.Equal("tests.order-placed", IntegrationEventNames.Of<OrderPlaced>());
        Assert.Equal(typeof(OrderPlaced), registry.Find("tests.order-placed"));
    }

    [Fact]
    public async Task InProcess_lock_is_exclusive_and_expires()
    {
        var locks = new InProcessDistributedLock();

        var first = await locks.TryAcquireAsync("job", TimeSpan.FromMilliseconds(200));
        Assert.NotNull(first);
        Assert.Null(await locks.TryAcquireAsync("job", TimeSpan.FromSeconds(1)));

        await first!.DisposeAsync();
        var second = await locks.TryAcquireAsync("job", TimeSpan.FromMilliseconds(50));
        Assert.NotNull(second);

        await Task.Delay(120);
        Assert.NotNull(await locks.TryAcquireAsync("job", TimeSpan.FromSeconds(1))); // 만료 후 재획득
    }

    [Fact]
    public void Redis_and_RabbitMq_replace_default_implementations_regardless_of_order()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNeoRedis(o => o.ConnectionString = "localhost:6379");          // 기본 구현보다 먼저 등록해도
        services.AddNeoRabbitMq(o => o.QueueName = "tests", typeof(MessagingAndLockTests).Assembly);
        services.AddNeoInfrastructure();                                             // TryAdd 이므로 덮어쓰지 않는다

        Assert.Equal(typeof(DistributedCacheService), services.Last(d => d.ServiceType == typeof(ICacheService)).ImplementationType);
        Assert.Equal(typeof(RedisDistributedLock), services.Single(d => d.ServiceType == typeof(IDistributedLock)).ImplementationType);
        Assert.Single(services, d => d.ServiceType == typeof(IEventBus));
        Assert.Contains(services, d => d.ServiceType == typeof(IDistributedCache));
        Assert.Contains(services, d => d.ImplementationType == typeof(RabbitMqConsumerService));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]              // 배포 설정에서 빈 값으로 끌 수 있다
    [InlineData("server", true)]
    public void Redis_RabbitMq_and_Smtp_turn_on_only_when_configured(string? value, bool on)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(value is null ? [] : new Dictionary<string, string?>
        {
            ["Neo:Redis:ConnectionString"] = value, ["Neo:RabbitMq:Uri"] = value.Length == 0 ? "" : "amqp://server/", ["Neo:Smtp:Host"] = value,
        }).Build();
        var services = new ServiceCollection();

        Assert.Equal(on, services.AddNeoRedisIfConfigured(configuration));
        Assert.Equal(on, services.AddNeoRabbitMqIfConfigured(configuration, typeof(MessagingAndLockTests).Assembly));
        Assert.Equal(on, services.AddNeoSmtpEmailIfConfigured(configuration));

        if (on) Assert.Equal("server", services.Select(d => d.ImplementationInstance).OfType<RedisOptions>().Single().ConnectionString);
        else Assert.Empty(services);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Redis_can_share_data_protection_keys_and_overrides_file_storage(bool persist)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.GetTempPath())); // Neo.Web 의 파일 저장 설정
        services.AddNeoRedis(o =>
        {
            o.ConnectionString = "localhost:6379";
            o.InstanceName = "tests:";
            o.PersistDataProtectionKeys = persist;
        });

        using var provider = services.BuildServiceProvider();
        var repository = provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlRepository;

        if (persist) Assert.IsType<RedisXmlRepository>(repository);
        else Assert.IsType<FileSystemXmlRepository>(repository);
    }
}

/// <summary>SMTP 프로토콜을 흉내 내는 최소 서버 — MailKit 발송기를 실제 소켓으로 검증한다.</summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Task _loop;

    public FakeSmtpServer()
    {
        _listener.Start();
        _loop = Task.Run(AcceptAsync);
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public List<string> Recipients { get; } = new();

    public TaskCompletionSource<string> Message { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task AcceptAsync()
    {
        using var client = await _listener.AcceptTcpClientAsync();
        await using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };

        await writer.WriteLineAsync("220 localhost ESMTP fake");
        while (await reader.ReadLineAsync() is { } line)
        {
            var command = line.Length >= 4 ? line[..4].ToUpperInvariant() : line.ToUpperInvariant();
            switch (command)
            {
                case "EHLO" or "HELO":
                    await writer.WriteLineAsync("250 localhost");
                    break;
                case "RCPT":
                    Recipients.Add(line);
                    await writer.WriteLineAsync("250 OK");
                    break;
                case "DATA":
                    await writer.WriteLineAsync("354 End data with <CR><LF>.<CR><LF>");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } dataLine && dataLine != ".")
                        data.Append(dataLine.StartsWith("..") ? dataLine[1..] : dataLine).Append("\r\n");
                    Message.TrySetResult(data.ToString());
                    await writer.WriteLineAsync("250 OK queued");
                    break;
                case "QUIT":
                    await writer.WriteLineAsync("221 Bye");
                    return;
                default:
                    await writer.WriteLineAsync("250 OK");
                    break;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _listener.Stop();
        try { await _loop; } catch (Exception ex) when (ex is SocketException or ObjectDisposedException or IOException) { }
    }
}

public class SmtpTests
{
    [Fact]
    public async Task Sends_mail_with_korean_subject_cc_and_attachment()
    {
        await using var server = new FakeSmtpServer();
        var sender = new SmtpEmailSender(new SmtpOptions
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Security = SmtpSecurity.None,
            FromAddress = "no-reply@neo.test",
            FromName = "네오",
        }, NullLogger<SmtpEmailSender>.Instance);

        await sender.SendAsync(new EmailMessage(
            To: new[] { "user@neo.test" },
            Subject: "가입을 환영합니다",
            Body: "<b>안녕하세요</b>",
            Cc: new[] { "cc@neo.test" },
            Attachments: new[] { new EmailAttachment("hello.txt", Encoding.UTF8.GetBytes("첨부"), "text/plain") }));

        var raw = await server.Message.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var message = MimeMessage.Load(new MemoryStream(Encoding.UTF8.GetBytes(raw)));

        Assert.Equal("가입을 환영합니다", message.Subject);
        Assert.Equal("no-reply@neo.test", message.From.Mailboxes.Single().Address);
        Assert.Equal("cc@neo.test", message.Cc.Mailboxes.Single().Address);
        Assert.Contains("안녕하세요", message.HtmlBody);
        Assert.Equal("hello.txt", message.Attachments.OfType<MimePart>().Single().FileName);
        Assert.Equal(2, server.Recipients.Count); // To + Cc
    }
}

/// <summary>클라우드 저장소(Azure/S3)와 같은 방식(FileStoreBase + 키 목록)으로 동작하는 메모리 구현.</summary>
internal sealed class MemoryKeyFileStore : FileStoreBase
{
    private readonly Dictionary<string, byte[]> _objects = new();

    public override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(_objects.ContainsKey(NormalizeKey(path)));

    public override Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult<Stream?>(_objects.TryGetValue(NormalizeKey(path), out var bytes) ? new MemoryStream(bytes) : null);

    public override async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        _objects[NormalizeKey(path)] = buffer.ToArray();
    }

    public override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(_objects.Remove(NormalizeKey(path)));

    public override Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default)
    {
        var prefix = ListingPrefix(directory);
        IReadOnlyList<string> keys = _objects.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal) && MatchesListing(k, prefix, searchPattern, recursive)).OrderBy(k => k).ToList();
        return Task.FromResult(keys);
    }
}

public class FileStoreTests
{
    public static TheoryData<string> Stores => new() { "local", "keys" };

    private static IFileStore Create(string kind) => kind == "local"
        ? new LocalFileStore(new FileStoreOptions { RootPath = Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N")) })
        : new MemoryKeyFileStore();

    [Theory]
    [MemberData(nameof(Stores))]
    public async Task Stores_behave_the_same(string kind)
    {
        var store = Create(kind);

        await store.WriteTextAsync("docs/a.json", "{}");
        await store.WriteTextAsync("docs/sub/b.json", "{}");
        await store.WriteTextAsync("docs/c.txt", "텍스트");
        await store.WriteObjectAsync("docs/setting.xml", new Setting { Id = "x", Value = "값" });

        Assert.Equal(new[] { "docs/a.json" }, (await store.ListAsync("docs", "*.json")).OrderBy(x => x));
        Assert.Equal(new[] { "docs/a.json", "docs/sub/b.json" }, (await store.ListAsync("docs", "*.json", recursive: true)).OrderBy(x => x));
        Assert.Equal("텍스트", await store.ReadTextAsync("docs/c.txt"));
        Assert.Equal("값", (await store.ReadObjectAsync<Setting>("docs/setting.xml"))!.Value);

        Assert.True(await store.DeleteAsync("docs/c.txt"));
        Assert.False(await store.ExistsAsync("docs/c.txt"));
        Assert.Null(await store.ReadBytesAsync("docs/c.txt"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => store.WriteTextAsync("../escape.txt", "x"));
    }

    [Fact]
    public void Cloud_stores_construct_without_network_access()
    {
        using var s3 = new S3FileStore(new S3Options { BucketName = "b", ServiceUrl = "http://localhost:9000", ForcePathStyle = true, AccessKey = "k", SecretKey = "s" });
        var url = s3.GetPreSignedDownloadUrl("a/b.txt", TimeSpan.FromMinutes(5));
        Assert.Contains("/b/a/b.txt", url);
        Assert.StartsWith("http://localhost:9000/", url); // 서비스 주소가 http 면 서명 URL 도 http (AWS SDK 기본값은 https)
        using var https = new S3FileStore(new S3Options { BucketName = "b", ServiceUrl = "https://kr.object.ncloudstorage.com", ForcePathStyle = true, AccessKey = "k", SecretKey = "s" });
        Assert.StartsWith("https://", https.GetPreSignedDownloadUrl("a/b.txt", TimeSpan.FromMinutes(5)));

        Assert.NotNull(new AzureBlobFileStore(new AzureBlobOptions { ConnectionString = "UseDevelopmentStorage=true", ContainerName = "c" }));
        Assert.Equal("application/json", ContentTypes.FromPath("x.JSON"));
    }
}

/// <summary>중복 접속 교체(ReplaceConnectionsAsync): 거의 동시에 들어와도 마지막 하나만 남고, 나머지는 정확히 한 번씩 교체된 것으로 돌려준다.</summary>
public class PresenceReplaceTests
{
    [Fact]
    public async Task In_memory_replace_keeps_one_and_reports_every_other_exactly_once()
    {
        var presence = new Neo.Infrastructure.Realtime.InMemoryPresenceTracker();
        await presence.ConnectedAsync("other-user", "x");

        for (var round = 0; round < 200; round++)
        {
            var user = "u" + round;
            await presence.ConnectedAsync(user, "old");
            var ids = Enumerable.Range(0, 8).Select(i => $"c{i}").ToArray();
            using var go = new ManualResetEventSlim();
            var tasks = ids.Select(id => Task.Run(() => { go.Wait(); return presence.ReplaceConnectionsAsync(user, id); })).ToArray();
            go.Set();
            var replaced = (await Task.WhenAll(tasks)).SelectMany(r => r).ToList();

            var left = await presence.GetConnectionsAsync(user);
            Assert.Single(left);
            Assert.Contains(left[0], ids);
            // 남은 하나 말고는 (이전 연결 포함) 모두 한 번씩만 교체됐다 — 둘이 서로를 지우는 일이 없다
            Assert.Equal(ids.Append("old").Where(id => id != left[0]).Order(), replaced.Order());
        }

        Assert.True(await presence.IsOnlineAsync("other-user"));   // 다른 사용자는 건드리지 않는다
    }

    [Fact]
    public async Task Replace_reports_nothing_for_a_first_connection_and_ignores_itself()
    {
        var presence = new Neo.Infrastructure.Realtime.InMemoryPresenceTracker();
        Assert.Empty(await presence.ReplaceConnectionsAsync("u", "a"));
        Assert.Empty(await presence.ReplaceConnectionsAsync("u", "a"));
        Assert.Equal(["a"], await presence.ReplaceConnectionsAsync("u", "b"));
        Assert.Equal(["b"], await presence.GetConnectionsAsync("u"));
        Assert.True(await presence.DisconnectedAsync("u", "b"));   // 마지막 연결이 끊기면 오프라인
        Assert.False(await presence.DisconnectedAsync("u", "a"));  // 이미 교체된 연결이 나중에 끊겨도 영향 없음
    }

    [Fact]
    public async Task Custom_tracker_without_override_still_replaces_through_the_default()
    {
        Neo.Infrastructure.Realtime.IPresenceTracker presence = new DelegatingTracker(new Neo.Infrastructure.Realtime.InMemoryPresenceTracker());
        await presence.ConnectedAsync("u", "a");
        Assert.Equal(["a"], await presence.ReplaceConnectionsAsync("u", "b"));
        Assert.Equal(["b"], await presence.GetConnectionsAsync("u"));
    }

    /// <summary>ReplaceConnectionsAsync 를 구현하지 않은 직접 만든 추적기 (기본 구현을 쓴다).</summary>
    private sealed class DelegatingTracker(Neo.Infrastructure.Realtime.IPresenceTracker inner) : Neo.Infrastructure.Realtime.IPresenceTracker
    {
        public Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => inner.ConnectedAsync(userId, connectionId, cancellationToken);
        public Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => inner.DisconnectedAsync(userId, connectionId, cancellationToken);
        public Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default) => inner.IsOnlineAsync(userId, cancellationToken);
        public Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default) => inner.GetConnectionsAsync(userId, cancellationToken);
    }
}

/// <summary>접속자 목록 · 수 (메모리 프레즌스), 직접 만든 추적기의 기본 구현, 주기 갱신이 정리한 사용자를 처리기에 알리는 것.</summary>
public class PresenceListTests
{
    [Fact]
    public async Task In_memory_counts_people_and_pages_in_user_id_order()
    {
        var presence = new Neo.Infrastructure.Realtime.InMemoryPresenceTracker();
        Assert.Equal(0, await presence.CountOnlineAsync());
        var empty = await presence.GetOnlineUsersAsync();
        Assert.Empty(empty.UserIds);
        Assert.Null(empty.Next);

        foreach (var user in new[] { "c", "a", "B", "b" }) await presence.ConnectedAsync(user, user + "-1");
        await presence.ConnectedAsync("a", "a-2");   // 두 번째 기기 — 사람 수는 그대로
        Assert.Equal(4, await presence.CountOnlineAsync());

        var first = await presence.GetOnlineUsersAsync(take: 3);
        Assert.Equal(["B", "a", "b"], first.UserIds);   // 서수 비교 (대문자가 앞)
        Assert.Equal("b", first.Next);
        var second = await presence.GetOnlineUsersAsync(first.Next, 3);
        Assert.Equal(["c"], second.UserIds);
        Assert.Null(second.Next);
        var exact = await presence.GetOnlineUsersAsync(take: 4);
        Assert.Equal(4, exact.UserIds.Count);
        Assert.Null(exact.Next);   // 딱 맞게 끝나면 다음 쪽 없음

        await presence.DisconnectedAsync("a", "a-1");
        Assert.Equal(4, await presence.CountOnlineAsync());
        await presence.DisconnectedAsync("a", "a-2");
        Assert.Equal(3, await presence.CountOnlineAsync());
        Assert.DoesNotContain("a", (await presence.GetOnlineUsersAsync()).UserIds);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => presence.GetOnlineUsersAsync(take: 0));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => presence.GetOnlineUsersAsync(take: Neo.Infrastructure.Realtime.IPresenceTracker.MaxPageSize + 1));
        Assert.Empty(await ((Neo.Infrastructure.Realtime.IPresenceTracker)presence).RefreshAsync([new("b", "b-1")]));   // 메모리는 정리할 것이 없다 (기본 구현)
    }

    [Fact]
    public async Task Custom_tracker_compiles_and_reports_unsupported_listing()
    {
        Neo.Infrastructure.Realtime.IPresenceTracker presence = new MinimalTracker();
        await Assert.ThrowsAsync<NotSupportedException>(() => presence.CountOnlineAsync());
        await Assert.ThrowsAsync<NotSupportedException>(() => presence.GetOnlineUsersAsync());
        Assert.Empty(await presence.RefreshAsync([]));
    }

    [Fact]
    public async Task Refresh_announces_users_whose_connections_expired_to_every_handler()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var seen = new List<(string, bool)>();
        services.AddSingleton<Neo.Realtime.IPresenceChangeHandler>(new RecordingHandler(seen));
        services.AddSingleton<Neo.Realtime.IPresenceChangeHandler>(new FailingHandler());   // 하나가 실패해도 다른 처리기는 불린다
        services.AddSingleton<Neo.Realtime.IPresenceChangeHandler>(new RecordingHandler(seen));
        services.AddSingleton<Neo.Realtime.PresenceChangeDispatcher>();
        await using var sp = services.BuildServiceProvider();

        var tracker = new ExpiringTracker(["gone"]);
        var refresher = new Neo.Realtime.PresenceRefreshService(tracker, new Neo.Realtime.NeoConnectionRegistry(),
            sp.GetRequiredService<Neo.Realtime.PresenceChangeDispatcher>(), new Neo.Realtime.NeoRealtimeOptions(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<Neo.Realtime.PresenceRefreshService>>());

        Assert.Equal(["gone"], await refresher.RefreshOnceAsync());
        Assert.Equal([("gone", false), ("gone", false)], seen);
        Assert.Empty(tracker.Refreshed!);   // 이 서버에 붙은 연결이 없다
    }

    private sealed class MinimalTracker : Neo.Infrastructure.Realtime.IPresenceTracker
    {
        public Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class ExpiringTracker(IReadOnlyList<string> offline) : Neo.Infrastructure.Realtime.IPresenceTracker
    {
        public IReadOnlyCollection<Neo.Infrastructure.Realtime.PresenceConnection>? Refreshed { get; private set; }

        public Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<Neo.Infrastructure.Realtime.PresenceConnection> connections, CancellationToken cancellationToken = default)
        {
            Refreshed = connections;
            return Task.FromResult(offline);
        }
    }

    private sealed class RecordingHandler(List<(string, bool)> seen) : Neo.Realtime.IPresenceChangeHandler
    {
        public Task OnPresenceChangedAsync(string userId, bool online, CancellationToken cancellationToken = default)
        {
            lock (seen) seen.Add((userId, online));
            return Task.CompletedTask;
        }
    }

    private sealed class FailingHandler : Neo.Realtime.IPresenceChangeHandler
    {
        public Task OnPresenceChangedAsync(string userId, bool online, CancellationToken cancellationToken = default) => throw new InvalidOperationException("boom");
    }
}
