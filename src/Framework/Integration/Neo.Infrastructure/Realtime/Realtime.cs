using Microsoft.Extensions.Logging;

namespace Neo.Infrastructure.Realtime;

/// <summary>
/// 연결된 클라이언트(게임·앱·웹)에 실시간 메시지를 보낸다. 애플리케이션 계층은 이 추상화만 쓰고 SignalR 을 직접 참조하지 않는다.
/// 기본 구현은 아무것도 보내지 않는 <see cref="NullRealtimeNotifier"/> (로그만), Neo.Realtime 의 AddNeoRealtime&lt;THub&gt; 가 SignalR 로 교체한다.
/// method 는 클라이언트가 구독하는 이름 (예: "heroes.registered") — 서비스 간 계약처럼 상수로 고정한다.
/// </summary>
public interface IRealtimeNotifier
{
    /// <summary>한 사용자의 모든 연결(여러 기기)에 보낸다.</summary>
    Task SendToUserAsync(string userId, string method, object? payload, CancellationToken cancellationToken = default);

    /// <summary>그룹(방·채널·매치)에 보낸다. 그룹 가입은 허브에서 한다.</summary>
    Task SendToGroupAsync(string group, string method, object? payload, CancellationToken cancellationToken = default);

    /// <summary>연결된 모든 클라이언트에 보낸다.</summary>
    Task BroadcastAsync(string method, object? payload, CancellationToken cancellationToken = default);
}

/// <summary>실시간 통신을 붙이지 않은 서비스의 기본값 — 보내지 않고 디버그 로그만 남긴다.</summary>
public sealed class NullRealtimeNotifier : IRealtimeNotifier
{
    private readonly ILogger<NullRealtimeNotifier> _logger;

    public NullRealtimeNotifier(ILogger<NullRealtimeNotifier> logger) => _logger = logger;

    public Task SendToUserAsync(string userId, string method, object? payload, CancellationToken cancellationToken = default)
        => Log("user:" + userId, method);

    public Task SendToGroupAsync(string group, string method, object? payload, CancellationToken cancellationToken = default)
        => Log("group:" + group, method);

    public Task BroadcastAsync(string method, object? payload, CancellationToken cancellationToken = default)
        => Log("all", method);

