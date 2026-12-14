using System.Text.Json;
using Neo.Infrastructure.Idempotency;
using StackExchange.Redis;

namespace Neo.Infrastructure.Redis;

/// <summary>
/// Redis 멱등 키 저장소: 키 "{InstanceName}idem:{key}" 에 기록을 JSON 으로 둔다.
/// 처리 권한은 SET NX PX 로 한 요청만 얻고, 완료 · 해제는 Lua 로 "내가 쓴 처리 중 기록일 때만" 바꾼다 (만료 뒤 다른 요청이 얻은 권한을 덮지 않게).
/// </summary>
public sealed class RedisIdempotencyStore : IIdempotencyStore
{
    private const string CompleteScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
          redis.call('SET', KEYS[1], ARGV[2], 'PX', ARGV[3])
          return 1
        end
        return 0
        """;

    private const string ReleaseScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
          return redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;

    public RedisIdempotencyStore(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "idem:";
    }

    private RedisKey Key(string key) => new(_prefix + key);

    public async Task<IdempotencyBeginResult> TryBeginAsync(string key, string fingerprint, TimeSpan lockTtl, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase();
        var pending = JsonSerializer.Serialize(new IdempotencyRecord { Fingerprint = fingerprint, Owner = Guid.NewGuid().ToString("N") }, Json);

        // 기록이 막 만료돼 GET 이 비면 한 번 더 시도한다
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await db.StringSetAsync(Key(key), pending, lockTtl, When.NotExists).ConfigureAwait(false))
                return new IdempotencyBeginResult(pending, null);   // 토큰 = 쓴 값 그대로 (완료 · 해제 때 비교)

            var existing = await db.StringGetAsync(Key(key)).ConfigureAwait(false);
            if (existing.HasValue) return new IdempotencyBeginResult(null, JsonSerializer.Deserialize<IdempotencyRecord>(existing.ToString(), Json));
        }

        throw new InvalidOperationException("멱등 키를 기록하지 못했습니다: " + key);
    }

    public async Task<bool> CompleteAsync(string key, string token, IdempotencyRecord record, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var stored = new IdempotencyRecord
        {
            Fingerprint = record.Fingerprint,
            Completed = true,
            StatusCode = record.StatusCode,
            ContentType = record.ContentType,
            Headers = record.Headers,
            Body = record.Body,
            BodyOmitted = record.BodyOmitted,
        };
        var result = await _redis.GetDatabase().ScriptEvaluateAsync(
            CompleteScript,
            [Key(key)],
            [token, JsonSerializer.Serialize(stored, Json), (long)ttl.TotalMilliseconds]).ConfigureAwait(false);
        return (long)result == 1;
    }

    public Task ReleaseAsync(string key, string token, CancellationToken cancellationToken = default)
        => _redis.GetDatabase().ScriptEvaluateAsync(ReleaseScript, [Key(key)], [token]);
}
