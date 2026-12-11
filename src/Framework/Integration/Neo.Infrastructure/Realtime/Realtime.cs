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
/// 누가 접속해 있는지 (프레즌스). 한 사용자가 여러 기기로 접속할 수 있어 연결 ID 목록으로 관리한다.
/// 기본은 프로세스 메모리 (<see cref="InMemoryPresenceTracker"/> — 서버 1대), AddNeoRedis 가 Redis 구현으로 교체한다 (여러 대).
/// </summary>
public interface IPresenceTracker
{
    /// <summary>연결을 기록한다. 이 연결로 사용자가 처음 온라인이 됐으면 true.</summary>
    Task<bool> ConnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default);

    /// <summary>연결을 지운다. 마지막 연결이 끊겨 오프라인이 됐으면 true.</summary>
    Task<bool> DisconnectedAsync(string userId, string connectionId, CancellationToken cancellationToken = default);

    Task<bool> IsOnlineAsync(string userId, CancellationToken cancellationToken = default);

    /// <summary>사용자의 현재 연결 ID (접속 순서 — 먼저 접속한 것이 앞).</summary>
    Task<IReadOnlyList<string>> GetConnectionsAsync(string userId, CancellationToken cancellationToken = default);
}

/// <summary>프로세스 메모리 프레즌스. 서버가 여러 대면 서로의 연결을 모르므로 Redis 구현을 쓴다.</summary>
public sealed class InMemoryPresenceTracker : IPresenceTracker
{
    private readonly Dictionary<string, List<string>> _connections = new(StringComparer.Ordinal);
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
}
