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
