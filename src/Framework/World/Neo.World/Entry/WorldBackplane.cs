using System.Collections.Concurrent;

namespace Neo.World.Entry;

/// <summary>
/// 월드 디렉터리 (§3 · §8.4): 어떤 존 서버가 살아 있는지(임대), 어느 채널이 어느 서버에 있는지.
/// 기본은 프로세스 메모리(<see cref="InMemoryWorldBackplane"/> — 서버 1대 · 개발 · 테스트), 여러 대는 Redis(<see cref="RedisWorldBackplane"/>).
/// </summary>
public interface IWorldDirectory
{
    /// <summary>서버 정보를 올리거나 고친다 (임대를 새로 건다).</summary>
    Task RegisterAsync(WorldServerInfo server, TimeSpan lease, CancellationToken cancellationToken = default);

    /// <summary>서버를 내린다 (정상 종료). 그 서버의 채널도 비운다.</summary>
    Task RemoveAsync(string serverId, CancellationToken cancellationToken = default);

    /// <summary>임대 안에 있는 서버들. 임대가 끝난 서버는 목록에서 지운다.</summary>
    Task<IReadOnlyList<WorldServerInfo>> GetServersAsync(CancellationToken cancellationToken = default);

    /// <summary>맵의 채널 → 서버 ID.</summary>
    Task<IReadOnlyDictionary<ushort, string>> GetChannelsAsync(ushort mapId, CancellationToken cancellationToken = default);

    /// <summary>비어 있는 채널 번호를 이 서버 것으로 잡는다 (이미 있으면 false).</summary>
    Task<bool> TryClaimChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default);

    /// <summary>채널을 비운다 (그 서버의 것일 때만).</summary>
    Task ReleaseChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default);

    /// <summary>새 인스턴스 번호 (1부터, 전체에서 유일).</summary>
    Task<uint> NextInstanceAsync(CancellationToken cancellationToken = default);
}

/// <summary>일회용 입장 티켓 저장소 (§6). 소비는 원자적 GETDEL — 같은 티켓으로 두 번 들어올 수 없다.</summary>
public interface IWorldTicketStore
{
    Task StoreAsync(string token, WorldTicket ticket, TimeSpan lifetime, CancellationToken cancellationToken = default);

    /// <summary>티켓을 꺼내며 지운다. 없거나 만료 · 이미 사용이면 null.</summary>
    Task<WorldTicket?> ConsumeAsync(string token, CancellationToken cancellationToken = default);
}

/// <summary>계정 단위 월드 세션 잠금 (§6). 모든 변경은 지금 쥔 쪽(서버 · 세션)을 확인하고 한다.</summary>
public interface IWorldSessionStore
{
    /// <summary>비어 있으면 잡고 null, 누가 쥐고 있으면 그 잠금을 돌려준다.</summary>
    Task<WorldSessionLease?> TryAcquireAsync(WorldSessionLease lease, TimeSpan ttl, CancellationToken cancellationToken = default);

    Task<WorldSessionLease?> GetAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>지금 <paramref name="expectedServerId"/> · <paramref name="expectedSessionId"/> 가 쥐고 있을 때만 바꾼다.</summary>
    Task<bool> ReplaceAsync(WorldSessionLease lease, string expectedServerId, string expectedSessionId, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>임대를 늘린다 (쥔 것만). 이미 다른 쪽이 가져간 사용자 ID 를 돌려준다.</summary>
    Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<WorldSessionLease> leases, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>푼다 — 이 서버가 쥐고 있고, <paramref name="sessionId"/> 가 null 이 아니면 그 세션일 때만.</summary>
    Task<bool> ReleaseAsync(string userId, string serverId, string? sessionId, CancellationToken cancellationToken = default);
}

/// <summary>존 서버끼리의 메시지 (Redis pub/sub). 서버 ID 로 보내거나 모두에게.</summary>
public interface IWorldBus
{
    /// <summary><paramref name="serverId"/> 가 null 이면 모든 존 서버에.</summary>
    Task PublishAsync(string? serverId, WorldBusMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// 이 서버 앞 · 모두 앞 메시지를 받는다. 처리기는 <b>온 차례대로 한 번에 하나씩</b> 불린다 — 앞의 것이 끝나야 다음이 오므로,
    /// 오래 걸리거나 다른 메시지를 기다리는 일은 처리기 안에서 기다리지 않고 따로 돌린다. 돌려준 것을 Dispose 하면 그만 받는다.
    /// </summary>
    Task<IAsyncDisposable> SubscribeAsync(string serverId, Func<WorldBusMessage, Task> handler, CancellationToken cancellationToken = default);
}

/// <summary>
/// 심리스 대륙의 경계 묶음 (§13): 이웃 존이 다른 서버에 있을 때 틱마다 보내는 이진 데이터. <see cref="IWorldBus"/> 와 달리 <b>보낸 차례대로</b> 받는다.
/// </summary>
public interface IWorldBorderBus
{
    /// <summary>한 서버에 보낸다. 끝나면 <paramref name="packet"/> 의 버퍼를 다시 쓴다 — 붙잡아 두지 않는다.</summary>
    Task PublishBorderAsync(string serverId, ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default);

