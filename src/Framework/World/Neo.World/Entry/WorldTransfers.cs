using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>출구에 들어간 플레이어를 다른 존으로 옮긴다 — 같은 서버면 메모리에서, 다른 서버면 저장 · 잠금을 넘기고 <c>Transfer</c> 로.</summary>
internal sealed class WorldTransfers
{
    private readonly Channel<(long SessionId, ZoneExit Exit, ushort Channel)> _queue = Channel.CreateUnbounded<(long, ZoneExit, ushort)>(new UnboundedChannelOptions { SingleReader = true });
    private readonly WorldEntryHost _host;
    private readonly WorldServerLease _lease;
    private readonly WorldInstanceKeeper _instances;
    private readonly WorldPlayers _registry;
    private readonly WorldZones _zones;
    private readonly WorldPlacement _placement;
    private readonly WorldEntryService _entry;
    private readonly IWorldSessionStore _sessions;
    private readonly WorldEntryOptions _options;
    private readonly ILogger _logger;

    public WorldTransfers(
        WorldEntryHost host, WorldServerLease lease, WorldInstanceKeeper instances, WorldPlayers players, WorldPlacement placement, WorldEntryService entry,
        IWorldSessionStore sessions, WorldEntryOptions options, ILogger logger)
    {
        _host = host;
        _lease = lease;
        _instances = instances;
        _registry = players;
        _zones = players.Zones;
        _placement = placement;
        _entry = entry;
        _sessions = sessions;
        _options = options;
        _logger = logger;
    }

    /// <summary>존 틱 스레드 — 넣기만 한다.</summary>
    /// <param name="sessionId">세션.</param>
    /// <param name="exit">출구 (대상 맵 · 도착 위치).</param>
    /// <param name="channel">0 이 아니면 그 채널로 (심리스 경계의 이웃).</param>
    public void Enqueue(long sessionId, ZoneExit exit, ushort channel = 0) => _queue.Writer.TryWrite((sessionId, exit, channel));

    /// <summary>더 받지 않는다. 시작한 이동은 <see cref="RunAsync"/> 가 마치고 끝난다.</summary>
    public void Stop() => _queue.Writer.TryComplete();

