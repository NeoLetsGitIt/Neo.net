using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 심리스 대륙 (§13): 이웃 존을 어느 서버가 띄울지 디렉터리에서 정해 잇고, 걸어서 넘어간 플레이어의 존 기록(세션 잠금 · 디렉터리 인원)을 맞춘다.
/// </summary>
public sealed partial class WorldEntryHost
{
    private readonly Channel<ZoneId> _neighbors = Channel.CreateUnbounded<ZoneId>(new UnboundedChannelOptions { SingleReader = true });
    private IReadOnlyDictionary<ushort, ContinentPlace> _places = new Dictionary<ushort, ContinentPlace>();
    private readonly IWorldBorderBus? _borderBus;
    private readonly ConcurrentDictionary<string, BorderSender> _senders = new();
    private readonly ConcurrentDictionary<string, Parked> _parked = new();
    private readonly ConcurrentDictionary<long, Parked> _parkedBySession = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<byte>> _handOffs = new();
    private Task? _borderLoop;
    private IAsyncDisposable? _borderSubscription;

    /// <summary>다른 서버의 이웃 존으로 걸어서 넘어갈 준비 (지금 있는 서버 쪽).</summary>
    private sealed class Crossing(string id, ZoneId target, string serverId)
    {
        public string Id { get; } = id;

        public ZoneId Target { get; } = target;

        public string ServerId { get; } = serverId;
    }

    /// <summary>미리 붙어 기다리는 연결 (넘어갈 서버 쪽).</summary>
    private sealed record Parked(string Id, IWorldSession Session, WorldTicket Ticket);

    private void InitializeBorders()
    {
        _places = ContinentPlace.Build(_world);
        if (_places.Count == 0)
        {
            return;
        }

        _zones.NeighborsNeeded = (zone, _) => _neighbors.Writer.TryWrite(zone.Id);
        _zones.BorderApproached = OnBorderApproached;
        _zones.BorderLeft = OnBorderLeft;
        _zones.BorderCrossed = OnBorderCrossed;
        _zones.BorderTransfer = (zone, sessionId, map, x, z) =>
        {
            var place = _places[map];
            _transfers.Writer.TryWrite((sessionId, new ZoneExit { TargetMapId = map, TargetX = x - place.OriginX, TargetZ = z - place.OriginZ }, zone.Id.Channel));
        };
        _zones.SessionCrossed += (sessionId, zone) =>
        {
            if (_bySession.TryGetValue(sessionId, out var player))
            {
                _ = CrossedAsync(player); // 존 틱 스레드 — 넘기기만 한다
            }
        };
    }

