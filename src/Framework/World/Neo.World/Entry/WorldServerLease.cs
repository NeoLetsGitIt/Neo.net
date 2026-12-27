using Microsoft.Extensions.Logging;
using Neo.World.Characters;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 이 서버가 살아 있음을 알리는 주기 작업: 디렉터리 등록 · 세션 잠금 임대 갱신, 그 간격에 맞춘 주기 저장과 유예가 끝난 플레이어 찾기.
/// 플레이어를 내보내는 일은 하지 않고 알리기만 한다 (<see cref="WorldEntryHost"/> 가 사용자 잠금 안에서 한다).
/// </summary>
internal sealed class WorldServerLease
{
    private readonly SemaphoreSlim _nudge = new(0, 1);
    private readonly WorldOptions _world;
    private readonly WorldEntryOptions _options;
    private readonly WorldPlayers _players;
    private readonly WorldZones _zones;
    private readonly WorldInstanceKeeper _instances;
    private readonly IWorldDirectory _directory;
    private readonly IWorldSessionStore _sessions;
    private readonly WorldPersistence? _persistence;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Func<DateTimeOffset, Task> _housekeep;
    private readonly Action<WorldPlayer> _expired;
    private readonly Func<WorldPlayer, Task> _lost;

    /// <param name="world">월드 설정.</param>
    /// <param name="players">이 서버의 플레이어.</param>
    /// <param name="instances">저장할 위치 (인스턴스 밖).</param>
    /// <param name="directory">디렉터리.</param>
    /// <param name="sessions">세션 잠금.</param>
    /// <param name="persistence">저장 (껐으면 null).</param>
    /// <param name="time">시계.</param>
    /// <param name="logger">기록.</param>
    /// <param name="housekeep">간격마다 함께 할 일.</param>
    /// <param name="expired">재접속 유예가 끝난 플레이어 — 기다리지 않는다.</param>
    /// <param name="lost">다른 곳이 잠금을 가져간 플레이어.</param>
    public WorldServerLease(
        WorldOptions world, WorldPlayers players, WorldInstanceKeeper instances, IWorldDirectory directory, IWorldSessionStore sessions, WorldPersistence? persistence,
        TimeProvider time, ILogger logger, Func<DateTimeOffset, Task> housekeep, Action<WorldPlayer> expired, Func<WorldPlayer, Task> lost)
    {
        _world = world;
        _options = world.Entry;
        _players = players;
        _zones = players.Zones;
        _instances = instances;
        _directory = directory;
        _sessions = sessions;
        _persistence = persistence;
        _time = time;
        _logger = logger;
        _housekeep = housekeep;
        _expired = expired;
        _lost = lost;
    }

    /// <summary>인원이 바뀌었다 — 다음 간격을 기다리지 않고 디렉터리를 갱신한다.</summary>
    public void Nudge()
    {
        if (_nudge.CurrentCount == 0)
        {
            try
            {
                _nudge.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public WorldServerInfo Info()
    {
        var host = !string.IsNullOrWhiteSpace(_options.PublicHost) ? _options.PublicHost
            : _world.TcpAddress is "0.0.0.0" or "::" ? Environment.MachineName : _world.TcpAddress;
        return new WorldServerInfo
        {
            ServerId = _players.ServerId,
            Host = host,
            TcpPort = _options.PublicTcpPort > 0 ? _options.PublicTcpPort : _world.TcpPort,
            TcpTls = _world.TcpUsesTls,
            WebSocketUrl = string.IsNullOrWhiteSpace(_options.PublicWebSocketUrl) ? null : _options.PublicWebSocketUrl,
            Maps = _zones.Maps,
            Sessions = _players.ByUser.Count,
            TickHeadroom = _zones.TickHeadroom,
            Zones = _players.ByUser.Values.GroupBy(p => p.Zone).ToDictionary(g => g.Key.ToString(), g => g.Count()),
        };
    }

    public Task RegisterAsync(CancellationToken cancellationToken) => _directory.RegisterAsync(Info(), _options.ServerLease, cancellationToken);

    public async Task RunAsync(CancellationToken stopping)
    {
        var lastRefresh = _time.GetUtcNow();
        var lastSave = lastRefresh;
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await _nudge.WaitAsync(_options.RefreshInterval, stopping).ConfigureAwait(false);
                await RegisterAsync(stopping).ConfigureAwait(false);

                var now = _time.GetUtcNow();
                await _housekeep(now).ConfigureAwait(false);
                if (_persistence is not null && now - lastSave >= _persistence.Options.SaveInterval)
                {
                    lastSave = now;
                    await SaveDirtyAsync().ConfigureAwait(false);
                }

                // 유예가 끝난 플레이어는 뒤에서 한꺼번에 내보낸다 — 퇴장 저장(DB)을 하나씩 기다리면 많이 몰릴 때(서버 재시작 · 봇 종료)
                // 이 루프가 몇 분씩 멈춰 디렉터리 · 세션 임대가 끝난다 (새 입장 no_server, 남은 세션은 임대를 잃고 kick)
                foreach (var expired in _players.ByUser.Values.Where(p => p.DetachedUntil is { } until && until <= now).ToList())
                {
                    _expired(expired);
                }

                if (now - lastRefresh >= _options.RefreshInterval / 2)
                {
                    lastRefresh = now;
                    var leases = _players.ByUser.Values.Select(p => p.Lease(_players.ServerId)).ToList();
                    if (leases.Count > 0)
                    {
                        foreach (var lost in await _sessions.RefreshAsync(leases, _options.SessionLease, stopping).ConfigureAwait(false))
                        {
                            // 다른 곳이 잠금을 가져갔다 (임대가 끝났던 경우) — 이 서버의 세션은 내보낸다
                            if (_players.ByUser.TryGetValue(lost, out var player))
                            {
                                await _lost(player).ConfigureAwait(false);
                            }
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "존 서버 {Server} 디렉터리 · 임대 갱신 실패 — 다음 간격에 다시", _players.ServerId);
            }
        }
    }

    /// <summary>
    /// 주기 저장: 존 틱에서 위치를 읽어 적고, 바뀐 캐릭터만 저장 대기열에 (쓰기는 저장 작업자가 — 틱 밖에서).
    /// 위치는 모든 플레이어에게 한꺼번에 묻는다 (존마다 다음 틱 한 번에 답한다 — 하나씩 기다리면 1,000명에 틱 1,000번, 그동안 디렉터리 · 임대 갱신이 밀려 임대가 끝난다).
    /// 답이 늦은 플레이어는 마지막으로 아는 위치로 저장한다 (예외로 갱신 루프를 끊지 않는다).
    /// </summary>
    private async Task SaveDirtyAsync()
    {
        var players = _players.ByUser.Values.Where(p => p.Character is not null).ToList();
        var positions = players.Select(p => _players.PositionAsync(p)).ToList();
        var results = await Task.WhenAll(positions).ConfigureAwait(false);
        var skipped = 0;
        for (var i = 0; i < players.Count; i++)
        {
            var character = players[i].Character!;
            // 위치를 묻는 동안 퇴장 · 존 이동한 캐릭터는 닫혀 있다 — 건너뛴다
            if (results[i] is { } at)
            {
                var (savedMap, savedX, savedZ) = _instances.Persisted(at.Zone.MapId, at.X, at.Z);
                if (!character.TrySetPosition(savedMap, savedX, savedZ))
                {
                    continue;
                }
            }

            if (!_persistence!.SaveInBackground(character))
            {
                skipped++;
            }
        }

        if (skipped > 0)
        {
            _persistence!.LogSkipped(skipped, players.Count);
        }
    }
}
