using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Infrastructure.RateLimiting;
using Neo.Core.Results;
using Neo.Web.Errors;

namespace Neo.Web.RateLimiting;

/// <summary>요청 제한 알고리즘 (ASP.NET Core RateLimiter).</summary>
public enum NeoRateLimitAlgorithm
{
    /// <summary>고정 창: Window 마다 PermitLimit 개.</summary>
    FixedWindow = 0,

    /// <summary>미끄러지는 창: Window 를 SegmentsPerWindow 개로 나눠 경계의 몰림을 줄인다.</summary>
    SlidingWindow = 1,

    /// <summary>토큰 버킷: 최대 PermitLimit 개까지 모았다가 쓰고, ReplenishmentPeriod 마다 TokensPerPeriod 개씩 채운다 (짧은 폭주 허용).</summary>
    TokenBucket = 2,

    /// <summary>동시 실행 수: 한 번에 PermitLimit 개까지.</summary>
    Concurrency = 3,
}

/// <summary>무엇마다 따로 세는가.</summary>
public enum NeoRateLimitPartition
{
    /// <summary>로그인한 사용자마다, 로그인 안 한 요청은 IP 마다 (기본).</summary>
    UserOrIp = 0,

    /// <summary>IP 마다 (로그인 · 가입처럼 아직 사용자가 없는 요청).</summary>
    Ip = 1,

    /// <summary>모두 합쳐 하나 (외부 API 보호 등).</summary>
    Global = 2,
}

/// <summary>한도를 어디서 세는가.</summary>
public enum NeoRateLimitStore
{
    /// <summary>서버마다 메모리에서 (기본). 서버가 N 대면 한도도 사실상 N 배.</summary>
    Memory = 0,

    /// <summary>
    /// Redis 에서 — 모든 서버가 한도를 나눠 쓴다 (<c>AddNeoRedis</c> 필요). FixedWindow · SlidingWindow · TokenBucket 만 해당하고
    /// Concurrency 는 서버마다 센다. Redis 에서는 QueueLimit 이 없다 (넘으면 바로 429).
    /// </summary>
    Redis = 1,
}

/// <summary>Redis 를 쓸 수 없을 때 (끊김 · 시간 초과) 요청을 어떻게 하는가.</summary>
public enum NeoRateLimitFailureMode
{
    /// <summary>통과시킨다 (fail-open, 기본) — 제한보다 서비스가 우선. 경고 로그를 남긴다.</summary>
    Allow = 0,

    /// <summary>거절한다 (fail-closed) — 429 + Retry-After 1초. 비싼 외부 API · 결제처럼 넘치면 안 되는 곳에.</summary>
    Reject = 1,
}

/// <summary>요청 제한 정책 하나 ("Neo:Web:RateLimit:Policies:{이름}").</summary>
public sealed class NeoRateLimitPolicy
{
    public NeoRateLimitAlgorithm Algorithm { get; set; } = NeoRateLimitAlgorithm.FixedWindow;

    /// <summary>창마다 허용 수 (TokenBucket 은 버킷 크기, Concurrency 는 동시 실행 수).</summary>
    public int PermitLimit { get; set; } = 60;

    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>SlidingWindow 의 조각 수.</summary>
    public int SegmentsPerWindow { get; set; } = 6;

    /// <summary>TokenBucket 이 채우는 수 (없으면 PermitLimit).</summary>
    public int? TokensPerPeriod { get; set; }

    /// <summary>TokenBucket 이 채우는 주기 (없으면 Window).</summary>
    public TimeSpan? ReplenishmentPeriod { get; set; }

    /// <summary>한도를 넘은 요청을 기다리게 할 수 (기본 0 — 바로 429).</summary>
    public int QueueLimit { get; set; }

    public NeoRateLimitPartition PartitionBy { get; set; } = NeoRateLimitPartition.UserOrIp;

