using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Core.Results;
using Neo.Infrastructure.Idempotency;
using Neo.Infrastructure.RateLimiting;
using Neo.Web;
using Neo.Web.Idempotency;
using Neo.Web.RateLimiting;
using Neo.Web.Security;
using Neo.Web.Versioning;

namespace Neo.Framework.Tests;

/// <summary>테스트 인증: X-Test-User 헤더의 값이 사용자 ID.</summary>
internal sealed class TestUserHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Name = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var user = Request.Headers["X-Test-User"].ToString();
        if (user.Length == 0) return Task.FromResult(AuthenticateResult.NoResult());
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, user) };
        foreach (var role in Request.Headers["X-Test-Roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            claims.Add(new Claim(ClaimTypes.Role, role));
        var identity = new ClaimsIdentity(claims, Name);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Name)));
    }
}

/// <summary>Neo.Web 의 게임 · 앱 보호를 띄운 테스트 서버.</summary>
internal sealed class ProtectedHost : IAsyncDisposable
{
    private readonly WebApplication _app;

    private ProtectedHost(WebApplication app, HttpClient client)
    {
        _app = app;
        Client = client;
    }

    public HttpClient Client { get; }

    public IServiceProvider Services => _app.Services;

    public static async Task<ProtectedHost> StartAsync(Action<NeoWebOptions>? configure = null, Action<IServiceCollection>? services = null, Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddNeoWeb(o =>
        {
            o.EnableSwagger = false;
            o.ErrorPagePath = null;
            configure?.Invoke(o);
        });
        builder.Services.AddAuthentication(o => o.DefaultScheme = TestUserHandler.Name)
            .AddScheme<AuthenticationSchemeOptions, TestUserHandler>(TestUserHandler.Name, null);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseNeoWeb();
        map?.Invoke(app);
        await app.StartAsync();
        return new ProtectedHost(app, app.GetTestClient());
    }

    public static HttpRequestMessage Request(HttpMethod method, string path, string? user = null, string? key = null, object? body = null, string? version = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (user is not null) request.Headers.Add("X-Test-User", user);
        if (key is not null) request.Headers.Add(IdempotencyMiddleware.HeaderName, key);
        if (version is not null) request.Headers.Add(ClientVersionHeader.Name, version);
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

internal static class ProblemReader
{
    public static async Task<JsonElement> ReadProblemAsync(this HttpResponseMessage response)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
    }

    public static string Code(this JsonElement problem) => problem.GetProperty("code").GetString()!;
}

/// <summary>Idempotency-Key: 같은 키 · 같은 요청은 한 번만 처리하고 응답을 되돌려 준다.</summary>
public sealed class IdempotencyTests
{
    private sealed record Buy(string Item, int Count);

    private sealed class Shop
    {
        private int _purchases;

        public int Purchases => Volatile.Read(ref _purchases);

        public int Next() => Interlocked.Increment(ref _purchases);

        public TaskCompletionSource? Gate { get; set; }

        public int FailuresLeft { get; set; }
    }

    private static Task<ProtectedHost> StartAsync(Shop shop, Action<NeoWebOptions>? configure = null)
        => ProtectedHost.StartAsync(configure, map: app =>
        {
            app.MapPost("/api/buy", async (Buy buy, HttpContext http) =>
            {
                if (shop.Gate is { } gate) await gate.Task;
                if (shop.FailuresLeft > 0)
                {
                    shop.FailuresLeft--;
                    return Results.Problem("재고 확인 실패", statusCode: 503);
                }

                var n = shop.Next();
                http.Response.Headers.ETag = $"\"{n}\"";
                return Results.Created($"/api/orders/{n}", new { order = n, buy.Item, buy.Count });
            }).RequireIdempotency();
            app.MapPost("/api/strict", () => Results.Ok(shop.Next())).RequireIdempotency(required: true);
            app.MapPost("/api/plain", () => Results.Ok(shop.Next()));
            app.MapPost("/api/throws", (HttpContext _) =>
            {
                shop.Next();
                throw new InvalidOperationException("boom");
            }).RequireIdempotency();
        });

