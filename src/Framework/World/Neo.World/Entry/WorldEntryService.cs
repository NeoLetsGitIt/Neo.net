using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>입장 요청 결과: 성공이면 <see cref="Grant"/>, 아니면 <see cref="Error"/> (<see cref="WorldEntryErrors"/>).</summary>
public sealed record WorldEntryResult(WorldEntryGrant? Grant, string? Error)
{
    public bool Succeeded => Grant is not null;
}

public static class WorldEntryErrors
{
    /// <summary>이 사용자의 캐릭터가 아니다.</summary>
    public const string CharacterNotFound = EntryErrorCodes.CharacterNotFound;

    /// <summary>그 맵을 띄울 수 있는 살아 있는 존 서버가 없다.</summary>
    public const string NoServer = EntryErrorCodes.NoServer;
}

/// <summary>
/// 존 배치 (§8.4): 맵의 채널 중 정원(<see cref="WorldEntryOptions.ChannelCapacity"/>)이 남은 가장 낮은 번호로,
/// 다 찼으면 그 맵을 띄울 수 있는 가장 한가한 서버(세션 수 → 틱 여유)에 새 채널을 만든다. 죽은 서버의 채널은 비운다.
/// 인원은 존 서버가 디렉터리에 올린 값이라 조금 늦다 — 동시에 몰리면 정원을 잠깐 넘을 수 있다 (존의 MaxPlayers 가 상한).
/// </summary>
public sealed class WorldPlacement(IWorldDirectory directory, IOptions<WorldOptions> options, ILogger<WorldPlacement> logger)
{
    private readonly WorldEntryOptions _options = options.Value.Entry;

    /// <summary>채널 존을 고른다. 띄울 서버가 없으면 null.</summary>
    public async Task<(ZoneId Zone, WorldServerInfo Server)?> PlaceAsync(ushort mapId, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var servers = (await directory.GetServersAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.ServerId);
            var channels = new Dictionary<ushort, string>(await directory.GetChannelsAsync(mapId, cancellationToken).ConfigureAwait(false));

            foreach (var (channel, serverId) in channels.OrderBy(c => c.Key).ToList())
            {
                if (!servers.TryGetValue(serverId, out var server))
                {
                    // 서버가 죽었다 — 채널을 비워 다시 배치할 수 있게
                    await directory.ReleaseChannelAsync(mapId, channel, serverId, cancellationToken).ConfigureAwait(false);
                    channels.Remove(channel);
                    logger.LogInformation("맵 {Map} 채널 {Channel}: 서버 {Server} 임대가 끝나 비웠다", mapId, channel, serverId);
                    continue;
                }

                var zone = new ZoneId(mapId, channel);
                if (server.PlayersIn(zone) < _options.ChannelCapacity)
                {
                    return (zone, server);
                }
            }

            var host = LeastLoaded(servers.Values, mapId);
            if (host is null)
            {
                return null;
            }

            // 비어 있는 가장 낮은 채널 번호
            ushort next = 1;
            while (channels.ContainsKey(next))
            {
                next++;
            }

            if (await directory.TryClaimChannelAsync(mapId, next, host.ServerId, cancellationToken).ConfigureAwait(false))
            {
                logger.LogInformation("맵 {Map} 새 채널 {Channel} → 서버 {Server}", mapId, next, host.ServerId);
                return (new ZoneId(mapId, next), host);
            }

            // 다른 게이트웨이가 먼저 잡았다 — 다시 본다
        }

        return null;
    }

    /// <summary>
    /// 정해진 채널 존이 있을 서버 (심리스 대륙의 이웃 — 같은 채널 번호끼리 이어진다). 이미 있으면 그 서버, 없으면(죽었으면)
    /// <paramref name="preferredServerId"/> 가 그 맵을 띄울 수 있으면 거기에, 아니면 가장 한가한 서버에. 띄울 서버가 없으면 null.
    /// </summary>
    public async Task<WorldServerInfo?> PlaceChannelAsync(ZoneId zone, string? preferredServerId = null, CancellationToken cancellationToken = default)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var servers = await directory.GetServersAsync(cancellationToken).ConfigureAwait(false);
            var channels = await directory.GetChannelsAsync(zone.MapId, cancellationToken).ConfigureAwait(false);
            if (channels.TryGetValue(zone.Channel, out var ownerId))
            {
                if (servers.FirstOrDefault(s => s.ServerId == ownerId) is { } owner)
                {
                    return owner;
                }

                await directory.ReleaseChannelAsync(zone.MapId, zone.Channel, ownerId, cancellationToken).ConfigureAwait(false);
            }

            var host = servers.FirstOrDefault(s => s.ServerId == preferredServerId && s.Maps.Contains(zone.MapId)) ?? LeastLoaded(servers, zone.MapId);
            if (host is null)
            {
                return null;
            }

            if (await directory.TryClaimChannelAsync(zone.MapId, zone.Channel, host.ServerId, cancellationToken).ConfigureAwait(false))
            {
                logger.LogInformation("맵 {Map} 채널 {Channel} (대륙의 이웃) → 서버 {Server}", zone.MapId, zone.Channel, host.ServerId);
                return host;
            }
        }

        return null;
    }

    /// <summary>인스턴스 존 (파티 · 던전): 새 번호를 받아 가장 한가한 서버에 둔다.</summary>
    public async Task<(ZoneId Zone, WorldServerInfo Server)?> PlaceInstanceAsync(ushort mapId, CancellationToken cancellationToken = default)
    {
        var host = LeastLoaded(await directory.GetServersAsync(cancellationToken).ConfigureAwait(false), mapId);
        if (host is null)
        {
            return null;
        }

        var instance = await directory.NextInstanceAsync(cancellationToken).ConfigureAwait(false);
        return (new ZoneId(mapId, 0, instance), host);
    }

    private static WorldServerInfo? LeastLoaded(IEnumerable<WorldServerInfo> servers, ushort mapId)
        => servers.Where(s => s.Maps.Contains(mapId))
            .OrderBy(s => s.Sessions)
            .ThenByDescending(s => s.TickHeadroom)
            .ThenBy(s => s.ServerId, StringComparer.Ordinal)
            .FirstOrDefault();
}