    /// <summary>엔드포인트(경로 패턴)마다 따로 센다 — 한 정책을 여러 API 에 붙여도 서로의 한도를 쓰지 않는다.</summary>
    public bool PerEndpoint { get; set; }
}

/// <summary>
/// appsettings 의 "Neo:Web:RateLimit" 섹션. <see cref="Enabled"/> 가 true 일 때만 RateLimiter 를 등록하고 파이프라인에 넣는다 (기본 꺼짐).
/// 엔드포인트에는 이름으로 붙인다: <c>.RequireRateLimiting("purchase")</c> · <c>[EnableRateLimiting("purchase")]</c>.
/// <see cref="GlobalPolicy"/> 를 주면 그 정책이 모든 요청에도 걸린다 (헬스 체크 · <see cref="ExemptPaths"/> 제외).
/// 한도를 넘으면 429 ProblemDetails(code "rate_limited", retryAfterSeconds) + Retry-After 헤더.
/// </summary>
public sealed class NeoRateLimitOptions
{
    public bool Enabled { get; set; }

    /// <summary>이름 → 정책. 이름은 대소문자를 구분하지 않는다.</summary>
    public Dictionary<string, NeoRateLimitPolicy> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>모든 요청에 거는 정책 이름 (없으면 이름 붙인 엔드포인트에만).</summary>
    public string? GlobalPolicy { get; set; }

    /// <summary>전역 정책에서 빼는 경로 접두사 (예: "/hubs").</summary>
    public string[] ExemptPaths { get; set; } = Array.Empty<string>();

    /// <summary>한도를 세는 곳 (기본 Memory — 서버마다). Redis 면 서버 여러 대가 한도를 나눠 쓴다.</summary>
    public NeoRateLimitStore Store { get; set; } = NeoRateLimitStore.Memory;

    /// <summary>Store 가 Redis 일 때 Redis 를 쓸 수 없으면 (기본 Allow — 통과).</summary>
    public NeoRateLimitFailureMode OnStoreFailure { get; set; } = NeoRateLimitFailureMode.Allow;

    /// <summary>Store 가 Redis 일 때 한 번 세는 데 기다리는 최대 시간 (기본 0.5초). 넘으면 <see cref="OnStoreFailure"/> 대로.</summary>
    public TimeSpan StoreTimeout { get; set; } = TimeSpan.FromMilliseconds(500);
}