    [Fact]
    public async Task Same_key_replays_the_first_response_without_running_again()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop);

        var first = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));
        var again = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, again.StatusCode);
        Assert.Equal(1, shop.Purchases);
        Assert.Equal(await first.Content.ReadAsStringAsync(), await again.Content.ReadAsStringAsync());
        Assert.Equal(first.Headers.ETag, again.Headers.ETag);
        Assert.Equal(first.Headers.Location, again.Headers.Location);
        Assert.Equal("application/json", again.Content.Headers.ContentType?.MediaType);
        Assert.False(first.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal("true", again.Headers.GetValues(IdempotencyMiddleware.ReplayedHeader).Single());
    }

    [Fact]
    public async Task Same_key_with_a_different_request_is_422()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop);

        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));
        var reused = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 2)));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, reused.StatusCode);
        Assert.Equal("idempotency.key_reused", (await reused.ReadProblemAsync()).Code());
        Assert.Equal(1, shop.Purchases);
    }

    [Fact]
    public async Task Keys_are_scoped_per_user()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop);

        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "shared", new Buy("sword", 1)));
        var other = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u2", "shared", new Buy("sword", 1)));

        Assert.Equal(HttpStatusCode.Created, other.StatusCode);
        Assert.False(other.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
        Assert.Equal(2, shop.Purchases);
    }

    [Fact]
    public async Task Same_key_while_processing_is_409_with_retry_after()
    {
        var shop = new Shop { Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        await using var host = await StartAsync(shop);

        var slow = host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));
        // 첫 요청이 처리 권한을 잡을 때까지 기다린다
        var store = host.Services.GetRequiredService<IIdempotencyStore>();
        Assert.IsType<InMemoryIdempotencyStore>(store);
        for (var i = 0; i < 200 && ((InMemoryIdempotencyStore)store).Count == 0; i++) await Task.Delay(10);

        var busy = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("idempotency.in_progress", (await busy.ReadProblemAsync()).Code());
        Assert.Equal(TimeSpan.FromSeconds(1), busy.Headers.RetryAfter?.Delta);

        shop.Gate.SetResult();
        Assert.Equal(HttpStatusCode.Created, (await slow).StatusCode);
        Assert.Equal(1, shop.Purchases);
    }

    [Fact]
    public async Task Concurrent_requests_with_one_key_run_once()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop);

        var responses = await Task.WhenAll(Enumerable.Range(0, 40).Select(_ =>
            host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "burst", new Buy("potion", 1)))));

        Assert.Equal(1, shop.Purchases);
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }));
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created && !r.Headers.Contains(IdempotencyMiddleware.ReplayedHeader));
    }

    [Fact]
    public async Task Failures_are_not_stored_so_a_retry_runs_again()
    {
        var shop = new Shop { FailuresLeft = 1 };
        await using var host = await StartAsync(shop);

        var failed = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));
        var retried = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", "k-1", new Buy("sword", 1)));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        Assert.Equal(1, shop.Purchases);
    }

    [Fact]
    public async Task Exceptions_release_the_key()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop);

        var first = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/throws", "u1", "k-1"));
        var second = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/throws", "u1", "k-1"));

        Assert.Equal(HttpStatusCode.InternalServerError, first.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, second.StatusCode);   // 409 가 아니다 — 다시 처리했다
        Assert.Equal(2, shop.Purchases);
    }

    [Fact]
    public async Task Missing_and_invalid_keys()
    {
        var shop = new Shop();
        await using var host = await StartAsync(shop, o => o.Idempotency.MaxKeyLength = 8);

        // 선택: 키 없으면 평소처럼 (매번 처리)
        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", body: new Buy("a", 1)));
        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1", body: new Buy("a", 1)));
        Assert.Equal(2, shop.Purchases);

        var required = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/strict", "u1"));
        Assert.Equal(HttpStatusCode.BadRequest, required.StatusCode);
        Assert.Equal("idempotency.key_required", (await required.ReadProblemAsync()).Code());

        var tooLong = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/strict", "u1", "123456789"));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal("idempotency.key_invalid", (await tooLong.ReadProblemAsync()).Code());

        // 특성이 없는 엔드포인트는 키를 무시한다
        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/plain", "u1", "k"));
        await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/plain", "u1", "k"));
        Assert.Equal(4, shop.Purchases);
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", true)]
    [InlineData("", false)]
    [InlineData("has space", false)]
    [InlineData("한글", false)]
    public void Key_format(string key, bool valid) => Assert.Equal(valid, IdempotencyMiddleware.IsValidKey(key, 64));

    [Fact]
    public void Handlers_can_read_the_key_for_business_references()
    {
        var http = new DefaultHttpContext();
        Assert.Null(http.GetIdempotencyKey());
        http.Request.Headers[IdempotencyMiddleware.HeaderName] = " order-42 ";
        Assert.Equal("order-42", http.GetIdempotencyKey());
    }
}