    /// <summary>
    /// 이동을 온 차례대로 시작하되 끝나기를 기다리지 않는다 (한 번에 <see cref="WorldEntryOptions.MaxConcurrentTransfers"/> 까지).
    /// 같은 사용자는 사용자 잠금이, 같은 인스턴스 주인은 <see cref="WorldInstanceKeeper.PlaceAsync"/> 의 잠금이 차례를 지킨다.
    /// </summary>
    public async Task RunAsync(CancellationToken stopping)
    {
        using var slots = new SemaphoreSlim(_options.MaxConcurrentTransfers);
        try
        {
            await foreach (var (sessionId, exit, channel) in _queue.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                await slots.WaitAsync(stopping).ConfigureAwait(false);
                _ = RunTransferAsync(slots, sessionId, exit, channel);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }

        // 시작한 이동은 마치고 끝낸다 — 서버를 멈출 때 저장 · 잠금 넘기기가 중간에 끊기지 않게
        for (var i = 0; i < _options.MaxConcurrentTransfers; i++)
        {
            await slots.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task RunTransferAsync(SemaphoreSlim slots, long sessionId, ZoneExit exit, ushort channel)
    {
        try
        {
            await TransferAsync(sessionId, exit, channel).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "존 이동 실패 (세션 {Session} → 맵 {Map})", sessionId, exit.TargetMapId);
        }
        finally
        {
            slots.Release();
        }
    }

    /// <summary>
    /// 출구에 들어간 플레이어를 옮긴다: 대상 맵을 배치해 같은 서버면 메모리 이동(존 퇴장 → 입장),
    /// 다른 서버면 티켓을 발급하고 세션 잠금을 그 서버로 넘긴 뒤 <c>Transfer</c> 를 보내고 끊는다 (클라이언트가 다시 붙는다).
    /// </summary>
    /// <param name="sessionId">세션.</param>
    /// <param name="exit">출구 (대상 맵 · 도착 위치).</param>
    /// <param name="channel">0 이 아니면 그 채널로 (심리스 경계의 이웃). 못 가면 제자리(맵 끝)로 되돌린다.</param>
    private async Task TransferAsync(long sessionId, ZoneExit exit, ushort channel = 0)
    {
        if (!_registry.BySession.TryGetValue(sessionId, out var player))
        {
            return;
        }

        var gate = _host.Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = player.Session;
            if (session.Id != sessionId || player.HandingOver || !_registry.ByUser.TryGetValue(player.UserId, out var current) || current != player)
            {
                return;
            }

            _host.CancelCrossing(player, tellClient: true);
            _host.Leaving(player); // 출구에 들어가면 (같은 서버 · 다른 서버 · 되돌려져도) 거래는 닫는다

            (ZoneId Zone, WorldServerInfo Server)? placed;
            string? owner = null;
            if (exit.Instance != ZoneInstanceMode.None)
            {
                byte rejected = 0;
                var instance = await _instances.PlaceAsync(player, exit, code => rejected = code).ConfigureAwait(false);
                if (instance is not { } chosen)
                {
                    // 입장 규칙에 걸렸다 — 출구 바로 바깥으로 되돌리고 알린다
                    var here = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                    var (backX, backZ) = here is { } h ? WorldInstanceKeeper.Outside(exit, h.X, h.Z) : (-1f, -1f);
                    _zones.TryJoin(session, player.Zone, here is null ? null : backX, here is null ? null : (float?)backZ);
                    _host.ZoneChanged(player);
                    _registry.Send(player, new PartyResult { Action = PartyActions.Instance, Code = rejected, Name = "" });
                    return;
                }

                placed = (chosen.Zone, chosen.Server);
                owner = chosen.Owner;
            }
            else if (channel != 0)
            {
                var neighbor = new ZoneId(exit.TargetMapId, channel);
                placed = await _placement.PlaceChannelAsync(neighbor, _registry.ServerId).ConfigureAwait(false) is { } host ? (neighbor, host) : null;
            }
            else
            {
                placed = await _placement.PlaceAsync(exit.TargetMapId).ConfigureAwait(false);
            }

            if (placed is not { } target)
            {
                // 갈 곳이 없다 — 지금 존의 입장 위치로 되돌린다
                _logger.LogWarning("존 이동: 맵 {Map} 을 띄울 서버가 없다 — {UserId} 를 제자리로", exit.TargetMapId, player.UserId);
                var stay = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                _zones.TryJoin(session, player.Zone, channel != 0 ? stay?.X : null, channel != 0 ? stay?.Z : null);
                _host.ZoneChanged(player);
                return;
            }

            if (target.Server.ServerId == _registry.ServerId)
            {
                await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
                if (!_zones.TryJoin(session, target.Zone, exit.TargetX, exit.TargetZ))
                {
                    _zones.TryJoin(session, player.Zone);
                    _host.ZoneChanged(player);
                    return;
                }

                player.Zone = target.Zone;
                _instances.Remember(target.Zone, owner);
                _host.ZoneChanged(player);
                var (savedMap, savedX, savedZ) = _instances.Persisted(target.Zone.MapId, exit.TargetX ?? -1, exit.TargetZ ?? -1);
                player.Character?.SetPosition(savedMap, savedX, savedZ);
                await _sessions.ReplaceAsync(player.Lease(_registry.ServerId), _registry.ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
                _lease.Nudge();
                _logger.LogInformation("존 이동 (같은 서버): {UserId} → {Zone}", player.UserId, target.Zone);
                return;
            }

            var grant = await _entry.IssueAsync(player.UserId, player.CharacterId, target.Zone, target.Server, exit.TargetX, exit.TargetZ, characterName: player.ChatName, instanceOwner: owner).ConfigureAwait(false);

            // 저장을 마친 뒤 잠금을 넘기고 Transfer 를 보낸다 — 대상 서버는 이 저장본을 읽는다
            _registry.ByUser.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
            _registry.BySession.TryRemove(sessionId, out _);
            var at = await _zones.LeaveAsync(sessionId).ConfigureAwait(false);
            await _host.SaveOnLeaveAsync(player, at, target.Zone.MapId, exit.TargetX, exit.TargetZ).ConfigureAwait(false);

            var handOver = new WorldSessionLease
            {
                UserId = player.UserId,
                ServerId = target.Server.ServerId,
                SessionId = "", // 그 서버의 첫 입장이 가져간다
                CharacterId = player.CharacterId,
                MapId = target.Zone.MapId,
                Channel = target.Zone.Channel,
                Instance = target.Zone.Instance,
            };
            await _sessions.ReplaceAsync(handOver, _registry.ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
            session.Send(new Transfer
            {
                Host = grant.Host,
                Port = (ushort)grant.Port,
                WsUrl = grant.WsUrl ?? "",
                Ticket = grant.Ticket,
                MapId = grant.MapId,
                Channel = grant.Channel,
                Instance = grant.Instance,
                Tls = grant.Tls,
            });
            session.Close(WorldDisconnectReason.Transferred);
            _lease.Nudge();
            _logger.LogInformation("존 이동 (다른 서버): {UserId} → {Zone} @ {Server}", player.UserId, target.Zone, target.Server.ServerId);
        }
        finally
        {
            gate.Release();
        }
    }
}