    /// <summary>이 서버 앞 묶음을 받는다 (한 번에 하나씩, 차례대로). 처리기는 기다리지 않아야 한다.</summary>
    Task<IAsyncDisposable> SubscribeBorderAsync(string serverId, Action<ReadOnlyMemory<byte>> handler, CancellationToken cancellationToken = default);
}

/// <summary>
/// 디렉터리 · 티켓 · 세션 잠금 · 메시지를 프로세스 메모리에 (서버 1대 · 개발 · 테스트).
/// 같은 인스턴스를 여러 호스트에 넣으면 한 프로세스 안의 여러 "서버"가 공유한다 (테스트).
/// </summary>
public sealed partial class InMemoryWorldBackplane(TimeProvider? time = null) : IWorldDirectory, IWorldTicketStore, IWorldSessionStore, IWorldBus, IWorldBorderBus, Neo.World.Party.IWorldPartyStore
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private readonly Dictionary<string, (WorldServerInfo Server, DateTimeOffset Expires)> _servers = new();
    private readonly Dictionary<ushort, Dictionary<ushort, string>> _channels = new();
    private readonly Dictionary<string, (WorldTicket Ticket, DateTimeOffset Expires)> _tickets = new();
    private readonly Dictionary<string, (WorldSessionLease Lease, DateTimeOffset Expires)> _sessions = new();
    private readonly ConcurrentDictionary<Subscription, string> _subscribers = new();
    private uint _instance;

    private DateTimeOffset Now => _time.GetUtcNow();

    // ── 디렉터리 ───────────────────────────────────────────────

    public Task RegisterAsync(WorldServerInfo server, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _servers[server.ServerId] = (server, Now + lease);
        }

        return Task.CompletedTask;
    }

    public Task RemoveAsync(string serverId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _servers.Remove(serverId);
            foreach (var channels in _channels.Values)
            {
                foreach (var channel in channels.Where(c => c.Value == serverId).Select(c => c.Key).ToList())
                {
                    channels.Remove(channel);
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<WorldServerInfo>> GetServersAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var expired in _servers.Where(s => s.Value.Expires <= Now).Select(s => s.Key).ToList())
            {
                _servers.Remove(expired);
            }

            return Task.FromResult<IReadOnlyList<WorldServerInfo>>(_servers.Values.Select(s => s.Server).OrderBy(s => s.ServerId, StringComparer.Ordinal).ToList());
        }
    }

