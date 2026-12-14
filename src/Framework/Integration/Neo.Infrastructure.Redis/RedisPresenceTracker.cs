using Neo.Infrastructure.Realtime;
using StackExchange.Redis;

namespace Neo.Infrastructure.Redis;

/// <summary>
/// Redis 프레즌스: 사용자마다 정렬 집합 "{InstanceName}presence:{userId}" (값 = 연결 ID, 점수 = 접속 시각) — 서버가 여러 대여도 같은 목록을 본다.
/// 추가·삭제와 개수 확인, 중복 접속 때의 교체(<see cref="ReplaceConnectionsAsync"/>)는 MULTI/EXEC 로 한 번에 한다. 서버가 비정상 종료하면 그 서버의 연결이 남으므로 키에 만료(<see cref="Expiry"/>)를 두고 접속마다 늘린다.
/// </summary>
public sealed class RedisPresenceTracker : IPresenceTracker
{
    /// <summary>마지막 접속 이후 이 시간이 지나면 남은 연결 기록을 버린다 (죽은 서버의 연결 정리).</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(24);

    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;

    public RedisPresenceTracker(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "presence:";
    }

    private RedisKey Key(string userId) => new(_prefix + userId);

    public async Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var tran = _redis.GetDatabase().CreateTransaction();
        var added = tran.SortedSetAddAsync(Key(userId), connectionId, DateTime.UtcNow.Ticks);
        var count = tran.SortedSetLengthAsync(Key(userId));
        _ = tran.KeyExpireAsync(Key(userId), Expiry);
        await tran.ExecuteAsync().ConfigureAwait(false);
        return await added.ConfigureAwait(false) && await count.ConfigureAwait(false) == 1;
    }

    public async Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var tran = _redis.GetDatabase().CreateTransaction();
        var removed = tran.SortedSetRemoveAsync(Key(userId), connectionId);
        var count = tran.SortedSetLengthAsync(Key(userId));
        await tran.ExecuteAsync().ConfigureAwait(false);
        return await removed.ConfigureAwait(false) && await count.ConfigureAwait(false) == 0;
    }

    public async Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default)
        => await _redis.GetDatabase().SortedSetLengthAsync(Key(userId)).ConfigureAwait(false) > 0;

    public async Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default)
        => (await _redis.GetDatabase().SortedSetRangeByRankAsync(Key(userId)).ConfigureAwait(false)).Select(v => v.ToString()).ToArray();

    /// <summary>
    /// 읽기(ZRANGE) · 지우기(DEL) · 추가(ZADD) · 만료를 MULTI/EXEC 한 번으로 한다 — Redis 는 트랜잭션을 다른 명령과 섞지 않으므로
    /// 여러 서버에서 거의 동시에 들어와도 차례로 적용되고, 마지막에 적용된 연결 하나만 남는다 (Lua 스크립트 없이 원자적).
    /// </summary>
    public async Task<IReadOnlyList<string>> ReplaceConnectionsAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var tran = _redis.GetDatabase().CreateTransaction();
        var existing = tran.SortedSetRangeByRankAsync(Key(userId));
        _ = tran.KeyDeleteAsync(Key(userId));
        _ = tran.SortedSetAddAsync(Key(userId), connectionId, DateTime.UtcNow.Ticks);
        _ = tran.KeyExpireAsync(Key(userId), Expiry);
        await tran.ExecuteAsync().ConfigureAwait(false);
        return (await existing.ConfigureAwait(false)).Select(v => v.ToString()).Where(c => c != connectionId).ToArray();
    }
}
