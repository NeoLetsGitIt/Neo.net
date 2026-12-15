using Neo.Infrastructure.RateLimiting;
using StackExchange.Redis;

namespace Neo.Infrastructure.Redis;

/// <summary>
/// Redis 요청 제한 저장소: 알고리즘마다 Lua 스크립트 하나가 "읽고 · 판단하고 · 쓰기"를 원자적으로 한다 (서버 여러 대가 동시에 세도 한도를 넘지 않는다).
/// 시각은 Redis 서버의 TIME 을 쓴다 — 앱 서버끼리 시계가 어긋나도 창이 같다.
/// 키: "{InstanceName}rl:{{파티션 키}}…" — 해시 태그로 한 키의 창 · 버킷이 Redis Cluster 의 같은 슬롯에 놓인다. 키는 창 · 버킷이 끝나면 스스로 만료된다.
/// </summary>
public sealed class RedisRateLimitStore : IDistributedRateLimitStore
{
    // ARGV: limit, windowMs → {허용 1/0, 다시 시도까지 ms}. 거절된 요청은 세지 않는다.
    private const string FixedWindowScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local limit = tonumber(ARGV[1])
        local w = tonumber(ARGV[2])
        local idx = math.floor(now / w)
        local k = KEYS[1] .. ':' .. idx
        local c = tonumber(redis.call('GET', k) or '0')
        if c >= limit then
          return {0, (idx + 1) * w - now}
        end
        redis.call('INCR', k)
        if c == 0 then redis.call('PEXPIRE', k, w) end
        return {1, 0}
        """;

    // 미끄러지는 창 (두 창 어림): 지금 창의 수 + 지난 창의 수 × 지난 창이 아직 걸쳐 있는 비율.
    private const string SlidingWindowScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local limit = tonumber(ARGV[1])
        local w = tonumber(ARGV[2])
        local idx = math.floor(now / w)
        local cur = KEYS[1] .. ':' .. idx
        local c = tonumber(redis.call('GET', cur) or '0')
        local p = tonumber(redis.call('GET', KEYS[1] .. ':' .. (idx - 1)) or '0')
        local elapsed = now - idx * w
        if p * (w - elapsed) / w + c >= limit then
          local wait
          if c >= limit or p == 0 then
            wait = (idx + 1) * w - now
          else
            wait = math.ceil(w - elapsed - (limit - c) * w / p) + 1
          end
          if wait < 1 then wait = 1 end
          return {0, wait}
        end
        redis.call('INCR', cur)
        if c == 0 then redis.call('PEXPIRE', cur, w * 2) end
        return {1, 0}
        """;

    // 토큰 버킷: ARGV limit(버킷 크기), tokensPerPeriod, periodMs. 상태 {tokens, ts} 를 해시 하나에.
    private const string TokenBucketScript = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local cap = tonumber(ARGV[1])
        local per = tonumber(ARGV[2])
        local period = tonumber(ARGV[3])
        local h = redis.call('HMGET', KEYS[1], 'tokens', 'ts')
        local tokens = tonumber(h[1])
        local ts = tonumber(h[2])
        if tokens == nil or ts == nil then
          tokens = cap
          ts = now
        end
        local periods = math.floor((now - ts) / period)
        if periods > 0 then
          tokens = math.min(cap, tokens + periods * per)
          ts = ts + periods * period
        end
        local ttl = period * (math.ceil(cap / per) + 1)
        if tokens >= 1 then
          redis.call('HSET', KEYS[1], 'tokens', tokens - 1, 'ts', ts)
          redis.call('PEXPIRE', KEYS[1], ttl)
          return {1, 0}
        end
        redis.call('HSET', KEYS[1], 'tokens', tokens, 'ts', ts)
        redis.call('PEXPIRE', KEYS[1], ttl)
        return {0, ts + period - now}
        """;

    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;

    public RedisRateLimitStore(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "rl:";
    }

    public async Task<DistributedRateLimitDecision> AcquireAsync(string key, DistributedRateLimitRule rule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var redisKey = new RedisKey(_prefix + "{" + key + "}");
        var window = Milliseconds(rule.Window);
        var (script, args) = rule.Algorithm switch
        {
            DistributedRateLimitAlgorithm.SlidingWindow => (SlidingWindowScript, new RedisValue[] { rule.PermitLimit, window }),
            DistributedRateLimitAlgorithm.TokenBucket => (TokenBucketScript, new RedisValue[] { rule.PermitLimit, Math.Max(1, rule.TokensPerPeriod), Milliseconds(rule.ReplenishmentPeriod) }),
            _ => (FixedWindowScript, new RedisValue[] { rule.PermitLimit, window }),
        };

        var result = (RedisResult[]?)await _redis.GetDatabase().ScriptEvaluateAsync(script, [redisKey], args).ConfigureAwait(false);
        if (result is not { Length: 2 }) throw new InvalidOperationException("요청 제한 스크립트가 예상하지 못한 값을 돌려주었습니다: " + key);
        return new DistributedRateLimitDecision((long)result[0] == 1, TimeSpan.FromMilliseconds(Math.Max(0, (long)result[1])));
    }

    private static long Milliseconds(TimeSpan value) => Math.Max(1, (long)Math.Ceiling(value.TotalMilliseconds));
}
