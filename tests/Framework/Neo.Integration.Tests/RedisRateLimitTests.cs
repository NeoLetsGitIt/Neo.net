using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure;
using Neo.Infrastructure.RateLimiting;
using Neo.Infrastructure.Redis;
using Neo.Testing;
using Neo.Web;
using Neo.Web.RateLimiting;

namespace Neo.Integration.Tests;

/// <summary>
/// 서버 간 요청 제한 (RedisRateLimitStore · Neo:Web:RateLimit:Store = Redis): 서버(연결) 여러 개가 같은 키를 동시에 세도
/// 한도만큼만 통과하는지, 창 · 버킷이 때가 되면 다시 열리는지, 실제 웹 서버 두 대가 한도를 나눠 쓰는지.
/// </summary>
public class RedisRateLimitTests
{
    /// <summary>서버 한 대 = 연결(ConnectionMultiplexer) 하나. 같은 InstanceName 이면 같은 한도를 센다.</summary>
    private static ServiceProvider Server(string instance) => TestServices.Build(s =>
    {
        s.AddNeoInfrastructure();
        s.AddNeoRedis(o =>
        {
            o.ConnectionString = Env.Get("NEO_IT_REDIS");
            o.InstanceName = instance;
        });
    });

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Many_servers_never_exceed_the_limit_for_each_algorithm()
    {
        var instance = Env.Unique("it:") + ":";
        var servers = Enumerable.Range(0, 3).Select(_ => Server(instance)).ToArray();
        try
        {
            var stores = servers.Select(s => s.GetRequiredService<IDistributedRateLimitStore>()).ToArray();
            Assert.All(stores, s => Assert.IsType<RedisRateLimitStore>(s));

            // 한 시간 창 · 주기 — 테스트 도중 창이 바뀌지 않게
            var rules = new[]
            {
                new DistributedRateLimitRule(DistributedRateLimitAlgorithm.FixedWindow, 20, TimeSpan.FromHours(1), 0, TimeSpan.Zero),
                new DistributedRateLimitRule(DistributedRateLimitAlgorithm.SlidingWindow, 20, TimeSpan.FromHours(1), 0, TimeSpan.Zero),
                new DistributedRateLimitRule(DistributedRateLimitAlgorithm.TokenBucket, 20, TimeSpan.FromHours(1), 5, TimeSpan.FromHours(1)),
            };
            foreach (var rule in rules)
            {
                var key = "many:" + rule.Algorithm;
                var decisions = await Task.WhenAll(Enumerable.Range(0, 60).Select(i => Task.Run(() => stores[i % stores.Length].AcquireAsync(key, rule))));
                Assert.Equal(20, decisions.Count(d => d.Allowed));
                Assert.All(decisions.Where(d => !d.Allowed), d => Assert.InRange(d.RetryAfter, TimeSpan.FromMilliseconds(1), TimeSpan.FromHours(1)));

                // 다른 키는 따로
                Assert.True((await stores[0].AcquireAsync(key + ":other", rule)).Allowed);
            }
        }
        finally
        {
            foreach (var s in servers) await s.DisposeAsync();
        }
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Windows_and_buckets_open_again_after_retry_after()
    {
        await using var sp = Server(Env.Unique("it:") + ":");
        var store = sp.GetRequiredService<IDistributedRateLimitStore>();

        foreach (var rule in new[]
        {
            new DistributedRateLimitRule(DistributedRateLimitAlgorithm.FixedWindow, 2, TimeSpan.FromSeconds(1), 0, TimeSpan.Zero),
            new DistributedRateLimitRule(DistributedRateLimitAlgorithm.SlidingWindow, 2, TimeSpan.FromSeconds(1), 0, TimeSpan.Zero),
            new DistributedRateLimitRule(DistributedRateLimitAlgorithm.TokenBucket, 2, TimeSpan.FromSeconds(1), 1, TimeSpan.FromMilliseconds(500)),
        })
        {
            var key = "reopen:" + rule.Algorithm;
            DistributedRateLimitDecision rejected = default;
            var allowed = 0;
            for (var i = 0; i < 5 && rejected.RetryAfter == TimeSpan.Zero; i++)
            {
                var d = await store.AcquireAsync(key, rule);
                if (d.Allowed) allowed++;
                else rejected = d;
            }

            Assert.InRange(allowed, 2, 4);   // 창 경계에 걸리면 앞 창에서 둘, 새 창에서 둘까지 된다
            Assert.InRange(rejected.RetryAfter, TimeSpan.FromMilliseconds(1), TimeSpan.FromSeconds(2));
            await Task.Delay(rejected.RetryAfter + TimeSpan.FromMilliseconds(50));
            Assert.True((await store.AcquireAsync(key, rule)).Allowed, rule.Algorithm + " 다시 열리지 않음");
        }
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Two_web_servers_share_one_limit()
    {
        var instance = Env.Unique("it:") + ":";
        await using var a = await WebServerAsync(instance);
        await using var b = await WebServerAsync(instance);

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++) codes.Add((await (i % 2 == 0 ? a : b).GetTestClient().PostAsync("/api/buy", null)).StatusCode);

        Assert.Equal(3, codes.Count(c => c == HttpStatusCode.OK));   // 서버마다 따로 셌다면 6
        Assert.Equal(3, codes.Count(c => c == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.OK, codes[0]);
    }

    private static async Task<WebApplication> WebServerAsync(string instance)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddNeoWeb(o =>
        {
            o.EnableSwagger = false;
            o.ErrorPagePath = null;
            o.RateLimit.Enabled = true;
            o.RateLimit.Store = NeoRateLimitStore.Redis;
            o.RateLimit.OnStoreFailure = NeoRateLimitFailureMode.Reject;   // Redis 가 안 되면 통과가 아니라 실패로 드러나게
            o.RateLimit.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 3, Window = TimeSpan.FromHours(1), PartitionBy = NeoRateLimitPartition.Global };
        });
        builder.Services.AddNeoRedis(o =>
        {
            o.ConnectionString = Env.Get("NEO_IT_REDIS");
            o.InstanceName = instance;
        });

        var app = builder.Build();
        app.UseNeoWeb();
        app.MapPost("/api/buy", () => Results.Ok()).RequireRateLimiting("purchase");
        await app.StartAsync();
        return app;
    }
}