    public Task<IReadOnlyDictionary<ushort, string>> GetChannelsAsync(ushort mapId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyDictionary<ushort, string>>(_channels.TryGetValue(mapId, out var c) ? new Dictionary<ushort, string>(c) : new Dictionary<ushort, string>());
        }
    }

    public Task<bool> TryClaimChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_channels.TryGetValue(mapId, out var channels))
            {
                _channels[mapId] = channels = new Dictionary<ushort, string>();
            }

            return Task.FromResult(channels.TryAdd(channel, serverId));
        }
    }

    public Task ReleaseChannelAsync(ushort mapId, ushort channel, string serverId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_channels.TryGetValue(mapId, out var channels) && channels.TryGetValue(channel, out var owner) && owner == serverId)
            {
                channels.Remove(channel);
            }
        }

        return Task.CompletedTask;
    }

    public Task<uint> NextInstanceAsync(CancellationToken cancellationToken = default) => Task.FromResult(Interlocked.Increment(ref _instance));

    // ── 티켓 ──────────────────────────────────────────────────

    public Task StoreAsync(string token, WorldTicket ticket, TimeSpan lifetime, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _tickets[token] = (ticket, Now + lifetime);
        }

        return Task.CompletedTask;
    }

    public Task<WorldTicket?> ConsumeAsync(string token, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_tickets.Remove(token, out var entry) || entry.Expires <= Now)
            {
                return Task.FromResult<WorldTicket?>(null);
            }

            return Task.FromResult<WorldTicket?>(entry.Ticket);
        }
    }

    // ── 세션 잠금 ─────────────────────────────────────────────

    private WorldSessionLease? Current(string userId)
    {
        if (!_sessions.TryGetValue(userId, out var entry))
        {
            return null;
        }

        if (entry.Expires <= Now)
        {
            _sessions.Remove(userId);
            return null;
        }

        return entry.Lease;
    }

    public Task<WorldSessionLease?> TryAcquireAsync(WorldSessionLease lease, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (Current(lease.UserId) is { } holder)
            {
                return Task.FromResult<WorldSessionLease?>(holder);
            }

            _sessions[lease.UserId] = (lease, Now + ttl);
            return Task.FromResult<WorldSessionLease?>(null);
        }
    }

    public Task<WorldSessionLease?> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(Current(userId));
        }
    }

    public Task<bool> ReplaceAsync(WorldSessionLease lease, string expectedServerId, string expectedSessionId, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (Current(lease.UserId) is not { } holder || holder.ServerId != expectedServerId || holder.SessionId != expectedSessionId)
            {
                return Task.FromResult(false);
            }

            _sessions[lease.UserId] = (lease, Now + ttl);
            return Task.FromResult(true);
        }
    }

    public Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<WorldSessionLease> leases, TimeSpan ttl, CancellationToken cancellationToken = default)
    {
        var lost = new List<string>();
        lock (_gate)
        {
            foreach (var lease in leases)
            {
                if (Current(lease.UserId) is { } holder && holder.ServerId == lease.ServerId && holder.SessionId == lease.SessionId)
                {
                    _sessions[lease.UserId] = (holder, Now + ttl);
                }
                else
                {
                    lost.Add(lease.UserId);
                }
            }
        }

        return Task.FromResult<IReadOnlyList<string>>(lost);
    }

    public Task<bool> ReleaseAsync(string userId, string serverId, string? sessionId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (Current(userId) is not { } holder || holder.ServerId != serverId || (sessionId is not null && holder.SessionId != sessionId))
            {
                return Task.FromResult(false);
            }

            _sessions.Remove(userId);
            return Task.FromResult(true);
        }
    }

    // ── 메시지 ────────────────────────────────────────────────

    public Task PublishAsync(string? serverId, WorldBusMessage message, CancellationToken cancellationToken = default)
    {
        foreach (var (subscription, subscriber) in _subscribers)
        {
            if (serverId is null || serverId == subscriber)
            {
                // pub/sub 처럼 보낸 쪽을 막지 않는다
                subscription.Inbox.Post(message);
            }
        }

        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> SubscribeAsync(string serverId, Func<WorldBusMessage, Task> handler, CancellationToken cancellationToken = default)
    {
        var subscription = new Subscription(handler, this);
        _subscribers[subscription] = serverId;
        return Task.FromResult<IAsyncDisposable>(subscription);
    }

    // ── 경계 묶음 ──

    private readonly ConcurrentDictionary<string, (Action<ReadOnlyMemory<byte>> Handler, object Gate)> _borders = new();

    public Task PublishBorderAsync(string serverId, ReadOnlyMemory<byte> packet, CancellationToken cancellationToken = default)
    {
        if (_borders.TryGetValue(serverId, out var target))
        {
            lock (target.Gate)
            {
                target.Handler(packet);
            }
        }

        return Task.CompletedTask;
    }

    public Task<IAsyncDisposable> SubscribeBorderAsync(string serverId, Action<ReadOnlyMemory<byte>> handler, CancellationToken cancellationToken = default)
    {
        _borders[serverId] = (handler, new object());
        return Task.FromResult<IAsyncDisposable>(new BorderSubscription(() => _borders.TryRemove(serverId, out _)));
    }

    private sealed class BorderSubscription(Action dispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Subscription(Func<WorldBusMessage, Task> handler, InMemoryWorldBackplane owner) : IAsyncDisposable
    {
        public WorldBusInbox Inbox { get; } = new(handler);

        public ValueTask DisposeAsync()
        {
            owner._subscribers.TryRemove(this, out _);
            return Inbox.DisposeAsync();
        }
    }
}
