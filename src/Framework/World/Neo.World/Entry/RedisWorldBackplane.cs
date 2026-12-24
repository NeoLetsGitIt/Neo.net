using System.Globalization;
using System.Text.Json;
using Neo.Infrastructure.Redis;
using StackExchange.Redis;

namespace Neo.World.Entry;

/// <summary>
/// 디렉터리 · 티켓 · 세션 잠금 · 서버 간 메시지를 Redis 에 (존 서버 여러 대 + 게이트웨이, §3). <c>AddNeoRedis</c> 의 연결을 쓴다.
/// 키 (접두사 <c>{Neo:Redis:InstanceName}world:</c>):
/// <list type="bullet">
/// <item><c>server:{id}</c> 서버 정보 JSON (PX 임대) + 집합 <c>servers</c></item>
/// <item><c>channels:{맵}</c> 해시 채널 → 서버 ID, <c>instance</c> 인스턴스 번호 INCR</item>
/// <item><c>ticket:{토큰}</c> 티켓 JSON (EX 수명, 소비는 GETDEL)</item>
/// <item><c>session:{userId}</c> 해시 server · session · json (PX 임대, 바꾸기 · 풀기는 Lua 로 쥔 쪽 확인)</item>
/// <item>pub/sub <c>bus:{서버 ID}</c> · <c>bus:all</c> · <c>border:{서버 ID}</c> (심리스 경계 묶음, 이진)</item>
/// </list>
/// </summary>
public sealed partial class RedisWorldBackplane : IWorldDirectory, IWorldTicketStore, IWorldSessionStore, IWorldBus, IWorldBorderBus, Neo.World.Party.IWorldPartyStore
{
    private const string AcquireScript = """
        if redis.call('EXISTS', KEYS[1]) == 1 then return redis.call('HGET', KEYS[1], 'json') end
        redis.call('HSET', KEYS[1], 'server', ARGV[1], 'session', ARGV[2], 'json', ARGV[3])
        redis.call('PEXPIRE', KEYS[1], ARGV[4])
        return false
        """;

    private const string ReplaceScript = """
        if redis.call('HGET', KEYS[1], 'server') == ARGV[1] and redis.call('HGET', KEYS[1], 'session') == ARGV[2] then
          redis.call('HSET', KEYS[1], 'server', ARGV[3], 'session', ARGV[4], 'json', ARGV[5])
          redis.call('PEXPIRE', KEYS[1], ARGV[6])
          return 1
        end
        return 0
        """;

    private const string RefreshScript = """
        if redis.call('HGET', KEYS[1], 'server') == ARGV[1] and redis.call('HGET', KEYS[1], 'session') == ARGV[2] then
          redis.call('PEXPIRE', KEYS[1], ARGV[3])
          return 1
        end
        return 0
        """;

    private const string ReleaseScript = """
        if redis.call('HGET', KEYS[1], 'server') == ARGV[1] and (ARGV[2] == '*' or redis.call('HGET', KEYS[1], 'session') == ARGV[2]) then
          redis.call('DEL', KEYS[1])
          return 1
        end
        return 0
        """;

    private const string ReleaseChannelScript = """
        if redis.call('HGET', KEYS[1], ARGV[1]) == ARGV[2] then return redis.call('HDEL', KEYS[1], ARGV[1]) end
        return 0
        """;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;

    public RedisWorldBackplane(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "world:";
    }

    private IDatabase Db => _redis.GetDatabase();

    private RedisKey Key(string name) => new(_prefix + name);