    /// <summary>같은 서버의 이웃 존으로 걸어서 넘어갔다: 세션 잠금 · 디렉터리에 새 존을 적는다.</summary>
    private async Task CrossedAsync(WorldPlayer player)
    {
        await Task.Yield();
        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            // 연달아 넘어갔을 수 있다 — 지금 있는 존으로
            if (!_players.TryGetValue(player.UserId, out var current) || current != player || _zones.ZoneOf(player.Session.Id) is not { } zone || zone.Id == player.Zone)
            {
                return;
            }

            player.Zone = zone.Id;
            await _sessions.ReplaceAsync(player.Lease(ServerId), ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
            Nudge();
            _logger.LogDebug("존 경계 넘기: {UserId} → {Zone}", player.UserId, zone.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "존 경계를 넘은 기록을 남기지 못했다: {UserId}", player.UserId);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task BorderLoopAsync(CancellationToken stopping)
    {
        try
        {
            await foreach (var id in _neighbors.Reader.ReadAllAsync(stopping).ConfigureAwait(false))
            {
                try
                {
                    await ConnectNeighborsAsync(id, stopping).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "존 {Zone} 의 이웃을 잇지 못했다 — 다음 간격에 다시", id);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    /// <summary>아직 이어지지 않은 이웃을 잇는다: 이 서버의 것이면 띄우고(뜨면서 이어진다), 다른 서버의 것이면 백플레인으로.</summary>
    private async Task ConnectNeighborsAsync(ZoneId id, CancellationToken stopping)
    {
        if (!_zones.TryGet(id, out var zone) || zone!.Place is not { } place)
        {
            return;
        }

        foreach (var neighbor in place.Neighbors)
        {
            var border = zone.BorderOf(neighbor.MapId)!;
            if (!NeedsPeer(border))
            {
                continue;
            }

            var target = id with { MapId = neighbor.MapId };
            if (await _placement.PlaceChannelAsync(target, ServerId, stopping).ConfigureAwait(false) is not { } server)
            {
                continue;
            }

            if (server.ServerId == ServerId)
            {
                if (_zones.GetOrCreate(target) is { } local && border.Peer?.Local is null)
                {
                    Zone.Link(zone, local); // 다른 서버가 맡던 이웃을 이 서버가 이어받았다
                }

                continue;
            }

            if (_borderBus is null)
            {
                continue; // 이진 채널이 없는 백플레인 — 경계는 벽
            }

            if (border.Peer is not RemoteBorderPeer peer || peer.ServerId != server.ServerId)
            {
                var sender = _senders.GetOrAdd(server.ServerId, id => new BorderSender(packet => _borderBus.PublishBorderAsync(id, packet)));
                border.Peer = new RemoteBorderPeer(ServerId, server.ServerId, zone.Id, neighbor.MapId, (uint)zone.Definition.TickRate, sender.TrySend);
                _logger.LogInformation("존 {Zone} 의 이웃 {Neighbor} 은 서버 {Server} 에 — 백플레인으로 잇는다", zone.Id, target, server.ServerId);
            }

            await _bus.PublishAsync(server.ServerId, new WorldBusMessage { Kind = WorldBusMessageKind.BorderOpen, ReplyTo = ServerId, Payload = JsonSerializer.Serialize(target) }, stopping).ConfigureAwait(false);
        }
    }

    /// <summary>이을 것이 없거나, 다른 서버의 이웃에게서 프레임이 오지 않는다 (아직 안 떴거나 죽었다).</summary>
    private static bool NeedsPeer(ZoneBorder border) => border.Peer is null || (border.Peer is RemoteBorderPeer && !Volatile.Read(ref border.Live));

    /// <summary>이어지지 않은 경계를 다시 (이웃 맵을 띄울 서버가 나중에 떴을 때).</summary>
    private void RetryNeighbors()
    {
        if (_places.Count == 0)
        {
            return;
        }

        foreach (var zone in _zones.Zones)
        {
            if (zone.Place?.Neighbors.Any(n => NeedsPeer(zone.BorderOf(n.MapId)!)) == true)
            {
                _neighbors.Writer.TryWrite(zone.Id);
            }
        }
    }

    private async Task SubscribeBordersAsync(CancellationToken cancellationToken)
    {
        if (_places.Count == 0 || _borderBus is null)
        {
            return;
        }

        _borderSubscription = await _borderBus.SubscribeBorderAsync(ServerId, packet =>
        {
            try
            {
                BorderPacket.Receive(packet.Span, id => _zones.TryGet(id, out var zone) ? zone : null);
            }
            catch (WorldProtocolException ex)
            {
                _logger.LogWarning(ex, "이웃 서버의 경계 묶음을 읽지 못했다");
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task StopBordersAsync()
    {
        foreach (var sender in _senders.Values)
        {
            sender.Stop();
        }

        if (Interlocked.Exchange(ref _borderSubscription, null) is { } subscription)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }
    }

    // ── 다른 서버로 걸어서 넘기 (§13) ──
    //
    // 다가가면: 티켓 → BorderPrepare → 클라이언트가 대상 서버에 두 번째 연결로 Enter → 대상 서버가 세워 두고 BorderReady
    // 넘으면:   존이 놓는다 → 저장 → 잠금 넘기기 → BorderHandOff(상태) → 대상 존이 맡고 EnterResult · ZoneInfo → BorderHandOffAck → 옛 연결을 닫는다

    /// <summary>존 틱 스레드.</summary>
    private bool OnBorderApproached(Zone zone, long sessionId, ushort map)
    {
        if (!_bySession.TryGetValue(sessionId, out var player) || zone.BorderOf(map)?.Peer is not RemoteBorderPeer peer)
        {
            return false;
        }

        var crossing = new Crossing(Guid.NewGuid().ToString("N"), zone.Id with { MapId = map }, peer.ServerId);
        player.Crossing = crossing;
        _ = Task.Run(() => PrepareAsync(player, crossing));
        return true;
    }

    /// <summary>존 틱 스레드.</summary>
    private void OnBorderLeft(Zone zone, long sessionId, ushort map)
    {
        if (_bySession.TryGetValue(sessionId, out var player) && player.Crossing?.Target.MapId == map)
        {
            CancelCrossing(player, tellClient: true);
        }
    }

    private async Task PrepareAsync(WorldPlayer player, Crossing crossing)
    {
        try
        {
            var servers = await _directory.GetServersAsync().ConfigureAwait(false);
            if (servers.FirstOrDefault(s => s.ServerId == crossing.ServerId) is not { } server)
            {
                return; // 막 죽었다 — 경계는 곧 벽이 된다
            }

            var grant = await _entry.IssueAsync(player.UserId, player.CharacterId, crossing.Target, server, null, null, characterName: player.ChatName, crossingId: crossing.Id, crossingFrom: ServerId).ConfigureAwait(false);
            if (player.Crossing != crossing)
            {
                return; // 그 사이 멀어졌다
            }

            var session = player.Session;
            session.Send(new BorderPrepare { Host = grant.Host, Port = (ushort)grant.Port, WsUrl = grant.WsUrl ?? "", Ticket = grant.Ticket, MapId = grant.MapId, Channel = grant.Channel, Tls = grant.Tls });
            session.Flush();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "경계를 넘을 준비를 하지 못했다: {UserId} → {Zone}", player.UserId, crossing.Target);
        }
    }

    /// <summary>준비를 그만둔다: 대상 서버의 미리 붙은 연결을 닫게 하고, 클라이언트에도 알린다.</summary>
    private void CancelCrossing(WorldPlayer player, bool tellClient)
    {
        if (player.Crossing is not { } crossing)
        {
            return;
        }

        player.Crossing = null;
        if (tellClient)
        {
            player.Session.Send(new BorderCancel { MapId = crossing.Target.MapId });
        }

        PublishBorder(crossing.ServerId, new WorldBusMessage { Kind = WorldBusMessageKind.BorderCancel, UserId = player.UserId, RequestId = crossing.Id });
    }

    /// <summary>답을 기다리지 않는 서버 간 메시지 — 못 보내면 기록만 (준비 실패는 기존 존 이동으로 이어진다).</summary>
    private void PublishBorder(string serverId, WorldBusMessage message) => _ = Task.Run(async () =>
    {
        try
        {
            await _bus.PublishAsync(serverId, message).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "경계 메시지 {Kind} 를 서버 {Server} 에 보내지 못했다", message.Kind, serverId);
        }
    });

    /// <summary>경계 티켓으로 들어온 연결: 넘어올 때까지 세워 둔다 (존에는 넣지 않는다).</summary>
    private async Task ParkAsync(IWorldSession session, WorldTicket ticket)
    {
        var parked = new Parked(ticket.CrossingId!, session, ticket);
        _parkedBySession[session.Id] = parked;
        _parked[parked.Id] = parked;
        if (!session.IsConnected)
        {
            ForgetParked(session); // 그 사이 끊겼다
            return;
        }

        await _bus.PublishAsync(ticket.CrossingFrom!, new WorldBusMessage { Kind = WorldBusMessageKind.BorderReady, UserId = ticket.UserId, RequestId = parked.Id, ReplyTo = ServerId }).ConfigureAwait(false);
    }

    /// <summary>세워 둔 연결이 끊겼다. 세워 둔 것이었으면 true.</summary>
    private bool ForgetParked(IWorldSession session)
    {
        if (!_parkedBySession.TryRemove(session.Id, out var parked))
        {
            return false;
        }

        _parked.TryRemove(parked.Id, out _);
        return true;
    }

    private Parked? TakeParked(string id)
    {
        if (!_parked.TryRemove(id, out var parked))
        {
            return null;
        }

        _parkedBySession.TryRemove(parked.Session.Id, out _);
        return parked;
    }

    private async Task OnBorderBusMessageAsync(WorldBusMessage message)
    {
        switch (message.Kind)
        {
            case WorldBusMessageKind.BorderOpen:
                if (_places.Count > 0 && _zones.GetOrCreate(JsonSerializer.Deserialize<ZoneId>(message.Payload)) is { } opened)
                {
                    _neighbors.Writer.TryWrite(opened.Id); // 이쪽에서도 잇는다
                }

                break;

            case WorldBusMessageKind.BorderReady:
                if (_players.TryGetValue(message.UserId, out var player) && player.Crossing is { } crossing && crossing.Id == message.RequestId)
                {
                    _zones.BorderReady(player.Session.Id, crossing.Target.MapId);
                }
                else
                {
                    PublishBorder(message.ReplyTo!, new WorldBusMessage { Kind = WorldBusMessageKind.BorderCancel, UserId = message.UserId, RequestId = message.RequestId }); // 이미 멀어졌다
                }

                break;

            case WorldBusMessageKind.BorderCancel:
                TakeParked(message.RequestId)?.Session.Close(WorldDisconnectReason.Transferred);
                break;

            case WorldBusMessageKind.BorderHandOff:
                var code = EnterResultCodes.Busy;
                try
                {
                    code = await TakeOverAsync(message).ConfigureAwait(false);
                }
                finally
                {
                    await _bus.PublishAsync(message.ReplyTo!, new WorldBusMessage { Kind = WorldBusMessageKind.BorderHandOffAck, UserId = message.UserId, RequestId = message.RequestId, Code = code }).ConfigureAwait(false);
                }

                break;

            case WorldBusMessageKind.BorderHandOffAck:
                if (_handOffs.TryGetValue(message.RequestId, out var handOff))
                {
                    handOff.TrySetResult(message.Code);
                }

                break;
        }
    }

    /// <summary>존 틱 스레드 — 존은 이미 놓았다.</summary>
    private void OnBorderCrossed(Zone zone, long sessionId, ushort map, PlayerHandoff state)
    {
        if (!_bySession.TryGetValue(sessionId, out var player))
        {
            return; // 그 사이 나갔다
        }

        player.HandingOver = true;
        _ = Task.Run(() => HandOffAsync(player, zone.Id with { MapId = map }, PlayerHandoffState.From(state, zone.Id.MapId)));
    }

    private async Task HandOffAsync(WorldPlayer player, ZoneId target, PlayerHandoffState state)
    {
        var gate = Gate(player.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var session = player.Session;
            if (!_players.TryGetValue(player.UserId, out var current) || current != player)
            {
                return; // 그 사이 내보냈다 (중복 접속 · 제재)
            }

            LeaveTrade(player); // 거래는 같은 서버에서만
            var crossing = player.Crossing;
            player.Crossing = null;
            _players.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
            _bySession.TryRemove(session.Id, out _);

            // 저장 → 잠금 → 상태: 대상 서버는 이 저장본을 읽는다
            var place = _places[target.MapId];
            var (x, z) = (state.X - place.OriginX, state.Z - place.OriginZ);
            await SaveOnLeaveAsync(player, null, target.MapId, x, z).ConfigureAwait(false);
            var lease = new WorldSessionLease
            {
                UserId = player.UserId, ServerId = crossing?.ServerId ?? "", SessionId = "", CharacterId = player.CharacterId, MapId = target.MapId, Channel = target.Channel,
            };
            if (crossing is not null
                && await _sessions.ReplaceAsync(lease, ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false)
                && await SendHandOffAsync(crossing, player.UserId, state).ConfigureAwait(false))
            {
                session.Close(WorldDisconnectReason.Transferred);
                Nudge();
                _logger.LogInformation("존 경계 넘기 (다른 서버): {UserId} → {Zone} @ {Server}", player.UserId, target, crossing.ServerId);
                return;
            }

            // 미리 붙은 연결이 사라졌다 · 대상 서버가 답하지 않는다 — 기존 존 이동으로
            _logger.LogWarning("존 경계 넘기를 마치지 못했다 — Transfer 로: {UserId} → {Zone}", player.UserId, target);
            if (await _placement.PlaceChannelAsync(target, ServerId).ConfigureAwait(false) is { } server)
            {
                // 잠금은 이 서버 또는 앞에서 고른 대상 서버(아직 아무도 안 씀)에 있다
                var next = lease with { ServerId = server.ServerId };
                if (!await _sessions.ReplaceAsync(next, ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false) && crossing is not null)
                {
                    await _sessions.ReplaceAsync(next, crossing.ServerId, "", _options.SessionLease).ConfigureAwait(false);
                }

                var grant = await _entry.IssueAsync(player.UserId, player.CharacterId, target, server, x, z, characterName: player.ChatName).ConfigureAwait(false);
                session.Send(new Transfer { Host = grant.Host, Port = (ushort)grant.Port, WsUrl = grant.WsUrl ?? "", Ticket = grant.Ticket, MapId = grant.MapId, Channel = grant.Channel, Tls = grant.Tls });
            }

            session.Close(WorldDisconnectReason.Transferred);
            Nudge();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "존 경계 넘기 실패: {UserId} → {Zone}", player.UserId, target);
            _players.TryRemove(new KeyValuePair<string, WorldPlayer>(player.UserId, player));
            _bySession.TryRemove(player.Session.Id, out _);
            player.Session.Close(WorldDisconnectReason.ServerError); // 클라이언트가 게이트웨이를 거쳐 다시 들어온다
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> SendHandOffAsync(Crossing crossing, string userId, PlayerHandoffState state)
    {
        var done = new TaskCompletionSource<byte>(TaskCreationOptions.RunContinuationsAsynchronously);
        _handOffs[crossing.Id] = done;
        try
        {
            await _bus.PublishAsync(crossing.ServerId, new WorldBusMessage { Kind = WorldBusMessageKind.BorderHandOff, UserId = userId, RequestId = crossing.Id, ReplyTo = ServerId, Payload = JsonSerializer.Serialize(state) }).ConfigureAwait(false);
            return await done.Task.WaitAsync(_options.KickTimeout, _time).ConfigureAwait(false) == EnterResultCodes.Ok;
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            _handOffs.TryRemove(crossing.Id, out _);
        }
    }

    /// <summary>걸어온 플레이어를 세워 둔 연결로 맡는다.</summary>
    private async Task<byte> TakeOverAsync(WorldBusMessage message)
    {
        if (TakeParked(message.RequestId) is not { } parked || parked.Ticket.UserId != message.UserId)
        {
            return EnterResultCodes.InvalidTicket;
        }

        var ticket = parked.Ticket;
        var session = parked.Session;
        var gate = Gate(ticket.UserId);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var state = JsonSerializer.Deserialize<PlayerHandoffState>(message.Payload)!;
            if (_players.TryGetValue(ticket.UserId, out var existing))
            {
                await KickLocalAsync(existing, WorldKickReasons.Duplicate).ConfigureAwait(false);
            }

            var player = new WorldPlayer(ticket.UserId, ticket.CharacterId, Guid.NewGuid().ToString("N"), session, ticket.Zone) { Name = ticket.CharacterName };
            if (!session.IsConnected || !await _sessions.ReplaceAsync(player.Lease(ServerId), ServerId, "", _options.SessionLease).ConfigureAwait(false))
            {
                return Refuse(session);
            }

            if (_persistence is not null)
            {
                player.Character = await _persistence.LoadAsync(ticket.UserId, ticket.CharacterId).ConfigureAwait(false);
                if (player.Character is null)
                {
                    return await GiveBackAsync().ConfigureAwait(false);
                }
            }

            if (!_zones.TryAdopt(session, ticket.Zone, state.With(session)))
            {
                return await GiveBackAsync().ConfigureAwait(false);
            }

            Welcome(player);
            _logger.LogInformation("존 경계로 들어옴: {UserId} 존 {Zone} (서버 {Server})", player.UserId, player.Zone, ServerId);
            if (!session.IsConnected)
            {
                OnDisconnected(session); // 맡는 사이 끊겼다 — 재접속 유예로
            }

            return EnterResultCodes.Ok;

            // 잠금을 다시 "아직 아무도 안 씀" 으로 — 넘긴 쪽이 Transfer 로 이어 간다
            async Task<byte> GiveBackAsync()
            {
                await _sessions.ReplaceAsync(player.Lease(ServerId) with { SessionId = "" }, ServerId, player.SessionToken, _options.SessionLease).ConfigureAwait(false);
                return Refuse(session);
            }
        }
        finally
        {
            gate.Release();
        }

        static byte Refuse(IWorldSession session)
        {
            session.Close(WorldDisconnectReason.Transferred);
            return EnterResultCodes.Busy;
        }
    }

    // ── 거리 ──

    /// <summary>같은 존이거나, 같은 대륙의 같은 채널 (경계 너머로 서로 보인다).</summary>
    private static bool Connected(in ZonePosition a, in ZonePosition b)
        => a.Zone == b.Zone || (a.Continent != 0 && a.Continent == b.Continent && a.Zone.Channel == b.Zone.Channel);

    /// <summary>맵 <paramref name="mapId"/> 의 (x, z) 에서 거리 안인가 — 대륙이면 경계 너머에서도.</summary>
    private bool IsNear(in ZonePosition at, ushort mapId, float x, float z, float range)
    {
        float dx, dz;
        if (at.Continent != 0 && _places.TryGetValue(mapId, out var place) && place.Continent.Id == at.Continent)
        {
            (dx, dz) = (at.WorldX - (x + place.OriginX), at.WorldZ - (z + place.OriginZ));
        }
        else if (at.Zone.MapId == mapId)
        {
            (dx, dz) = (at.X - x, at.Z - z);
        }
        else
        {
            return false;
        }

        return dx * dx + dz * dz <= range * range;
    }

    /// <summary>NPC 목록 항목 — 위치는 클라이언트가 쓰는 좌표로 (대륙의 맵이면 대륙 좌표).</summary>
    private QuestNpcInfo NpcInfo(ushort id, string name, ushort mapId, float x, float z)
    {
        var place = _places.GetValueOrDefault(mapId);
        return new QuestNpcInfo
        {
            Id = id, Name = name, MapId = mapId,
            X = (ushort)Math.Clamp(x + (place?.OriginX ?? 0), 0, ushort.MaxValue), Z = (ushort)Math.Clamp(z + (place?.OriginZ ?? 0), 0, ushort.MaxValue),
        };
    }
}
