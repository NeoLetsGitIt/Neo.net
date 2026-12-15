using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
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

namespace Neo.Integration.Tests;

[IntegrationEventName("integration-tests.ping")]
public sealed record PingEvent(string Value) : IntegrationEvent;

public sealed class PingHandler : IIntegrationEventHandler<PingEvent>
{
    public static readonly TaskCompletionSource<string> Received = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task HandleAsync(PingEvent e, CancellationToken cancellationToken)
    {
        Received.TrySetResult(e.Value);
        return Task.CompletedTask;
    }
}

public class RedisTests
{
    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Cache_and_lock_work_against_redis()
    {
        await using var sp = TestServices.Build(s =>
        {
            s.AddNeoInfrastructure();
            s.AddNeoRedis(o =>
            {
                o.ConnectionString = Env.Get("NEO_IT_REDIS");
                o.InstanceName = Env.Unique("it:") + ":";
            });
        });

        var cache = sp.GetRequiredService<ICacheService>();
        Assert.IsType<DistributedCacheService>(cache);

        var calls = 0;
        Task<string> Factory(CancellationToken _) => Task.FromResult($"값-{Interlocked.Increment(ref calls)}");
        Assert.Equal("값-1", await cache.GetOrCreateAsync("k", Factory));
        Assert.Equal("값-1", await cache.GetOrCreateAsync("k", Factory)); // Redis 에서 읽음
        await cache.RemoveAsync("k");
        Assert.Null(await cache.GetAsync<string>("k"));

        var locks = sp.GetRequiredService<IDistributedLock>();
        Assert.IsType<RedisDistributedLock>(locks);
        await using (var held = await locks.TryAcquireAsync("job", TimeSpan.FromSeconds(30)))
        {
            Assert.NotNull(held);
            Assert.Null(await locks.TryAcquireAsync("job", TimeSpan.FromSeconds(30)));
        }

        Assert.NotNull(await locks.TryAcquireAsync("job", TimeSpan.FromSeconds(5)));
    }
}

public class RedisPresenceTests
{
    /// <summary>여러 서버에서 같은 사용자가 거의 동시에 접속해도(서로 다른 연결) 마지막 하나만 남고, 나머지는 정확히 한 번씩 교체된다.</summary>
    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Replace_is_atomic_across_concurrent_connections()
    {
        await using var sp = TestServices.Build(s =>
        {
            s.AddNeoInfrastructure();
            s.AddNeoRedis(o =>
            {
                o.ConnectionString = Env.Get("NEO_IT_REDIS");
                o.InstanceName = Env.Unique("it:") + ":";
            });
        });
        var presence = sp.GetRequiredService<Neo.Infrastructure.Realtime.IPresenceTracker>();
        Assert.IsType<RedisPresenceTracker>(presence);

        for (var round = 0; round < 30; round++)
        {
            var user = "u" + round;
            Assert.True(await presence.ConnectedAsync(user, "old"));
            var ids = Enumerable.Range(0, 8).Select(i => $"c{i}").ToArray();
            var replaced = (await Task.WhenAll(ids.Select(id => Task.Run(() => presence.ReplaceConnectionsAsync(user, id))))).SelectMany(r => r).ToList();

            var left = await presence.GetConnectionsAsync(user);
            Assert.Single(left);
            Assert.Equal(ids.Append("old").Where(id => id != left[0]).Order(), replaced.Order());
            Assert.False(await presence.DisconnectedAsync(user, "old"));   // 이미 교체된 연결
            Assert.True(await presence.DisconnectedAsync(user, left[0]));   // 마지막 연결 → 오프라인
            Assert.False(await presence.IsOnlineAsync(user));
        }
    }
    private static ServiceProvider Server(string instance, TimeSpan? lease = null) => TestServices.Build(s =>
    {
        s.AddNeoInfrastructure();
        s.AddNeoRedis(o =>
        {
            o.ConnectionString = Env.Get("NEO_IT_REDIS");
            o.InstanceName = instance;
            if (lease is not null) o.PresenceLease = lease.Value;
        });
    });

