using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Neo.World.Party;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 인스턴스 던전 (M7): 출구(<see cref="ZoneExit.Instance"/>)로 들어가는 파티 · 혼자 인스턴스.
/// 파티장이 처음 들어갈 때 만들어 주인(<c>party:{ID}</c>) 기록에 적고, 파티원은 그 기록을 보고 같은 인스턴스(다른 서버면 Transfer)로.
/// 띄운 서버가 기록의 임대를 늘리고, 비고 <see cref="WorldInstanceOptions.EmptyTimeout"/> 이 지나면 존을 닫고 기록을 지운다.
/// </summary>
internal sealed class WorldInstanceKeeper
{
    private readonly ConcurrentDictionary<ZoneId, string> _owners = new();
    private readonly Dictionary<ZoneId, DateTimeOffset> _emptySince = [];
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    private readonly WorldOptions _world;
    private readonly WorldInstanceOptions _options;
    private readonly WorldPlayers _players;
    private readonly WorldZones _zones;
    private readonly WorldPlacement _placement;
    private readonly IWorldDirectory _directory;
    private readonly WorldPartyFeature _party;
    private readonly IWorldInstanceStore? _store;
    private readonly ILogger _logger;

    public WorldInstanceKeeper(WorldOptions world, WorldPlayers players, WorldPlacement placement, IWorldDirectory directory, WorldPartyFeature party, IWorldInstanceStore? store, ILogger logger)
    {
        _world = world;
        _options = world.Instances;
        _players = players;
        _zones = players.Zones;
        _placement = placement;
        _directory = directory;
        _party = party;
        _store = store;
        _logger = logger;
    }

    /// <summary>이 서버가 띄운 인스턴스 존 수.</summary>
    public int Count => _zones.Zones.Count(z => z.Id.IsInstance);

    private static string PartyOwner(string partyId) => "party:" + partyId;

    private static string UserOwner(string userId) => "user:" + userId;

    /// <summary>
    /// 출구가 여는 인스턴스를 고른다: 입장 규칙(레벨 · 파티) → 주인의 살아 있는 인스턴스 → 없으면(파티면 파티장만) 새로 띄워 기록.
    /// 실패면 <see cref="PartyResultCodes"/> 코드.
    /// </summary>
    public async Task<(ZoneId Zone, WorldServerInfo Server, string Owner)?> PlaceAsync(WorldPlayer player, ZoneExit exit, Action<byte> reject)
    {
        var mapId = exit.TargetMapId;
        if (exit.MinLevel > 0 && (player.Character?.Level ?? 1) < exit.MinLevel)
        {
            reject(PartyResultCodes.LevelTooLow);
            return null;
        }

        var party = exit.Instance == ZoneInstanceMode.Party ? _party.PartyOf(player.UserId) : null;
        if (exit.RequireParty && party is null)
        {
            reject(PartyResultCodes.NeedParty);
            return null;
        }

        // 같은 주인은 한 명씩 — 파티장 바로 뒤에 온 파티원이 아직 기록되지 않은 인스턴스를 못 보고 거절되지 않게.
        // (잠금 순서는 언제나 사용자 → 인스턴스 주인)
        var owner = party is not null ? PartyOwner(party.PartyId) : UserOwner(player.UserId);
        var gate = WorldEntryHost.Pick(_gates, owner);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return await FindOrOpenAsync(player, mapId, party, owner, reject).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<(ZoneId Zone, WorldServerInfo Server, string Owner)?> FindOrOpenAsync(WorldPlayer player, ushort mapId, WorldParty? party, string owner, Action<byte> reject)
    {
        var store = _store;
        uint replacing = 0;
        if (store is not null && await store.GetInstanceAsync(owner, mapId).ConfigureAwait(false) is { } existing)
        {
            if (await ServerAsync(existing.ServerId).ConfigureAwait(false) is { } holder)
            {
                return (new ZoneId(mapId, 0, existing.Instance), holder, owner);
            }

            replacing = existing.Instance; // 띄운 서버가 사라졌다 — 새로
        }

        if (party is not null && party.LeaderId != player.UserId)
        {
            reject(PartyResultCodes.LeaderFirst);
            return null;
        }

        if (await _placement.PlaceInstanceAsync(mapId).ConfigureAwait(false) is not { } placed)
        {
            reject(PartyResultCodes.NoServer);
            return null;
        }

        if (store is null)
        {
            return (placed.Zone, placed.Server, owner);
        }

        var claim = await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(mapId, placed.Zone.Instance, placed.Server.ServerId), replacing, _options.Lease).ConfigureAwait(false);
        if (claim is null)
        {
            reject(PartyResultCodes.Busy);
            return null;
        }

        if (claim.Instance == placed.Zone.Instance)
        {
            _logger.LogInformation("인스턴스 {Zone} 새로 → 서버 {Server} (주인 {Owner})", placed.Zone, placed.Server.ServerId, owner);
            return (placed.Zone, placed.Server, owner);
        }

        // 다른 서버가 먼저 만들었다 — 그쪽으로
        if (await ServerAsync(claim.ServerId).ConfigureAwait(false) is { } other)
        {
            return (new ZoneId(mapId, 0, claim.Instance), other, owner);
        }

        reject(PartyResultCodes.Busy);
        return null;
    }