/// <summary>멱등 키 저장소 (메모리) — 처리 권한은 하나, 완료 · 해제는 권한을 가진 쪽만.</summary>
public sealed class InMemoryIdempotencyStoreTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Only_one_caller_acquires_and_only_the_owner_completes()
    {
        var time = new ManualTime();
        var store = new InMemoryIdempotencyStore(time);

        var results = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => store.TryBeginAsync("k", "f", TimeSpan.FromMinutes(1))));
        var owner = Assert.Single(results, r => r.Acquired);
        Assert.All(results.Where(r => !r.Acquired), r => Assert.False(r.Existing!.Completed));

        Assert.False(await store.CompleteAsync("k", "not-the-owner", new IdempotencyRecord { Fingerprint = "f", StatusCode = 200 }, TimeSpan.FromHours(1)));
        await store.ReleaseAsync("k", "not-the-owner");
        Assert.False((await store.TryBeginAsync("k", "f", TimeSpan.FromMinutes(1))).Acquired);

        Assert.True(await store.CompleteAsync("k", owner.Token!, new IdempotencyRecord { Fingerprint = "f", StatusCode = 201, Body = [1, 2] }, TimeSpan.FromHours(1)));
        var replay = await store.TryBeginAsync("k", "f", TimeSpan.FromMinutes(1));
        Assert.True(replay.Existing!.Completed);
        Assert.Equal(201, replay.Existing.StatusCode);
        Assert.Equal(new byte[] { 1, 2 }, replay.Existing.Body);

        // 보관 시간이 지나면 다시 처리할 수 있다
        time.Now = time.Now.AddHours(2);
        Assert.True((await store.TryBeginAsync("k", "f", TimeSpan.FromMinutes(1))).Acquired);
    }

    [Fact]
    public async Task Abandoned_locks_expire_and_releases_free_the_key()
    {
        var time = new ManualTime();
        var store = new InMemoryIdempotencyStore(time);

        var first = await store.TryBeginAsync("k", "f", TimeSpan.FromSeconds(30));
        time.Now = time.Now.AddSeconds(31);
        var second = await store.TryBeginAsync("k", "f", TimeSpan.FromSeconds(30));
        Assert.True(second.Acquired);

        // 늦게 끝난 첫 요청은 저장하지 못한다 (권한을 잃었다)
        Assert.False(await store.CompleteAsync("k", first.Token!, new IdempotencyRecord { Fingerprint = "f", StatusCode = 200 }, TimeSpan.FromHours(1)));

        await store.ReleaseAsync("k", second.Token!);
        Assert.True((await store.TryBeginAsync("k", "f", TimeSpan.FromSeconds(30))).Acquired);
    }
}