/// <summary>
/// 입장 티켓 발급 (§6): 게이트웨이(<c>POST api/world/enter</c>)와 존 서버(다른 서버로 존 이동)가 쓴다.
/// 티켓 = 32바이트 난수(base64url), 저장소에 <see cref="WorldEntryOptions.TicketLifetime"/> 동안 · 한 번만.
/// </summary>
public sealed class WorldEntryService(
    IWorldCharacterResolver characters,
    IWorldDirectory directory,
    IWorldTicketStore tickets,
    IWorldSessionStore sessions,
    WorldPlacement placement,
    IOptions<WorldOptions> options,
    TimeProvider time,
    ILogger<WorldEntryService> logger)
{
    private readonly WorldEntryOptions _options = options.Value.Entry;

    /// <summary>
    /// 캐릭터로 월드에 들어갈 티켓. 재접속 유예 중인 캐릭터가 있으면 그 서버 · 존으로(같은 캐릭터에 다시 붙는다),
    /// 아니면 캐릭터 위치의 맵에 배치한다. 같은 계정이 다른 곳에 접속해 있으면 존 서버가 입장할 때 이전 접속을 정리한다.
    /// </summary>
    public async Task<WorldEntryResult> EnterAsync(string userId, string characterId, CancellationToken cancellationToken = default)
    {
        var character = await characters.ResolveAsync(userId, characterId, cancellationToken).ConfigureAwait(false);
        if (character is null)
        {
            return new WorldEntryResult(null, WorldEntryErrors.CharacterNotFound);
        }

        var lease = await sessions.GetAsync(userId, cancellationToken).ConfigureAwait(false);
        if (lease is { Detached: true } && lease.CharacterId == character.CharacterId)
        {
            var servers = await directory.GetServersAsync(cancellationToken).ConfigureAwait(false);
            if (servers.FirstOrDefault(s => s.ServerId == lease.ServerId) is { } holder)
            {
                logger.LogInformation("월드 재입장 {UserId}: 유예 중인 캐릭터가 있는 서버 {Server} · 존 {Zone} 으로", userId, holder.ServerId, lease.Zone);
                return new WorldEntryResult(await IssueAsync(userId, character.CharacterId, lease.Zone, holder, null, null, cancellationToken, character.Name).ConfigureAwait(false), null);
            }
        }

        var placed = await placement.PlaceAsync(character.MapId, cancellationToken).ConfigureAwait(false);
        if (placed is not { } p)
        {
            return new WorldEntryResult(null, WorldEntryErrors.NoServer);
        }

        return new WorldEntryResult(await IssueAsync(userId, character.CharacterId, p.Zone, p.Server, character.X, character.Z, cancellationToken, character.Name).ConfigureAwait(false), null);
    }

    /// <summary>정해진 서버 · 존으로 가는 티켓을 만든다.</summary>
    public async Task<WorldEntryGrant> IssueAsync(string userId, string characterId, ZoneId zone, WorldServerInfo server, float? x, float? z, CancellationToken cancellationToken = default, string? characterName = null, string? instanceOwner = null, string? crossingId = null, string? crossingFrom = null)
    {
        var token = NewToken();
        var ticket = new WorldTicket
        {
            UserId = userId,
            CharacterId = characterId,
            ServerId = server.ServerId,
            MapId = zone.MapId,
            Channel = zone.Channel,
            Instance = zone.Instance,
            X = x,
            Z = z,
            IssuedAt = time.GetUtcNow(),
            CharacterName = characterName,
            InstanceOwner = instanceOwner,
            CrossingId = crossingId,
            CrossingFrom = crossingFrom,
        };
        await tickets.StoreAsync(token, ticket, _options.TicketLifetime, cancellationToken).ConfigureAwait(false);
        return new WorldEntryGrant(server.Host, server.TcpPort, server.WebSocketUrl, token, zone.MapId, zone.Channel, zone.Instance, (int)_options.TicketLifetime.TotalSeconds, server.TcpTls);
    }

    /// <summary>32바이트 난수, base64url (43자).</summary>
    internal static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[32];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
