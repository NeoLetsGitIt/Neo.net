namespace Neo.Infrastructure.RateLimiting;

/// <summary>서버 간에 한도를 나눠 세는 요청 제한 알고리즘.</summary>
public enum DistributedRateLimitAlgorithm
{
    /// <summary>고정 창: 창마다 <see cref="DistributedRateLimitRule.PermitLimit"/> 개.</summary>
    FixedWindow = 0,

    /// <summary>미끄러지는 창: 지난 창의 수를 남은 비율만큼 더해 어림한다 (창 경계에 몰리는 것을 줄인다).</summary>
    SlidingWindow = 1,

    /// <summary>토큰 버킷: 최대 PermitLimit 개까지 모았다가 쓰고, 주기마다 TokensPerPeriod 개씩 채운다.</summary>
    TokenBucket = 2,
}

/// <summary>한도 하나 (키마다 따로 센다).</summary>
public sealed record DistributedRateLimitRule(
    DistributedRateLimitAlgorithm Algorithm,
    int PermitLimit,
    TimeSpan Window,
    int TokensPerPeriod,
    TimeSpan ReplenishmentPeriod);

/// <summary>한 번 세어 본 결과. 거절이면 <see cref="RetryAfter"/> 뒤에 다시 시도할 수 있다.</summary>
public readonly record struct DistributedRateLimitDecision(bool Allowed, TimeSpan RetryAfter);

/// <summary>
/// 여러 서버가 함께 쓰는 요청 제한 저장소 (Neo.Web 의 <c>Neo:Web:RateLimit:Store = Redis</c>).
/// 한 번의 호출이 "세고 · 판단하고 · 쓰는" 일을 원자적으로 해야 한다 — 서버 여러 대가 같은 키를 동시에 세도 한도를 넘지 않게.
/// 구현: <c>Neo.Infrastructure.Redis</c> 의 RedisRateLimitStore (<c>AddNeoRedis</c> 가 등록).
/// </summary>
public interface IDistributedRateLimitStore
{
    Task<DistributedRateLimitDecision> AcquireAsync(string key, DistributedRateLimitRule rule, CancellationToken cancellationToken = default);
}