internal static class NeoRateLimiting
{
    public static void Add(IServiceCollection services, NeoWebOptions web)
    {
        var options = web.RateLimit;
        if (options.GlobalPolicy is { Length: > 0 } global && !options.Policies.ContainsKey(global))
            throw new InvalidOperationException($"Neo:Web:RateLimit:GlobalPolicy '{global}' 정책이 Policies 에 없습니다.");

        if (options.Store == NeoRateLimitStore.Redis) services.AddSingleton<IStartupFilter, StoreCheck>();

        services.AddRateLimiter(limiter =>
        {
            limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            limiter.OnRejected = OnRejectedAsync;

            foreach (var (name, policy) in options.Policies)
            {
                var policyName = name;
                limiter.AddPolicy(policyName, context => Partition(policyName, policy, context, options));
            }

            if (options.GlobalPolicy is { Length: > 0 } globalName)
            {
                var policy = options.Policies[globalName];
                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    IsExempt(context, web, options) ? RateLimitPartition.GetNoLimiter("exempt") : Partition("global:" + globalName, policy, context, options));
            }
        });
    }

    /// <summary>Store = Redis 인데 저장소가 없으면 첫 요청이 아니라 시작할 때 알린다 (AddNeoRedis 는 AddNeoWeb 뒤에 불러도 된다).</summary>
    private sealed class StoreCheck(IServiceProvider services) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        {
            if (services.GetService<IDistributedRateLimitStore>() is null)
                throw new InvalidOperationException("Neo:Web:RateLimit:Store 가 Redis 인데 IDistributedRateLimitStore 가 없습니다 — AddNeoRedis 를 호출하세요.");
            return next;
        }
    }

    private static bool IsExempt(HttpContext context, NeoWebOptions web, NeoRateLimitOptions options)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments(web.HealthCheckPath, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var prefix in options.ExemptPaths)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>정책 → 파티션 (키: 정책 이름 · 엔드포인트 · 사용자/IP).</summary>
    internal static RateLimitPartition<string> Partition(string name, NeoRateLimitPolicy policy, HttpContext context, NeoRateLimitOptions? options = null)
    {
        var who = policy.PartitionBy switch
        {
            NeoRateLimitPartition.Global => "*",
            NeoRateLimitPartition.Ip => "ip:" + context.Connection.RemoteIpAddress,
            _ => ProblemWriter.UserIdOf(context) is { } userId ? "u:" + userId : "ip:" + context.Connection.RemoteIpAddress,
        };
        var endpoint = policy.PerEndpoint
            ? (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? context.Request.Path.Value ?? string.Empty
            : string.Empty;
        var key = name + "|" + endpoint + "|" + who;

        if (options?.Store == NeoRateLimitStore.Redis && policy.Algorithm != NeoRateLimitAlgorithm.Concurrency)
        {
            var services = context.RequestServices;
            return RateLimitPartition.Get(key, k => new DistributedRateLimiter(
                services.GetService<IDistributedRateLimitStore>()
                    ?? throw new InvalidOperationException("Neo:Web:RateLimit:Store 가 Redis 인데 IDistributedRateLimitStore 가 없습니다 — AddNeoRedis 를 호출하세요."),
                k,
                Rule(policy),
                options,
                services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DistributedRateLimiter))));
        }

        return policy.Algorithm switch
        {
            NeoRateLimitAlgorithm.SlidingWindow => RateLimitPartition.GetSlidingWindowLimiter(key, _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = policy.Window,
                SegmentsPerWindow = Math.Max(1, policy.SegmentsPerWindow),
                QueueLimit = policy.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            }),
            NeoRateLimitAlgorithm.TokenBucket => RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = policy.PermitLimit,
                TokensPerPeriod = policy.TokensPerPeriod ?? policy.PermitLimit,
                ReplenishmentPeriod = policy.ReplenishmentPeriod ?? policy.Window,
                QueueLimit = policy.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            }),
            NeoRateLimitAlgorithm.Concurrency => RateLimitPartition.GetConcurrencyLimiter(key, _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                QueueLimit = policy.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            }),
            _ => RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = policy.PermitLimit,
                Window = policy.Window,
                QueueLimit = policy.QueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            }),
        };
    }

    private static DistributedRateLimitRule Rule(NeoRateLimitPolicy policy) => new(
        policy.Algorithm switch
        {
            NeoRateLimitAlgorithm.SlidingWindow => DistributedRateLimitAlgorithm.SlidingWindow,
            NeoRateLimitAlgorithm.TokenBucket => DistributedRateLimitAlgorithm.TokenBucket,
            _ => DistributedRateLimitAlgorithm.FixedWindow,
        },
        policy.PermitLimit,
        policy.Window,
        policy.TokensPerPeriod ?? policy.PermitLimit,
        policy.ReplenishmentPeriod ?? policy.Window);

    private static async ValueTask OnRejectedAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        // 동시 실행 제한은 다시 시도할 시각을 알려 주지 않는다 — 1초
        var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : 1;

        var http = context.HttpContext;
        http.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        var error = new Error("rate_limited", NeoText.Get("neo.error.rate_limited", seconds))
        {
            Extensions = new Dictionary<string, object?> { ["retryAfterSeconds"] = seconds },
        };
        await ProblemWriter.WriteAsync(http, error, StatusCodes.Status429TooManyRequests).ConfigureAwait(false);
    }
}