    /// <summary>서버 두 대(각자 Redis 연결)가 같은 접속자 수 · 목록을 보고, 한쪽의 접속 · 해제가 다른 쪽에 바로 보인다.</summary>
    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Servers_share_the_online_list_and_count()
    {
        var instance = Env.Unique("it:") + ":";
        await using var spA = Server(instance);
        await using var spB = Server(instance);
        var a = spA.GetRequiredService<Neo.Infrastructure.Realtime.IPresenceTracker>();
        var b = spB.GetRequiredService<Neo.Infrastructure.Realtime.IPresenceTracker>();

        var users = Enumerable.Range(0, 25).Select(i => $"user-{i:D2}").ToArray();
        await Task.WhenAll(users.Select((u, i) => Task.Run(() => (i % 2 == 0 ? a : b).ConnectedAsync(u, "c-" + u))));
        await a.ConnectedAsync("user-00", "second-device");   // 두 번째 기기 — 사람 수는 그대로

        Assert.Equal(25, await a.CountOnlineAsync());
        Assert.Equal(25, await b.CountOnlineAsync());

        var listed = new List<string>();
        string? after = null;
        do
        {
            var page = await b.GetOnlineUsersAsync(after, 10);
            Assert.True(page.UserIds.Count <= 10);
            listed.AddRange(page.UserIds);
            after = page.Next;
        }
        while (after is not null);
        Assert.Equal(users, listed);   // 사용자 ID 순서, 빠짐 · 겹침 없음

        Assert.False(await b.DisconnectedAsync("user-00", "c-user-00"));   // 아직 다른 기기
        Assert.True(await b.DisconnectedAsync("user-00", "second-device"));
        Assert.Equal(24, await a.CountOnlineAsync());
        Assert.DoesNotContain("user-00", (await a.GetOnlineUsersAsync(take: 500)).UserIds);

        Assert.Equal(["c-user-01"], await a.ReplaceConnectionsAsync("user-01", "new"));   // 교체해도 사람 수 그대로
        Assert.Equal(24, await b.CountOnlineAsync());
    }

    /// <summary>
    /// 서버 A 가 죽으면(갱신을 멈추면) A 의 연결은 임대가 끝난 뒤 B 의 갱신이 지운다 — A 에만 있던 사용자는 오프라인으로 알리고,
    /// B 에도 연결이 있는 사용자는 남긴다. 살아 있는 연결이 지워졌으면 갱신이 다시 넣는다.
    /// </summary>
    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Connections_of_a_dead_server_expire_and_live_ones_are_kept()
    {
        var instance = Env.Unique("it:") + ":";
        var lease = TimeSpan.FromSeconds(1);
        await using var spA = Server(instance, lease);
        await using var spB = Server(instance, lease);
        var dead = spA.GetRequiredService<Neo.Infrastructure.Realtime.IPresenceTracker>();
        var live = spB.GetRequiredService<Neo.Infrastructure.Realtime.IPresenceTracker>();

        await dead.ConnectedAsync("only-on-a", "a1");
        await dead.ConnectedAsync("both", "a2");
        await live.ConnectedAsync("both", "b2");
        await live.ConnectedAsync("only-on-b", "b1");
        Neo.Infrastructure.Realtime.PresenceConnection[] alive = [new("both", "b2"), new("only-on-b", "b1")];

        Assert.Empty(await live.RefreshAsync(alive));   // 임대 안 — 아무것도 지우지 않는다
        Assert.Equal(3, await live.CountOnlineAsync());

        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.Equal(["only-on-a"], await live.RefreshAsync(alive));   // 살아 있는 서버의 갱신이 죽은 서버의 연결을 지운다
        Assert.False(await live.IsOnlineAsync("only-on-a"));
        Assert.Equal(["b2"], await live.GetConnectionsAsync("both"));
        Assert.Equal(["both", "only-on-b"], (await live.GetOnlineUsersAsync()).UserIds);
        Assert.Equal(2, await dead.CountOnlineAsync());

        await Task.Delay(TimeSpan.FromSeconds(1.5));
        Assert.Empty(await live.RefreshAsync(alive));   // 갱신한 연결은 임대가 늘어 남는다
        Assert.Equal(2, await live.CountOnlineAsync());

        // 살아 있는데 지워진 연결 (예: Redis 재시작) — 다음 갱신이 다시 넣는다
        Assert.True(await live.DisconnectedAsync("only-on-b", "b1"));
        Assert.Empty(await live.RefreshAsync(alive));
        Assert.Equal(["b1"], await live.GetConnectionsAsync("only-on-b"));
        Assert.Equal(2, await dead.CountOnlineAsync());
    }
}

