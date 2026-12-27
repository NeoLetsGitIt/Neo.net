using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Party;

/// <summary>
/// 파티원의 위치 · HP: 서버마다 <see cref="WorldPartyOptions.VitalsInterval"/> 에 한 번, 자기 파티원 것을 묶어 보낸다 (다른 서버의 파티원이 있을 때만 백플레인으로).
/// </summary>
internal sealed class WorldPartyVitals(WorldFeatureContext context, WorldPartyRoster roster, IWorldBus bus, WorldUserRouter router, ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>파티원이 있는 서버를 다시 찾는 간격 — 위치 · HP 는 계속 다시 보내므로 옮긴 직후 잠깐 빠져도 된다.</summary>
    private static readonly TimeSpan VitalsRouteLifetime = TimeSpan.FromSeconds(2);

    /// <summary>사용자 ID → 있는 서버. 위치 · HP 루프만 쓴다.</summary>
    private readonly Dictionary<string, (string? Server, DateTimeOffset Until)> _vitalsRoutes = new(StringComparer.Ordinal);

    private sealed record VitalsEntry(string PartyId, string UserId, string CharacterId, int Level, ushort MapId, ushort Channel, uint Instance, uint EntityId, float X, float Z, byte HpPct, bool Dead);

    private WorldPlayers Players { get; } = context.Players;

    private string ServerId => Players.ServerId;

    public void Register(WorldFeatureRegistry registry) => registry.OnBus(WorldBusMessageKind.PartyVitals, message =>
    {
        if (message.ReplyTo != ServerId && JsonSerializer.Deserialize<List<VitalsEntry>>(message.Payload, Json) is { Count: > 0 } entries)
        {
            DeliverVitals(entries);
        }
    });

    public async Task RunAsync(CancellationToken stopping)
    {
        using var timer = new PeriodicTimer(context.Options.Party.VitalsInterval, context.Time);
        try
        {
            while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
            {
                try
                {
                    await SendVitalsAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "파티원 위치 · HP 를 보내지 못했다");
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task SendVitalsAsync()
    {
        List<VitalsEntry>? entries = null;
        foreach (var player in Players.All)
        {
            if (player.PartyId is { } partyId && player.Link is { } link && player.DetachedUntil is null)
            {
                (entries ??= []).Add(new VitalsEntry(partyId, player.UserId, player.CharacterId, player.Character?.Level ?? 1,
                    player.Zone.MapId, player.Zone.Channel, player.Zone.Instance, link.EntityId, link.X, link.Z, link.HpPct, link.Dead));
            }
        }

        if (entries is null)
        {
            return;
        }

        DeliverVitals(entries);

        // 다른 서버에 있는 파티원에게: 서버마다 한 묶음으로, 그 서버의 사람이 든 파티 것만
        var now = context.Time.GetUtcNow();
        foreach (var expired in _vitalsRoutes.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList())
        {
            _vitalsRoutes.Remove(expired);
        }

        Dictionary<string, List<VitalsEntry>>? remote = null;
        foreach (var group in entries.GroupBy(e => e.PartyId))
        {
            if (roster.Find(group.Key) is not { } party)
            {
                continue;
            }

            var servers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in party.Members.Where(m => !Players.Contains(m.UserId)))
            {
                if (!_vitalsRoutes.TryGetValue(member.UserId, out var route))
                {
                    _vitalsRoutes[member.UserId] = route = (await router.LocateAsync(member.UserId).ConfigureAwait(false), now + VitalsRouteLifetime);
                }

                if (route.Server is { } server)
                {
                    servers.Add(server);
                }
            }

            foreach (var server in servers)
            {
                remote ??= new(StringComparer.Ordinal);
                if (!remote.TryGetValue(server, out var batch))
                {
                    remote[server] = batch = [];
                }

                batch.AddRange(group);
            }
        }

        foreach (var (server, batch) in remote ?? [])
        {
            await bus.PublishAsync(server, new WorldBusMessage { Kind = WorldBusMessageKind.PartyVitals, ReplyTo = ServerId, Payload = JsonSerializer.Serialize(batch, Json) }).ConfigureAwait(false);
        }
    }

    /// <summary>이 서버의 파티원에게 (자기 것은 빼고).</summary>
    private void DeliverVitals(List<VitalsEntry> entries)
    {
        foreach (var group in entries.GroupBy(e => e.PartyId))
        {
            if (roster.Find(group.Key) is not { } party)
            {
                continue;
            }

            foreach (var member in party.Members)
            {
                if (!Players.TryGet(member.UserId, out var recipient) || recipient.DetachedUntil is not null || recipient.PartyId != group.Key)
                {
                    continue;
                }

                var vitals = new PartyVitals();
                foreach (var e in group)
                {
                    if (e.UserId != member.UserId)
                    {
                        vitals.Members.Add(new PartyMemberVitals
                        {
                            Id = e.CharacterId, Level = (ushort)Math.Clamp(e.Level, 0, ushort.MaxValue), MapId = e.MapId, Channel = e.Channel, Instance = e.Instance,
                            EntityId = e.EntityId, X = (ushort)Math.Clamp(e.X, 0, ushort.MaxValue), Z = (ushort)Math.Clamp(e.Z, 0, ushort.MaxValue), HpPct = e.HpPct, Dead = e.Dead,
                        });
                    }
                }

                if (vitals.Members.Count > 0)
                {
                    Players.Send(recipient, vitals);
                }
            }
        }
    }
}