/// <summary>요청 제한 (Neo:Web:RateLimit) — 429 ProblemDetails + Retry-After.</summary>
public sealed class RateLimitTests
{
    private static Task<ProtectedHost> StartAsync(Action<NeoRateLimitOptions> configure)
        => ProtectedHost.StartAsync(o =>
        {
            o.RateLimit.Enabled = true;
            configure(o.RateLimit);
        }, map: app =>
        {
            app.MapPost("/api/buy", () => Results.Ok()).RequireRateLimiting("purchase");
            app.MapPost("/api/sell", () => Results.Ok()).RequireRateLimiting("purchase");
            app.MapGet("/api/free", () => Results.Ok());
        });

    [Fact]
    public async Task Named_policy_limits_each_user_and_returns_problem_with_retry_after()
    {
        await using var host = await StartAsync(r => r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 2, Window = TimeSpan.FromMinutes(1) });

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1"))).StatusCode);

        var limited = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        var seconds = limited.Headers.RetryAfter?.Delta?.TotalSeconds;
        Assert.InRange(seconds ?? 0, 1, 60);
        var problem = await limited.ReadProblemAsync();
        Assert.Equal("rate_limited", problem.Code());
        Assert.Equal(seconds, problem.GetProperty("retryAfterSeconds").GetInt32());

        // 다른 사용자 · 정책 없는 엔드포인트는 그대로
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u2"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/free", "u1"))).StatusCode);
        // 같은 정책이면 다른 엔드포인트도 같은 한도를 쓴다 (PerEndpoint=false)
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/sell", "u1"))).StatusCode);
    }

    [Fact]
    public async Task Per_endpoint_policy_counts_each_endpoint_separately()
    {
        await using var host = await StartAsync(r => r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 1, PerEndpoint = true });

        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/sell", "u1"))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", "u1"))).StatusCode);
    }

    [Fact]
    public async Task Global_policy_applies_everywhere_except_health_and_exempt_paths()
    {
        await using var host = await StartAsync(r =>
        {
            r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 100 };
            r.Policies["global"] = new NeoRateLimitPolicy { PermitLimit = 2, PartitionBy = NeoRateLimitPartition.Ip, Algorithm = NeoRateLimitAlgorithm.TokenBucket, Window = TimeSpan.FromMinutes(1) };
            r.GlobalPolicy = "global";
        });

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/free")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/free")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.Client.GetAsync("/api/free")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/health")).StatusCode);
    }

    [Fact]
    public async Task Disabled_by_default_and_unknown_global_policy_fails_fast()
    {
        await using (var host = await ProtectedHost.StartAsync(map: app => app.MapGet("/api/x", () => Results.Ok())))
        {
            for (var i = 0; i < 20; i++) Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/x")).StatusCode);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedHost.StartAsync(o =>
        {
            o.RateLimit.Enabled = true;
            o.RateLimit.GlobalPolicy = "missing";
        }));
    }
}

/// <summary>
/// 서버 간 요청 제한 (Neo:Web:RateLimit:Store = Redis) — 미들웨어와의 연결을 저장소 가짜로 확인한다 (한 요청에 한 번만 세는지, 서버 두 대가 한도를 나눠 쓰는지,
/// 저장소 장애 시 통과 · 거절). 실제 Redis 의 Lua 알고리즘은 통합 테스트(RedisRateLimitTests).
/// </summary>
public sealed class DistributedRateLimitTests
{
    /// <summary>키마다 고정 창 수를 세는 가짜 — 서버 두 대가 같은 객체를 쓰면 "공유 저장소".</summary>
    private sealed class CountingStore : IDistributedRateLimitStore
    {
        public ConcurrentDictionary<string, int> Counts { get; } = new();

        public List<DistributedRateLimitRule> Rules { get; } = [];

        public Func<Task>? Before { get; set; }

