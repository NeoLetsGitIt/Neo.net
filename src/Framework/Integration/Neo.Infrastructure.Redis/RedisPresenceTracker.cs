using Neo.Infrastructure.Realtime;
using StackExchange.Redis;

namespace Neo.Infrastructure.Redis;

/// <summary>
/// Redis 프레즌스 — 서버가 여러 대여도 같은 목록 · 수를 본다. 키 (접두사 = InstanceName):
/// <list type="bullet">
/// <item>"presence:{userId}" — 정렬 집합: 사용자의 연결 ID (점수 = 접속 시각, 접속 순서)</item>
/// <item>"presence-online" — 정렬 집합: 접속 중인 사용자 ID (점수 0 — 사용자 ID 순서로 쪽 나누기, ZRANGEBYLEX)</item>
/// <item>"presence-leases" — 정렬 집합: "연결 ID|사용자 ID" (점수 = 임대 만료 시각, Redis 서버 시계 ms)</item>
/// </list>
/// 접속 · 해제 · 중복 접속 교체는 Lua 스크립트 하나로 세 키를 함께 바꾼다 (원자적).
/// 서버가 비정상 종료하면 그 서버의 연결이 남는다 — 살아 있는 서버는 자기 연결의 임대를 주기적으로 늘리고(<see cref="RefreshAsync"/>, Neo.Realtime 이 부른다),
/// 그때 임대가 끝난 연결(죽은 서버의 것)을 지운다. 그래서 죽은 서버의 연결은 <see cref="RedisOptions.PresenceLease"/> + 알림 간격 안에 사라진다.
/// Redis Cluster: 키가 여러 슬롯에 흩어지므로 지원하지 않는다 (단일 · 복제 · Sentinel).
/// </summary>
public sealed class RedisPresenceTracker : IPresenceTracker
{
    /// <summary>사용자 키의 만료 — 접속 · 알림마다 늘린다 (임대와 별개로 남은 키를 치우는 안전장치).</summary>
    public static readonly TimeSpan Expiry = TimeSpan.FromHours(24);

    private const int SweepBatch = 1000;
    private const int RefreshBatch = 500;

    // KEYS: user, online, leases · ARGV: connectionId, ticks, userId, leaseMs, expirySeconds, replace(0/1)
    private static readonly LuaScript Connect = LuaScript.Prepare("""
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local removed = {}
        if @replace == '1' then
          removed = redis.call('ZRANGE', @user, 0, -1)
          for _, c in ipairs(removed) do redis.call('ZREM', @leases, c .. '|' .. @userId) end
          redis.call('DEL', @user)
        end
        local added = redis.call('ZADD', @user, @ticks, @connectionId)
        redis.call('EXPIRE', @user, @expiry)
        redis.call('ZADD', @online, 0, @userId)
        redis.call('ZADD', @leases, now + tonumber(@leaseMs), @connectionId .. '|' .. @userId)
        return { added, redis.call('ZCARD', @user), removed }
        """);

    private static readonly LuaScript Disconnect = LuaScript.Prepare("""
        local removed = redis.call('ZREM', @user, @connectionId)
        redis.call('ZREM', @leases, @connectionId .. '|' .. @userId)
        local left = redis.call('ZCARD', @user)
        if left == 0 then redis.call('ZREM', @online, @userId) end
        return { removed, left }
        """);

