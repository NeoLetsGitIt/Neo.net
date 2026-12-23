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
    private Task? _borderLoop;

    private void InitializeBorders()
    {
        _places = ContinentPlace.Build(_world);
        if (_places.Count == 0)
        {
            return;
        }

        _zones.NeighborsNeeded = (zone, _) => _neighbors.Writer.TryWrite(zone.Id);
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
            if (zone.BorderOf(neighbor.MapId)!.Peer is not null)
            {
                continue;
            }

            var target = id with { MapId = neighbor.MapId };
            if (await _placement.PlaceChannelAsync(target, ServerId, stopping).ConfigureAwait(false) is { } server && server.ServerId == ServerId)
            {
                _zones.GetOrCreate(target);
            }
        }
    }

    /// <summary>이어지지 않은 경계를 다시 (이웃 맵을 띄울 서버가 나중에 떴을 때).</summary>
    private void RetryNeighbors()
    {
        if (_places.Count == 0)
        {
            return;
        }

        foreach (var zone in _zones.Zones)
        {
            if (zone.Place?.Neighbors.Any(n => zone.BorderOf(n.MapId)!.Peer is null) == true)
            {
                _neighbors.Writer.TryWrite(zone.Id);
            }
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
