using Microsoft.Extensions.Logging;

namespace Neo.World.Entry;

/// <summary>
/// 사용자들이 있는 존 서버에만 서버 간 메시지를 보낸다 (파티 · 길드 소식, 게임의 기능): 세션 잠금(<see cref="IWorldSessionStore"/>)에서 어느 서버에 있는지 본다.
/// <list type="bullet">
/// <item>같은 묶음(<c>order</c> — 파티 · 길드 ID)의 메시지는 부른 차례대로 보낸다 — 찾는 동안 뒤의 것이 앞지르지 않는다</item>
/// <item>사용자가 <see cref="LocateLimit"/> 명을 넘으면(큰 길드) 하나씩 찾는 것이 더 비싸다 — 모든 서버에 한 번 보낸다. 찾지 못했을 때(저장소 오류)도 그렇다</item>
/// <item>저장소(파티 · 길드)에 쓴 <b>뒤에</b> 부른다: 찾은 다음에 옮겨 간 사용자는 그 서버에 들어가며 저장소에서 새 상태를 읽는다</item>
/// </list>
/// </summary>
public sealed class WorldUserRouter
{
    private readonly IWorldBus _bus;
    private readonly IWorldSessionStore _sessions;
    private readonly string _serverId;
    private readonly ILogger _logger;

    public WorldUserRouter(IWorldBus bus, IWorldSessionStore sessions, WorldPlayers players, ILogger<WorldUserRouter> logger)
        : this(bus, sessions, players.ServerId, logger)
    {
    }

    internal WorldUserRouter(IWorldBus bus, IWorldSessionStore sessions, string serverId, ILogger logger)
        => (_bus, _sessions, _serverId, _logger) = (bus, sessions, serverId, logger);

    internal const int LocateLimit = 32;

    private readonly Lane[] _lanes = Enumerable.Range(0, 32).Select(_ => new Lane()).ToArray();

    /// <summary>이 사용자가 있는 다른 서버 (접속하지 않았거나 이 서버면 null).</summary>
    public async Task<string?> LocateAsync(string userId)
        => await _sessions.GetAsync(userId).ConfigureAwait(false) is { ServerId.Length: > 0 } lease && lease.ServerId != _serverId ? lease.ServerId : null;

    /// <summary>이 사용자들이 있는 다른 서버마다 한 번씩. 보내기 실패는 기록만 한다 (던지지 않는다).</summary>
    public Task SendAsync(string order, IReadOnlyCollection<string> users, WorldBusMessage message)
    {
        if (users.Count == 0)
        {
            return Task.CompletedTask;
        }

        var lane = _lanes[(StringComparer.Ordinal.GetHashCode(order) & int.MaxValue) % _lanes.Length];
        lock (lane)
        {
            return lane.Tail = SendAfterAsync(lane.Tail, users, message);
        }
    }

    private async Task SendAfterAsync(Task previous, IReadOnlyCollection<string> users, WorldBusMessage message)
    {
        await previous.ConfigureAwait(false); // 언제나 성공으로 끝난다
        try
        {
            if (users.Count > LocateLimit || await LocateAllAsync(users).ConfigureAwait(false) is not { } servers)
            {
                await _bus.PublishAsync(null, message).ConfigureAwait(false);
                return;
            }

            foreach (var server in servers)
            {
                await _bus.PublishAsync(server, message).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "다른 서버에 알리지 못했다: {Kind}", message.Kind);
        }
    }

    private async Task<HashSet<string>?> LocateAllAsync(IReadOnlyCollection<string> users)
    {
        try
        {
            var found = await Task.WhenAll(users.Select(LocateAsync)).ConfigureAwait(false);
            return found.OfType<string>().ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "사용자가 있는 서버를 찾지 못했다 — 모든 서버에 보낸다");
            return null;
        }
    }

    private sealed class Lane
    {
        public Task Tail { get; set; } = Task.CompletedTask;
    }
}