        public async Task<DistributedRateLimitDecision> AcquireAsync(string key, DistributedRateLimitRule rule, CancellationToken cancellationToken = default)
        {
            if (Before is not null) await Before();
            lock (Rules) Rules.Add(rule);
            var count = Counts.AddOrUpdate(key, 1, (_, c) => c + 1);
            return count <= rule.PermitLimit ? new(true, TimeSpan.Zero) : new(false, TimeSpan.FromSeconds(7));
        }
    }

    private static Task<ProtectedHost> StartAsync(CountingStore store, Action<NeoRateLimitOptions> configure)
        => ProtectedHost.StartAsync(o =>
        {
            o.RateLimit.Enabled = true;
            o.RateLimit.Store = NeoRateLimitStore.Redis;
            configure(o.RateLimit);
        }, s => s.AddSingleton<IDistributedRateLimitStore>(store), app =>
        {
            app.MapPost("/api/buy", () => Results.Ok()).RequireRateLimiting("purchase");
            app.MapGet("/api/free", () => Results.Ok());
        });

    private static Task<HttpResponseMessage> BuyAsync(ProtectedHost host, string user = "u1")
        => host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/buy", user));

    [Fact]
    public async Task Two_servers_share_one_limit_and_each_request_counts_once()
    {
        var store = new CountingStore();
        await using var a = await StartAsync(store, r => r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 3, Algorithm = NeoRateLimitAlgorithm.SlidingWindow, Window = TimeSpan.FromSeconds(30) });
        await using var b = await StartAsync(store, r => r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 3, Algorithm = NeoRateLimitAlgorithm.SlidingWindow, Window = TimeSpan.FromSeconds(30) });

        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(a)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(b)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(a)).StatusCode);
        var limited = await BuyAsync(b);   // 서버마다 따로 셌다면 b 는 아직 2번째
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(7, limited.Headers.RetryAfter?.Delta?.TotalSeconds);
        Assert.Equal(7, (await limited.ReadProblemAsync()).GetProperty("retryAfterSeconds").GetInt32());

        Assert.Equal(4, store.Counts.Values.Sum());   // 요청마다 저장소에 한 번만 (동기 시도에서 세지 않는다)
        Assert.All(store.Rules, r => Assert.Equal(DistributedRateLimitAlgorithm.SlidingWindow, r.Algorithm));
        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(b, "u2")).StatusCode);   // 사용자마다 따로
        Assert.Equal(HttpStatusCode.OK, (await a.Client.GetAsync("/api/free")).StatusCode);
    }

    [Fact]
    public async Task Global_policy_uses_the_store_too_and_concurrency_stays_local()
    {
        var store = new CountingStore();
        await using var host = await StartAsync(store, r =>
        {
            r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 100, Algorithm = NeoRateLimitAlgorithm.Concurrency };
            r.Policies["global"] = new NeoRateLimitPolicy { PermitLimit = 2, Algorithm = NeoRateLimitAlgorithm.TokenBucket, TokensPerPeriod = 1, ReplenishmentPeriod = TimeSpan.FromSeconds(5), PartitionBy = NeoRateLimitPartition.Ip };
            r.GlobalPolicy = "global";
        });

        Assert.Equal(HttpStatusCode.OK, (await BuyAsync(host)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/free")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await host.Client.GetAsync("/api/free")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/health")).StatusCode);
        Assert.Equal(3, store.Counts.Values.Sum());   // 동시 실행 정책(purchase)은 저장소에 가지 않는다
        var rule = Assert.Single(store.Rules.Distinct());
        Assert.Equal(new DistributedRateLimitRule(DistributedRateLimitAlgorithm.TokenBucket, 2, TimeSpan.FromMinutes(1), 1, TimeSpan.FromSeconds(5)), rule);
    }

    [Fact]
    public async Task Store_failures_allow_by_default_and_reject_when_configured()
    {
        var broken = new CountingStore { Before = () => throw new InvalidOperationException("redis down") };
        await using (var open = await StartAsync(broken, r => r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 1 }))
        {
            for (var i = 0; i < 3; i++) Assert.Equal(HttpStatusCode.OK, (await BuyAsync(open)).StatusCode);
        }

        await using (var closed = await StartAsync(broken, r =>
        {
            r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 1 };
            r.OnStoreFailure = NeoRateLimitFailureMode.Reject;
        }))
        {
            var rejected = await BuyAsync(closed);
            Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
            Assert.Equal(1, rejected.Headers.RetryAfter?.Delta?.TotalSeconds);
        }

        // 느린 저장소 — StoreTimeout 을 넘으면 장애와 같다
        var slow = new CountingStore { Before = () => Task.Delay(TimeSpan.FromSeconds(10)) };
        await using var timeout = await StartAsync(slow, r =>
        {
            r.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 1 };
            r.StoreTimeout = TimeSpan.FromMilliseconds(100);
            r.OnStoreFailure = NeoRateLimitFailureMode.Reject;
        });
        var started = Stopwatch.StartNew();
        Assert.Equal(HttpStatusCode.TooManyRequests, (await BuyAsync(timeout)).StatusCode);
        Assert.InRange(started.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Redis_store_without_a_registered_store_fails_at_startup()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedHost.StartAsync(o =>
        {
            o.RateLimit.Enabled = true;
            o.RateLimit.Store = NeoRateLimitStore.Redis;
            o.RateLimit.Policies["purchase"] = new NeoRateLimitPolicy { PermitLimit = 1 };
        }));
        Assert.Contains("AddNeoRedis", error.Message, StringComparison.Ordinal);
    }
}

