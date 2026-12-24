using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Options;
using Neo.World.Protocol;
using Neo.World.Storage;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 이 서버에 있는 플레이어들: 찾기 · 보내기 · 거리. 넣고 빼기는 <see cref="WorldEntryHost"/> 만 한다.
/// </summary>
public sealed class WorldPlayers
{
    private readonly TimeProvider _time;

    public WorldPlayers(IOptions<WorldOptions> options, WorldZones zones, TimeProvider time)
    {
        _time = time;
        Zones = zones;
        Places = ContinentPlace.Build(options.Value);
        var entry = options.Value.Entry;
        ServerId = string.IsNullOrWhiteSpace(entry.ServerId) ? $"{Environment.MachineName}-{Environment.ProcessId}" : entry.ServerId;
    }

    /// <summary>디렉터리 · 티켓 · 세션 잠금에서 이 서버를 가리키는 ID.</summary>
    public string ServerId { get; }

    public WorldZones Zones { get; }

    /// <summary>이 서버의 플레이어 (끊긴 채 유예 중 포함).</summary>
    public IEnumerable<WorldPlayer> All => ByUser.Values;

    internal ConcurrentDictionary<string, WorldPlayer> ByUser { get; } = new();

    internal ConcurrentDictionary<long, WorldPlayer> BySession { get; } = new();

    /// <summary>대륙의 맵 → 자리 (§13).</summary>
    internal IReadOnlyDictionary<ushort, ContinentPlace> Places { get; }

    // ── 찾기 ──

    public bool TryGet(string userId, [MaybeNullWhen(false)] out WorldPlayer player) => ByUser.TryGetValue(userId, out player);

    public bool TryGetBySession(long sessionId, [MaybeNullWhen(false)] out WorldPlayer player) => BySession.TryGetValue(sessionId, out player);

    public bool Contains(string userId) => ByUser.ContainsKey(userId);

    /// <summary>아직 이 서버에 있는 그 플레이어다 (나갔거나 다른 접속으로 바뀌지 않았다).</summary>
    public bool IsCurrent(WorldPlayer player) => ByUser.TryGetValue(player.UserId, out var current) && current == player;

    /// <summary>접속해 있는(유예 중이 아닌) 그 이름의 캐릭터 (대소문자 무시 — 드문 일이라 목록을 훑는다).</summary>
    public WorldPlayer? FindByName(string name)
        => ByUser.Values.FirstOrDefault(p => p.DetachedUntil is null && string.Equals(p.ChatName, name, StringComparison.OrdinalIgnoreCase));

    public WorldPlayer? FindByCharacter(string characterId) => ByUser.Values.FirstOrDefault(p => p.CharacterId == characterId);

    // ── 보내기 ──

    /// <summary>존을 거쳐 보낸다 (입장 응답 뒤에 가도록). 존에 없으면(옮기는 중) 바로.</summary>
    public void Send(WorldPlayer player, IWorldMessage message)
    {
        var session = player.Session;
        if (!Zones.Deliver(session.Id, message) && session.IsConnected)
        {
            session.Send(message);
            session.Flush();
        }
    }

    // ── 거리 (존 틱이 위치를 답한다) ──

    /// <summary>지금 위치. 존에 없거나 답이 늦으면 null.</summary>
    public async Task<ZonePosition?> PositionAsync(WorldPlayer player)
    {
        try
        {
            return await Zones.GetPositionAsync(player.Session.Id).WaitAsync(TimeSpan.FromSeconds(2), _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>둘이 같은 존(또는 이어진 이웃 존) · 그 거리 안에 있다. 한쪽이라도 존에 없으면 false.</summary>
    public async Task<bool> IsWithinAsync(WorldPlayer a, WorldPlayer b, float range)
    {
        var positions = await Task.WhenAll(PositionAsync(a), PositionAsync(b)).ConfigureAwait(false);
        if (positions[0] is not { } pa || positions[1] is not { } pb || !Connected(pa, pb))
        {
            return false;
        }

        var (dx, dz) = (pa.WorldX - pb.WorldX, pa.WorldZ - pb.WorldZ);
        return dx * dx + dz * dz <= range * range;
    }

    /// <summary>맵 <paramref name="mapId"/> 의 (x, z) 에서 거리 안에 있다 — 대륙이면 경계 너머에서도.</summary>
    public async Task<bool> IsNearAsync(WorldPlayer player, ushort mapId, float x, float z, float range)
        => await PositionAsync(player).ConfigureAwait(false) is { } at && IsNear(at, mapId, x, z, range);

    /// <summary>이 자리들 가운데 하나의 근처다. 자리가 없으면 어디서나 된다.</summary>
    internal async Task<bool> IsNearAnyAsync(WorldPlayer player, List<StorageNpcDefinition> npcs, float range)
        => npcs.Count == 0 || (await PositionAsync(player).ConfigureAwait(false) is { } at && npcs.Exists(n => IsNear(at, n.MapId, n.X, n.Z, range)));

    /// <summary>같은 존이거나, 같은 대륙의 같은 채널 (경계 너머로 서로 보인다).</summary>
    private static bool Connected(in ZonePosition a, in ZonePosition b)
        => a.Zone == b.Zone || (a.Continent != 0 && a.Continent == b.Continent && a.Zone.Channel == b.Zone.Channel);

    private bool IsNear(in ZonePosition at, ushort mapId, float x, float z, float range)
    {
        float dx, dz;
        if (at.Continent != 0 && Places.TryGetValue(mapId, out var place) && place.Continent.Id == at.Continent)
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
    public QuestNpcInfo NpcInfo(ushort id, string name, ushort mapId, float x, float z)
    {
        var place = Places.GetValueOrDefault(mapId);
        return new QuestNpcInfo
        {
            Id = id, Name = name, MapId = mapId,
            X = (ushort)Math.Clamp(x + (place?.OriginX ?? 0), 0, ushort.MaxValue), Z = (ushort)Math.Clamp(z + (place?.OriginZ ?? 0), 0, ushort.MaxValue),
        };
    }

    internal QuestNpcInfo NpcInfo(StorageNpcDefinition npc) => NpcInfo(npc.Id, npc.Name, npc.MapId, npc.X, npc.Z);
}

/// <summary>숫자를 패킷 필드 크기로.</summary>
internal static class WorldWire
{
    public static uint ToUInt(long value) => (uint)Math.Clamp(value, 0, uint.MaxValue);

    public static uint ToSeconds(TimeSpan time) => (uint)Math.Clamp(Math.Ceiling(time.TotalSeconds), 0, uint.MaxValue);
}