    private async Task<WorldServerInfo?> ServerAsync(string serverId)
        => (await _directory.GetServersAsync().ConfigureAwait(false)).FirstOrDefault(s => s.ServerId == serverId);

    /// <summary>이 서버가 띄운 인스턴스의 주인을 기억한다 (임대 갱신 · 닫을 때 지우기).</summary>
    public void Remember(ZoneId zone, string? owner)
    {
        if (zone.IsInstance && !string.IsNullOrEmpty(owner))
        {
            _owners[zone] = owner;
        }
    }

    /// <summary>
    /// 주기 작업 (디렉터리 갱신 루프): 사람이 있는 인스턴스는 기록 임대를 늘리고, 빈 지 <see cref="WorldInstanceOptions.EmptyTimeout"/> 이 지난 것은 닫는다.
    /// 재접속 유예 중인 캐릭터가 있으면 빈 것이 아니다.
    /// </summary>
    public async Task HousekeepAsync(DateTimeOffset now)
    {
        var occupied = _players.ByUser.Values.Select(p => p.Zone).Where(z => z.IsInstance).ToHashSet();
        foreach (var zone in _zones.Zones.Where(z => z.Id.IsInstance).ToList())
        {
            var id = zone.Id;
            _owners.TryGetValue(id, out var owner);
            if (zone.PlayerCount > 0 || occupied.Contains(id))
            {
                _emptySince.Remove(id);
                if (owner is not null && _store is { } store && !await store.RenewInstanceAsync(owner, id.MapId, id.Instance, _options.Lease).ConfigureAwait(false))
                {
                    // 기록이 끝났다 (오래 멈췄다) — 다시 적는다, 다른 것이 있으면 그대로 둔다
                    await store.ClaimInstanceAsync(owner, new WorldInstanceClaim(id.MapId, id.Instance, _players.ServerId), 0, _options.Lease).ConfigureAwait(false);
                }

                continue;
            }

            if (!_emptySince.TryGetValue(id, out var since))
            {
                _emptySince[id] = since = now;
            }

            if (now - since < _options.EmptyTimeout || !_zones.TryClose(id))
            {
                continue;
            }

            _emptySince.Remove(id);
            if (_owners.TryRemove(id, out var closedOwner) && _store is { } releasing)
            {
                await releasing.ReleaseInstanceAsync(closedOwner, id.MapId, id.Instance).ConfigureAwait(false);
            }
        }

        foreach (var gone in _emptySince.Keys.Where(k => !_zones.TryGet(k, out _)).ToList())
        {
            _emptySince.Remove(gone);
        }
    }

    /// <summary>
    /// 저장할 위치: 인스턴스 전용 맵이면 돌아갈 곳(<see cref="ZoneDefinition.ReturnMapId"/>) — 다시 접속하면 인스턴스 밖에서 시작한다.
    /// </summary>
    public (int MapId, float X, float Z) Persisted(int mapId, float x, float z)
    {
        var definition = _world.Zones.FirstOrDefault(d => d.MapId == mapId);
        return definition is { InstanceOnly: true, ReturnMapId: { } back } ? (back, definition.ReturnX ?? -1, definition.ReturnZ ?? -1) : (mapId, x, z);
    }

    /// <summary>출구 사각형 바로 바깥 (가장 가까운 변에서 1m) — 인스턴스 입장이 거절되면 여기로 되돌린다.</summary>
    public static (float X, float Z) Outside(ZoneExit exit, float x, float z)
    {
        var left = x - exit.X;
        var right = exit.X + exit.Width - x;
        var top = z - exit.Z;
        var bottom = exit.Z + exit.Height - z;
        var nearest = Math.Min(Math.Min(left, right), Math.Min(top, bottom));
        return nearest == left ? (exit.X - 1, z)
            : nearest == right ? (exit.X + exit.Width + 1, z)
            : nearest == top ? (x, exit.Z - 1)
            : (x, exit.Z + exit.Height + 1);
    }
}