    private Task Log(string target, string method)
    {
        _logger.LogDebug("실시간 알림 생략 (AddNeoRealtime 없음): {Target} {Method}", target, method);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 사용자의 실시간 연결을 서버 쪽에서 끊는다 (제재 · 강제 로그아웃). 기본 구현은 아무것도 하지 않고(<see cref="NullRealtimeConnectionManager"/>),
/// Neo.Realtime 의 AddNeoRealtime&lt;THub&gt; 가 SignalR 구현으로 교체한다 — 연결에 neo.kicked(reason) 를 보낸 뒤 이 서버의 연결은 끊고,
/// 다른 서버의 연결은 메시지를 받은 클라이언트 SDK 가 스스로 끊는다.
/// </summary>
public interface IRealtimeConnectionManager
{
    /// <summary>사용자의 모든 연결을 끊는다. reason 은 클라이언트에 그대로 간다 (예: "sanctioned").</summary>
    Task DisconnectUserAsync(string userId, string reason, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IRealtimeConnectionManager"/> 와 같은 계약의 다른 연결 (예: 존 서버의 월드 세션 — Neo.World).
/// 여러 개를 함께 등록하고(TryAddEnumerable), 사용자를 끊는 쪽(제재)이 실시간 연결과 함께 모두 부른다.
/// </summary>
public interface IAdditionalConnectionManager : IRealtimeConnectionManager
{
}

/// <summary>실시간 통신을 붙이지 않은 서비스의 기본값 — 끊을 연결이 없다.</summary>
public sealed class NullRealtimeConnectionManager : IRealtimeConnectionManager
{
    public Task DisconnectUserAsync(string userId, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>접속자 목록 한 쪽: 사용자 ID 순서(서수 비교), 다음 쪽은 <see cref="Next"/> 를 after 로 (없으면 끝).</summary>
public sealed record OnlineUsersPage(IReadOnlyList<string> UserIds, string? Next);

/// <summary>
/// 누가 접속해 있는지 (프레즌스). 한 사용자가 여러 기기로 접속할 수 있어 연결 ID 목록으로 관리한다.
/// 기본은 프로세스 메모리 (<see cref="InMemoryPresenceTracker"/> — 서버 1대), AddNeoRedis 가 Redis 구현으로 교체한다 (여러 대).
/// </summary>
public interface IPresenceTracker
{
    /// <summary>한 번에 돌려주는 접속자 수의 상한 (<see cref="GetOnlineUsersAsync"/> 의 take).</summary>
    const int MaxPageSize = 500;

    /// <summary>연결을 기록한다. 이 연결로 사용자가 처음 온라인이 됐으면 true.</summary>
    Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default);

    /// <summary>연결을 지운다. 마지막 연결이 끊겨 오프라인이 됐으면 true.</summary>
    Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default);

    Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>사용자의 현재 연결 ID (접속 순서 — 먼저 접속한 것이 앞).</summary>
    Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// 이 연결을 기록하고 같은 사용자의 다른 연결을 모두 지운 뒤, 지운 연결 ID 를 돌려준다 (중복 접속 정책 KickPrevious).
    /// 한 번에(원자적으로) 해야 거의 동시에 들어온 연결들이 서로를 지우지 않고 마지막 하나가 남는다 — 내장 구현은 그렇게 재정의한다.
    /// 이 기본 구현은 원자적이지 않다 (직접 만든 추적기가 그대로 컴파일되도록 둔 것).
    /// </summary>
    async Task<IReadOnlyList<string>> ReplaceConnectionsAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        await ConnectedAsync(userId, connectionId, cancellationToken).ConfigureAwait(false);
        var others = (await GetConnectionsAsync(userId, cancellationToken).ConfigureAwait(false)).Where(c => c != connectionId).ToArray();
        foreach (var id in others) await DisconnectedAsync(userId, id, cancellationToken).ConfigureAwait(false);
        return others;
    }

    /// <summary>
    /// 접속 중인 사용자 수 (연결 수가 아니라 사람 수). 내장 구현(메모리 · Redis)은 지원하고,
    /// 이 기본 구현은 <see cref="NotSupportedException"/> (직접 만든 추적기가 그대로 컴파일되도록 둔 것).
    /// </summary>
    Task<long> CountOnlineAsync(CancellationToken cancellationToken = default)
        => throw new NotSupportedException(GetType().Name + " 는 접속자 수를 지원하지 않습니다 (CountOnlineAsync 를 구현하세요).");

    /// <summary>
    /// 접속 중인 사용자 ID 한 쪽 — 사용자 ID 순서, after 보다 뒤의 것을 take 개까지 (1 ~ <see cref="MaxPageSize"/>).
    /// 이 기본 구현은 <see cref="NotSupportedException"/>.
    /// </summary>
    Task<OnlineUsersPage> GetOnlineUsersAsync(string? after = null, int take = 100, CancellationToken cancellationToken = default)
        => throw new NotSupportedException(GetType().Name + " 는 접속자 목록을 지원하지 않습니다 (GetOnlineUsersAsync 를 구현하세요).");

    /// <summary>
    /// 이 서버에 살아 있는 연결을 알린다 (서버마다 주기적으로 — Neo.Realtime 이 부른다). 서버가 죽어 남은 연결은 알림이 끊겨 정리되고,
    /// 그렇게 마지막 연결이 정리돼 오프라인이 된 사용자 ID 를 돌려준다. 프로세스 메모리 구현은 남는 연결이 없어 할 일이 없다 (기본 구현).
    /// </summary>
    Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<PresenceConnection> connections, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
}

/// <summary>살아 있는 연결 하나 (<see cref="IPresenceTracker.RefreshAsync"/>).</summary>
public readonly record struct PresenceConnection(string UserId, string ConnectionId);

internal static class PresencePaging
{
    public static int Take(int take) => take is < 1 or > IPresenceTracker.MaxPageSize
        ? throw new ArgumentOutOfRangeException(nameof(take), take, $"take 는 1 ~ {IPresenceTracker.MaxPageSize}")
        : take;
}

/// <summary>프로세스 메모리 프레즌스. 서버가 여러 대면 서로의 연결을 모르므로 Redis 구현을 쓴다.</summary>
public sealed class InMemoryPresenceTracker : IPresenceTracker
{
    private readonly SortedDictionary<string, List<string>> _connections = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var list)) _connections[userId] = list = new List<string>();
            if (list.Contains(connectionId)) return Task.FromResult(false);
            list.Add(connectionId);
            return Task.FromResult(list.Count == 1);
        }
    }

    public Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var list) || !list.Remove(connectionId)) return Task.FromResult(false);
            if (list.Count > 0) return Task.FromResult(false);
            _connections.Remove(userId);
            return Task.FromResult(true);
        }
    }

    public Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(_connections.ContainsKey(userId));
    }

    public Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<string>>(_connections.TryGetValue(userId, out var list) ? list.ToArray() : Array.Empty<string>());
        }
    }

    public Task<IReadOnlyList<string>> ReplaceConnectionsAsync(string userId, string connectionId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var others = _connections.TryGetValue(userId, out var list) ? list.Where(c => c != connectionId).ToArray() : Array.Empty<string>();
            _connections[userId] = [connectionId];
            return Task.FromResult<IReadOnlyList<string>>(others);
        }
    }

    public Task<long> CountOnlineAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult((long)_connections.Count);
    }

    public Task<OnlineUsersPage> GetOnlineUsersAsync(string? after = null, int take = 100, CancellationToken cancellationToken = default)
    {
        take = PresencePaging.Take(take);
        lock (_gate)
        {
            var page = _connections.Keys.Where(u => after is null || string.CompareOrdinal(u, after) > 0).Take(take + 1).ToList();
            var next = page.Count > take ? page[take - 1] : null;
            if (next is not null) page.RemoveAt(take);
            return Task.FromResult(new OnlineUsersPage(page, next));
        }
    }
}