    private static string Ms(TimeSpan span) => ((long)Math.Max(1, span.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture);

    // ── 디렉터리 ───────────────────────────────────────────────

    public async Task RegisterAsync(WorldServerInfo server, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        var db = Db;
        await db.StringSetAsync(Key("server:" + server.ServerId), JsonSerializer.Serialize(server, Json), lease).ConfigureAwait(false);
        await db.SetAddAsync(Key("servers"), server.ServerId).ConfigureAwait(false);
    }

    public async Task RemoveAsync(string serverId, CancellationToken cancellationToken = default)
    {
        var db = Db;
        var raw = await db.StringGetAsync(Key("server:" + serverId)).ConfigureAwait(false);
        await db.KeyDeleteAsync(Key("server:" + serverId)).ConfigureAwait(false);
        await db.SetRemoveAsync(Key("servers"), serverId).ConfigureAwait(false);
        if (raw.HasValue && JsonSerializer.Deserialize<WorldServerInfo>(raw.ToString(), Json) is { } info)
        {
            foreach (var map in info.Maps)
            {
                foreach (var (channel, owner) in await GetChannelsAsync(map, cancellationToken).ConfigureAwait(false))
                {
                    if (owner == serverId)
                    {
                        await ReleaseChannelAsync(map, channel, serverId, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    public async Task<IReadOnlyList<WorldServerInfo>> GetServersAsync(CancellationToken cancellationToken = default)
    {
        var db = Db;
        var ids = (await db.SetMembersAsync(Key("servers")).ConfigureAwait(false)).Select(v => v.ToString()).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (ids.Length == 0)
        {
            return [];
        }

        var values = await db.StringGetAsync(ids.Select(id => Key("server:" + id)).ToArray()).ConfigureAwait(false);
        var servers = new List<WorldServerInfo>(ids.Length);
        for (var i = 0; i < ids.Length; i++)
        {
            if (values[i].HasValue && JsonSerializer.Deserialize<WorldServerInfo>(values[i].ToString(), Json) is { } info)
            {
                servers.Add(info);
            }
            else
            {
                await db.SetRemoveAsync(Key("servers"), ids[i]).ConfigureAwait(false); // 임대가 끝났다
            }
        }

        return servers;
    }

    public async Task<IReadOnlyDictionary<ushort, string>> GetChannelsAsync(ushort mapId, CancellationToken cancellationToken = default)
    {
        var entries = await Db.HashGetAllAsync(Key("channels:" + mapId.ToString(CultureInfo.InvariantCulture))).ConfigureAwait(false);
        return entries.ToDictionary(e => ushort.Parse(e.Name.ToString(), CultureInfo.InvariantCulture), e => e.Value.ToString());
    }

    public Task<bool> TryClaimChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default)
        => Db.HashSetAsync(Key("channels:" + mapId.ToString(CultureInfo.InvariantCulture)), channel.ToString(CultureInfo.InvariantCulture), serverId, When.NotExists);

    public Task ReleaseChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default)
        => Db.ScriptEvaluateAsync(ReleaseChannelScript, [Key("channels:" + mapId.ToString(CultureInfo.InvariantCulture))], [channel.ToString(CultureInfo.InvariantCulture), serverId]);

    public async Task<uint> NextInstanceAsync(CancellationToken cancellationToken = default)
        => (uint)await Db.StringIncrementAsync(Key("instance")).ConfigureAwait(false);

    // ── 티켓 ──────────────────────────────────────────────────

    public Task StoreAsync(string token, WorldTicket ticket, TimeSpan lifetime, CancellationToken cancellationToken = default)
        => Db.StringSetAsync(Key("ticket:" + token), JsonSerializer.Serialize(ticket, Json), lifetime);

    public async Task<WorldTicket?> ConsumeAsync(string token, CancellationToken cancellationToken = default)
    {
        var raw = await Db.StringGetDeleteAsync(Key("ticket:" + token)).ConfigureAwait(false);
        return raw.HasValue ? JsonSerializer.Deserialize<WorldTicket>(raw.ToString(), Json) : null;
    }

    // ── 세션 잠금 ─────────────────────────────────────────────

    private RedisKey SessionKey(string userId) => Key("session:" + userId);

    public async Task<WorldSessionLease?> TryAcquireAsync(WorldSessionLease lease, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var result = await Db.ScriptEvaluateAsync(AcquireScript, [SessionKey(lease.UserId)], [lease.ServerId, lease.SessionId, JsonSerializer.Serialize(lease, Json), Ms(ttl)]).ConfigureAwait(false);
        return result.IsNull ? null : JsonSerializer.Deserialize<WorldSessionLease>(result.ToString()!, Json);
    }

    public async Task<WorldSessionLease?> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        var raw = await Db.HashGetAsync(SessionKey(userId), "json").ConfigureAwait(false);
        return raw.HasValue ? JsonSerializer.Deserialize<WorldSessionLease>(raw.ToString(), Json) : null;
    }

    public async Task<bool> ReplaceAsync(WorldSessionLease lease, string expectedServerId, string expectedSessionId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var result = await Db.ScriptEvaluateAsync(ReplaceScript, [SessionKey(lease.UserId)],
            [expectedServerId, expectedSessionId, lease.ServerId, lease.SessionId, JsonSerializer.Serialize(lease, Json), Ms(ttl)]).ConfigureAwait(false);
        return (long)result == 1;
    }

    public async Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<WorldSessionLease> leases, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var db = Db;
        var ms = Ms(ttl);
        var results = await Task.WhenAll(leases.Select(async l =>
            (l.UserId, Kept: (long)await db.ScriptEvaluateAsync(RefreshScript, [SessionKey(l.UserId)], [l.ServerId, l.SessionId, ms]).ConfigureAwait(false) == 1))).ConfigureAwait(false);
        return results.Where(r => !r.Kept).Select(r => r.UserId).ToList();
    }

    public async Task<bool> ReleaseAsync(string userId, string serverId, string? sessionId, CancellationToken cancellationToken = default)
    {
        var result = await Db.ScriptEvaluateAsync(ReleaseScript, [SessionKey(userId)], [serverId, sessionId ?? "*"]).ConfigureAwait(false);
        return (long)result == 1;
    }

    // ── 메시지 ────────────────────────────────────────────────

    private RedisChannel Channel(string? serverId) => RedisChannel.Literal(_prefix + "bus:" + (serverId ?? "all"));

    public Task PublishAsync(string? serverId, WorldBusMessage message, CancellationToken cancellationToken = default)
        => _redis.GetSubscriber().PublishAsync(Channel(serverId), JsonSerializer.Serialize(message, Json));

    public async Task<IAsyncDisposable> SubscribeAsync(string serverId, Func<WorldBusMessage, Task> handler, CancellationToken cancellationToken = default)
    {
        // 채널마다 큐로 받아(보낸 차례가 지켜진다 — 콜백 구독은 아니다) 받은 함 하나에 넣고, 거기서 하나씩 처리한다
        var inbox = new WorldBusInbox(handler);
        void OnMessage(ChannelMessage received)
        {
            if (JsonSerializer.Deserialize<WorldBusMessage>(received.Message.ToString(), Json) is { } message)
            {
                inbox.Post(message);
            }
        }

        var subscriber = _redis.GetSubscriber();
        var own = await subscriber.SubscribeAsync(Channel(serverId)).ConfigureAwait(false);
        var all = await subscriber.SubscribeAsync(Channel(null)).ConfigureAwait(false);
        own.OnMessage(OnMessage);
        all.OnMessage(OnMessage);
        return new Subscription(own, all, inbox);
    }

    // ── 경계 묶음 ──

    private RedisChannel BorderChannel(string serverId) => RedisChannel.Literal(_prefix + "border:" + serverId);

    public Task PublishBorderAsync(string serverId, ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default)
        => _redis.GetSubscriber().PublishAsync(BorderChannel(serverId), packet);

    public async Task<IAsyncDisposable> SubscribeBorderAsync(string serverId, Action<ReadOnlyMemory<byte>> handler, CancellationToken cancellationToken = default)
    {
        // 큐로 받으면 보낸 차례가 지켜진다 (콜백 구독은 차례를 보장하지 않는다)
        var queue = await _redis.GetSubscriber().SubscribeAsync(BorderChannel(serverId)).ConfigureAwait(false);
        queue.OnMessage(message => handler((ReadOnlyMemory<byte>)message.Message));
        return new QueueUnsubscriber(queue);
    }

    private sealed class QueueUnsubscriber(ChannelMessageQueue queue) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await queue.UnsubscribeAsync().ConfigureAwait(false);
    }

    private sealed class Subscription(ChannelMessageQueue own, ChannelMessageQueue all, WorldBusInbox inbox) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await own.UnsubscribeAsync().ConfigureAwait(false);
            await all.UnsubscribeAsync().ConfigureAwait(false);
            await inbox.DisposeAsync().ConfigureAwait(false);
        }
    }
}