/// <summary>최소 클라이언트 버전 (Neo:Web:ClientVersion) — 426 ProblemDetails.</summary>
public sealed class ClientVersionTests
{
    private static Task<ProtectedHost> StartAsync(bool requireHeader = false)
        => ProtectedHost.StartAsync(o =>
        {
            o.ClientVersion.Minimum["android"] = "2.0";
            o.ClientVersion.Minimum["default"] = "1.0";
            o.ClientVersion.UpdateUrls["android"] = "https://store.test/android";
            o.ClientVersion.UpdateUrls["default"] = "https://example.test/download";
            o.ClientVersion.RequireHeader = requireHeader;
        }, map: app =>
        {
            app.MapGet("/api/x", () => Results.Ok());
            app.MapGet("/api/notice", () => Results.Ok()).AllowAnyClientVersion();
        });

    [Theory]
    [InlineData("1.5.3 (Unity Android)", HttpStatusCode.UpgradeRequired)]
    [InlineData("2.0 (Unity Android)", HttpStatusCode.OK)]
    [InlineData("v2.1.0-beta (Godot android)", HttpStatusCode.OK)]
    [InlineData("1.5 (Unity iOS)", HttpStatusCode.OK)]            // iOS 키가 없으면 default(1.0)
    [InlineData("0.9 (Unity iOS)", HttpStatusCode.UpgradeRequired)]
    [InlineData("neo-client-tests/1.0", HttpStatusCode.OK)]       // 버전을 읽지 못하면 헤더가 없는 것과 같다
    public async Task Compares_against_the_platform_minimum(string version, HttpStatusCode expected)
    {
        await using var host = await StartAsync();
        var response = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/x", version: version));
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task Old_clients_get_426_with_the_update_url()
    {
        await using var host = await StartAsync();
        var response = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/x", version: "1.2 (Unity Android)"));

        var problem = await response.ReadProblemAsync();
        Assert.Equal("client.update_required", problem.Code());
        Assert.Equal("2.0", problem.GetProperty("minimumVersion").GetString());
        Assert.Equal("https://store.test/android", problem.GetProperty("updateUrl").GetString());
        Assert.Equal("Unity Android", problem.GetProperty("platform").GetString());
    }

    [Fact]
    public async Task Query_parameter_health_and_exempt_endpoints()
    {
        await using var host = await StartAsync(requireHeader: true);

        // 헤더가 없으면 (RequireHeader) 426 client.version_required
        var missing = await host.Client.GetAsync("/api/x");
        Assert.Equal(HttpStatusCode.UpgradeRequired, missing.StatusCode);
        Assert.Equal("client.version_required", (await missing.ReadProblemAsync()).Code());

        // WebSocket 처럼 헤더를 못 달면 쿼리로
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/x?neo_client_version=" + Uri.EscapeDataString("2.0 (Web Android)"))).StatusCode);
        Assert.Equal(HttpStatusCode.UpgradeRequired, (await host.Client.GetAsync("/api/x?neo_client_version=1.0%20(Web%20Android)")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/notice")).StatusCode);
    }

    [Fact]
    public async Task Off_by_default_and_rejects_bad_configuration()
    {
        await using (var host = await ProtectedHost.StartAsync(map: app => app.MapGet("/api/x", () => Results.Ok())))
        {
            Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/x", version: "0.0.1 (Android)"))).StatusCode);
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => ProtectedHost.StartAsync(o => o.ClientVersion.Minimum["android"] = "latest"));
    }

    [Theory]
    [InlineData("1.4.2 (Unity Android)", "1.4.2", "Unity Android")]
    [InlineData("3", "3.0", null)]
    [InlineData("V10.0.1+build.7 (Cocos; iOS)", "10.0.1", "Cocos; iOS")]
    [InlineData(" 2.0-rc1 ", "2.0", null)]
    public void Parses_version_and_platform(string header, string version, string? platform)
    {
        Assert.True(ClientVersionHeader.TryParse(header, out var parsed, out var parsedPlatform));
        Assert.Equal(Version.Parse(version), parsed);
        Assert.Equal(platform, parsedPlatform);
    }

    [Theory]
    [InlineData("Unity Android", "android")]
    [InlineData("Cocos; iOS", "ios")]
    [InlineData("AndroidTV", null)]       // 단어 단위로만 맞춘다
    [InlineData("android-tv", "android-tv")]   // 더 긴 키가 먼저
    public void Matches_platform_words(string platform, string? expected)
        => Assert.Equal(expected, ClientVersionHeader.MatchPlatform(platform, ["android", "ios", "android-tv", "default"]));
}

/// <summary>접근 가드 (IUserAccessGuard) — 인증 직후 요청을 막는다.</summary>
public sealed class UserAccessGuardTests
{
    private sealed class BlockList : IUserAccessGuard
    {
        public int Calls;

        public ValueTask<Error?> CheckAsync(string userId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            return ValueTask.FromResult<Error?>(userId == "bad"
                ? new Error("account.sanctioned", "막힌 사용자", ErrorType.Forbidden) { Extensions = new Dictionary<string, object?> { ["sanctionReason"] = "test" } }
                : null);
        }
    }

    [Fact]
    public async Task Blocks_guarded_users_except_on_skipped_endpoints()
    {
        var guard = new BlockList();
        await using var host = await ProtectedHost.StartAsync(services: s => s.AddSingleton<IUserAccessGuard>(guard), map: app =>
        {
            app.MapGet("/api/x", () => Results.Ok());
            app.MapPost("/api/logout", () => Results.NoContent()).SkipUserAccessGuard();
        });

        var blocked = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/x", "bad"));
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        var problem = await blocked.ReadProblemAsync();
        Assert.Equal("account.sanctioned", problem.Code());
        Assert.Equal("test", problem.GetProperty("sanctionReason").GetString());

        Assert.Equal(HttpStatusCode.OK, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, "/api/x", "good"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Post, "/api/logout", "bad"))).StatusCode);

        // 익명 요청은 가드를 부르지 않는다
        var calls = guard.Calls;
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/x")).StatusCode);
        Assert.Equal(calls, guard.Calls);
    }
}