/// <summary>Redis 멱등 키 저장소: 여러 서버가 동시에 같은 키를 잡아도 하나만 처리하고, 완료 · 해제는 권한을 가진 쪽만.</summary>
public class RedisIdempotencyTests
{
    [IntegrationFact("NEO_IT_REDIS")]
    public async Task One_owner_per_key_and_replay_after_completion()
    {
        await using var sp = TestServices.Build(s =>
        {
            s.AddNeoInfrastructure();
            s.AddNeoRedis(o =>
            {
                o.ConnectionString = Env.Get("NEO_IT_REDIS");
                o.InstanceName = Env.Unique("it:") + ":";
            });
        });
        var store = sp.GetRequiredService<Neo.Infrastructure.Idempotency.IIdempotencyStore>();
        Assert.IsType<RedisIdempotencyStore>(store);

        for (var round = 0; round < 20; round++)
        {
            var key = "k" + round;
            var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => Task.Run(() => store.TryBeginAsync(key, "f", TimeSpan.FromSeconds(30)))));
            var owner = Assert.Single(results, r => r.Acquired);
            Assert.All(results.Where(r => !r.Acquired), r => Assert.False(r.Existing!.Completed));

            Assert.False(await store.CompleteAsync(key, "someone-else", new Neo.Infrastructure.Idempotency.IdempotencyRecord { Fingerprint = "f", StatusCode = 200 }, TimeSpan.FromMinutes(5)));
            Assert.True(await store.CompleteAsync(key, owner.Token!, new Neo.Infrastructure.Idempotency.IdempotencyRecord
            {
                Fingerprint = "f",
                StatusCode = 201,
                ContentType = "application/json",
                Headers = new Dictionary<string, string> { ["ETag"] = "\"3\"" },
                Body = [1, 2, 3],
            }, TimeSpan.FromMinutes(5)));

            var replay = await store.TryBeginAsync(key, "f", TimeSpan.FromSeconds(30));
            Assert.False(replay.Acquired);
            Assert.True(replay.Existing!.Completed);
            Assert.Equal(201, replay.Existing.StatusCode);
            Assert.Equal("\"3\"", replay.Existing.Headers!["ETag"]);
            Assert.Equal(new byte[] { 1, 2, 3 }, replay.Existing.Body);
        }

        // 해제하면 다시 처리할 수 있다 (실패한 요청)
        var held = await store.TryBeginAsync("released", "f", TimeSpan.FromSeconds(30));
        await store.ReleaseAsync("released", "someone-else");
        Assert.False((await store.TryBeginAsync("released", "f", TimeSpan.FromSeconds(30))).Acquired);
        await store.ReleaseAsync("released", held.Token!);
        Assert.True((await store.TryBeginAsync("released", "f", TimeSpan.FromSeconds(30))).Acquired);
    }
}

public class RabbitMqTests
{
    [IntegrationFact("NEO_IT_RABBITMQ")]
    public async Task Published_event_is_consumed_through_broker()
    {
        var queue = Env.Unique("it-");
        await using var sp = TestServices.Build(s =>
        {
            s.AddLogging();
            s.AddNeoRabbitMq(o =>
            {
                o.Uri = Env.Get("NEO_IT_RABBITMQ");
                o.QueueName = queue;
                o.Exchange = "neo.events.it";
            }, typeof(RabbitMqTests).Assembly);
        });

        var consumers = sp.GetServices<IHostedService>().ToList();
        foreach (var c in consumers) await c.StartAsync(CancellationToken.None);
        try
        {
            var bus = sp.GetRequiredService<IEventBus>();
            Assert.IsType<RabbitMqEventBus>(bus);

            // 소비자가 큐를 바인딩하기 전에 보낸 메시지는 버려지므로 받을 때까지 다시 보낸다.
            var value = Guid.NewGuid().ToString("N");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!PingHandler.Received.Task.IsCompleted)
            {
                await bus.PublishAsync(new PingEvent(value), timeout.Token);
                await Task.WhenAny(PingHandler.Received.Task, Task.Delay(500, timeout.Token));
            }

            Assert.Equal(value, await PingHandler.Received.Task);
        }
        finally
        {
            foreach (var c in consumers) await c.StopAsync(CancellationToken.None);
        }
    }
}