    // KEYS: online, leases · ARGV: prefix, leaseMs, expirySeconds, ticks, then (connectionId, userId) pairs
    // 살아 있는 연결의 임대를 늘린다. 이미 지워진 연결(임대가 끝나 정리됐거나 Redis 가 비워졌거나)은 다시 넣는다.
    private const string RefreshSource = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local lease = now + tonumber(ARGV[2])
        for i = 5, #ARGV, 2 do
          local c, u = ARGV[i], ARGV[i + 1]
          local user = ARGV[1] .. u
          if not redis.call('ZSCORE', user, c) then redis.call('ZADD', user, ARGV[4], c) end
          redis.call('EXPIRE', user, ARGV[3])
          redis.call('ZADD', KEYS[1], 0, u)
          redis.call('ZADD', KEYS[2], lease, c .. '|' .. u)
        end
        return 0
        """;

    // KEYS: online, leases · ARGV: prefix, limit — 임대가 끝난 연결을 지우고, 그래서 연결이 하나도 없게 된 사용자 ID 를 돌려준다
    private const string SweepSource = """
        local t = redis.call('TIME')
        local now = tonumber(t[1]) * 1000 + math.floor(tonumber(t[2]) / 1000)
        local expired = redis.call('ZRANGEBYSCORE', KEYS[2], '-inf', now, 'LIMIT', 0, tonumber(ARGV[2]))
        local offline = {}
        for _, m in ipairs(expired) do
          redis.call('ZREM', KEYS[2], m)
          local i = string.find(m, '|', 1, true)
          if i then
            local c, u = string.sub(m, 1, i - 1), string.sub(m, i + 1)
            local user = ARGV[1] .. u
            redis.call('ZREM', user, c)
            if redis.call('ZCARD', user) == 0 and redis.call('ZREM', KEYS[1], u) == 1 then table.insert(offline, u) end
          end
        end
        return { #expired, offline }
        """;

    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;
    private readonly RedisKey _online;
    private readonly RedisKey _leases;
    private readonly long _leaseMs;

    public RedisPresenceTracker(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "presence:";
        _online = new RedisKey(options.InstanceName + "presence-online");
        _leases = new RedisKey(options.InstanceName + "presence-leases");
        _leaseMs = (long)options.PresenceLease.TotalMilliseconds;
        if (_leaseMs <= 0) throw new ArgumentOutOfRangeException(nameof(options), "Neo:Redis:PresenceLease 는 0 보다 커야 합니다.");
    }

    private RedisKey Key(string userId) => new(_prefix + userId);

    private async Task<RedisResult[]> ConnectAsync(string userId, string connectionId, bool replace)
        => (RedisResult[])(await _redis.GetDatabase().ScriptEvaluateAsync(Connect, new
        {
            user = Key(userId),
            online = _online,
            leases = _leases,
            connectionId,
            ticks = DateTime.UtcNow.Ticks,
            userId,
            leaseMs = _leaseMs,
            expiry = (long)Expiry.TotalSeconds,
            replace = replace ? "1" : "0",
        }).ConfigureAwait(false))!;

    public async Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var result = await ConnectAsync(userId, connectionId, replace: false).ConfigureAwait(false);
        return (long)result[0] == 1 && (long)result[1] == 1;
    }

    public async Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var result = (RedisResult[])(await _redis.GetDatabase().ScriptEvaluateAsync(Disconnect, new
        {
            user = Key(userId),
            online = _online,
            leases = _leases,
            connectionId,
            userId,
        }).ConfigureAwait(false))!;
        return (long)result[0] == 1 && (long)result[1] == 0;
    }

    public async Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default)
        => await _redis.GetDatabase().SortedSetLengthAsync(Key(userId)).ConfigureAwait(false) > 0;

    public async Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default)
        => (await _redis.GetDatabase().SortedSetRangeByRankAsync(Key(userId)).ConfigureAwait(false)).Select(v => v.ToString()).ToArray();

    /// <summary>
    /// 읽기 · 지우기 · 추가를 스크립트 하나로 한다 — Redis 는 스크립트를 다른 명령과 섞지 않으므로
    /// 여러 서버에서 거의 동시에 들어와도 차례로 적용되고, 마지막에 적용된 연결 하나만 남는다.
    /// </summary>
    public async Task<IReadOnlyList<string>> ReplaceConnectionsAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        var result = await ConnectAsync(userId, connectionId, replace: true).ConfigureAwait(false);
        return ((RedisResult[])result[2]!).Select(v => v.ToString()).Where(c => c != connectionId).ToArray();
    }

    public async Task<long> CountOnlineAsync(CancellationToken cancellationToken = default)
        => await _redis.GetDatabase().SortedSetLengthAsync(_online).ConfigureAwait(false);

    public async Task<OnlineUsersPage> GetOnlineUsersAsync(string? after = null, int take = 100, CancellationToken cancellationToken = default)
    {
        take = PresencePagingLimit(take);
        // 점수가 모두 0 이라 ZRANGEBYLEX 가 바이트 순서로 준다 — after 는 뺀다(exclusive)
        var values = await _redis.GetDatabase().SortedSetRangeByValueAsync(_online, after is null ? default : (RedisValue)after, default,
            after is null ? Exclude.None : Exclude.Start, Order.Ascending, 0, take + 1).ConfigureAwait(false);
        var ids = values.Select(v => v.ToString()).ToList();
        var next = ids.Count > take ? ids[take - 1] : null;
        if (next is not null) ids.RemoveAt(take);
        return new OnlineUsersPage(ids, next);
    }

    /// <summary>살아 있는 연결의 임대를 늘리고(빠진 연결은 다시 넣고), 임대가 끝난 연결을 지운다. 그래서 오프라인이 된 사용자 ID 를 돌려준다.</summary>
    public async Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<PresenceConnection> connections, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase();
        var keys = new[] { _online, _leases };
        foreach (var batch in connections.Chunk(RefreshBatch))
        {
            var args = new List<RedisValue>(4 + batch.Length * 2) { _prefix, _leaseMs, (long)Expiry.TotalSeconds, DateTime.UtcNow.Ticks };
            foreach (var c in batch)
            {
                args.Add(c.ConnectionId);
                args.Add(c.UserId);
            }

            await db.ScriptEvaluateAsync(RefreshSource, keys, args.ToArray()).ConfigureAwait(false);
        }

        var offline = new List<string>();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = (RedisResult[])(await db.ScriptEvaluateAsync(SweepSource, keys, [_prefix, SweepBatch]).ConfigureAwait(false))!;
            offline.AddRange(((RedisResult[])result[1]!).Select(v => v.ToString()));
            if ((long)result[0] < SweepBatch) return offline;
        }
    }

    private static int PresencePagingLimit(int take) => take is < 1 or > IPresenceTracker.MaxPageSize
        ? throw new ArgumentOutOfRangeException(nameof(take), take, $"take 는 1 ~ {IPresenceTracker.MaxPageSize}")
        : take;
}