public class CloudStorageTests
{
    private static async Task ExerciseAsync(IFileStore store)
    {
        await store.WriteTextAsync("docs/a.json", "{\"이름\":\"값\"}");
        await store.WriteTextAsync("docs/sub/b.txt", "하위");
        await store.WriteBytesAsync("docs/c.bin", new byte[] { 1, 2, 3 });

        Assert.Equal(new[] { "docs/a.json" }, await store.ListAsync("docs", "*.json"));
        Assert.Equal(3, (await store.ListAsync("docs", recursive: true)).Count);
        Assert.Equal("{\"이름\":\"값\"}", await store.ReadTextAsync("docs/a.json"));
        Assert.Equal(new byte[] { 1, 2, 3 }, await store.ReadBytesAsync("docs/c.bin"));

        Assert.True(await store.DeleteAsync("docs/c.bin"));
        Assert.False(await store.ExistsAsync("docs/c.bin"));
        Assert.Null(await store.OpenReadAsync("docs/none.txt"));
    }

    [IntegrationFact("NEO_IT_S3_URL")]
    public async Task S3_store_works_against_minio()
    {
        var options = new S3Options
        {
            ServiceUrl = Env.Get("NEO_IT_S3_URL"),
            AccessKey = Env.Get("NEO_IT_S3_ACCESS_KEY"),
            SecretKey = Env.Get("NEO_IT_S3_SECRET_KEY"),
            BucketName = Env.Unique("it-"),
            ForcePathStyle = true,
            CreateBucketIfNotExists = true,
            RootPrefix = "tenant-a",
        };

        using var store = new S3FileStore(options);
        await ExerciseAsync(store);

        // 사전 서명 URL 로 서버를 거치지 않고 내려받기
        using var http = new HttpClient();
        var url = store.GetPreSignedDownloadUrl("docs/sub/b.txt", TimeSpan.FromMinutes(5));
        Assert.Equal("하위", await http.GetStringAsync(url));
    }

    [IntegrationFact("NEO_IT_AZURITE")]
    public async Task Azure_blob_store_works_against_azurite()
    {
        var store = new AzureBlobFileStore(new AzureBlobOptions
        {
            ConnectionString = Env.Get("NEO_IT_AZURITE"),
            ContainerName = Env.Unique("it-"),
            RootPrefix = "tenant-a",
        });

        await ExerciseAsync(store);
    }
}

public class SmtpServerTests
{
    [IntegrationFact("NEO_IT_SMTP_HOST")]
    public async Task Mail_is_delivered_to_mailpit()
    {
        var to = $"{Env.Unique("it-")}@neo.test";
        var sender = new SmtpEmailSender(new SmtpOptions
        {
            Host = Env.Get("NEO_IT_SMTP_HOST"),
            Port = int.Parse(Env.Optional("NEO_IT_SMTP_PORT") ?? "1025"),
            Security = SmtpSecurity.None,
            FromAddress = "it@neo.test",
        }, NullLogger<SmtpEmailSender>.Instance);

        await sender.SendAsync(new EmailMessage(new[] { to }, "통합 테스트 메일", "<p>본문</p>",
            Attachments: new[] { new EmailAttachment("a.txt", Encoding.UTF8.GetBytes("첨부"), "text/plain") }));

        using var http = new HttpClient { BaseAddress = new Uri(Env.Optional("NEO_IT_MAILPIT_API") ?? "http://localhost:8025/") };
        JsonElement result = default;
        for (var i = 0; i < 20; i++)
        {
            result = await http.GetFromJsonAsync<JsonElement>($"api/v1/search?query={Uri.EscapeDataString("to:" + to)}");
            if (result.GetProperty("total").GetInt32() > 0) break;
            await Task.Delay(250);
        }

        var message = Assert.Single(result.GetProperty("messages").EnumerateArray());
        Assert.Equal("통합 테스트 메일", message.GetProperty("Subject").GetString());
        Assert.Equal(1, message.GetProperty("Attachments").GetInt32());
    }
}
