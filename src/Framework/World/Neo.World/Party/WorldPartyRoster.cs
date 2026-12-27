using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Party;

/// <summary>
/// 이 서버에 파티원이 있는 파티들: 바뀐 파티를 버전 순서로 반영하고 이 서버 · 다른 서버의 파티원에게 알린다 (상태 · 채팅), 존에 파티 연결을 건다.
/// 저장소에 쓰지는 않는다 — 그것은 <see cref="WorldPartyFeature"/> 가 한다.
/// </summary>
internal sealed class WorldPartyRoster(WorldFeatureContext context, IWorldPartyStore store, WorldUserRouter router, ILogger logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, WorldParty> _parties = new();
    private readonly WorldVersionMap _versions = new(context.Time);
    private readonly ConcurrentDictionary<string, uint> _lootTurns = new();
    private readonly Lock _gate = new();

    private WorldPlayers Players { get; } = context.Players;

    private string ServerId => Players.ServerId;

    public void Register(WorldFeatureRegistry registry)
    {
        registry.OnBus(WorldBusMessageKind.PartyChanged, OnBusMessage);
        registry.OnBus(WorldBusMessageKind.PartyChat, OnBusMessage);
    }

    /// <summary>이 서버가 들고 있는 파티 (이 서버에 파티원이 없으면 null). 고치지 않는다.</summary>
    public WorldParty? Find(string partyId) => _parties.GetValueOrDefault(partyId);

    /// <summary>이 서버에 있는 사용자의 파티 (모르면 null).</summary>
    public WorldParty? Of(string userId)
        => Players.TryGet(userId, out var player) && player.PartyId is { } id ? Find(id)?.Copy() : null;

    public void SendResult(WorldPlayer player, byte action, byte code, string name)
        => Players.Send(player, new PartyResult { Action = action, Code = code, Name = name });

    // ── 바뀐 파티 알리기 ───────────────────────────────────────

    /// <summary>이 서버에 먼저 반영하고 파티원(빠진 사람 포함)이 있는 서버에 알린다.</summary>
    public async Task ChangedAsync(string partyId, long version, WorldParty? party, IReadOnlyList<string> left, byte action)
    {
        Apply(partyId, version, party, left, action);
        var remote = (party?.Members.Select(m => m.UserId) ?? []).Concat(left).Where(u => !Players.Contains(u)).Distinct().ToList();
        await router.SendAsync(partyId, remote, new WorldBusMessage
        {
            Kind = WorldBusMessageKind.PartyChanged, ReplyTo = ServerId, PartyId = partyId, Version = version, Action = action,
            Payload = party is null ? "" : JsonSerializer.Serialize(party, Json), Users = left,
        }).ConfigureAwait(false);
    }

    /// <summary>이 서버에 파티원이 더 없는 파티 기록을 치운다 (버전은 잠시 뒤에 — <see cref="WorldVersionMap"/>).</summary>
    public void Sweep()
    {
        lock (_gate)
        {
            var local = Players.All.Select(p => p.PartyId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var partyId in _versions.Sweep(local.Contains))
            {
                _parties.TryRemove(partyId, out _);
                _lootTurns.TryRemove(partyId, out _);
            }
        }
    }

    /// <summary>
    /// 이 서버의 파티원에게 반영한다: 남은 파티원은 파티 연결 · <c>PartyState</c>, 빠진 사람은 빈 <c>PartyState</c> (강퇴면 <c>PartyResult</c> 도).
    /// 서로 다른 서버가 보낸 메시지는 순서가 바뀔 수 있다 — 이미 본 버전 이하는 버린다.
    /// </summary>
    private void Apply(string partyId, long version, WorldParty? party, IReadOnlyList<string> left, byte action)
    {
        lock (_gate)
        {
            if (_versions.TryGet(partyId, out var seen) && seen >= version)
            {
                return;
            }

            _versions.Set(partyId, version);
            var local = false;
            if (party is not null)
            {
                var state = StateOf(party);
                foreach (var member in party.Members)
                {
                    if (Players.TryGet(member.UserId, out var player))
                    {
                        local = true;
                        Attach(player, partyId);
                        Players.Send(player, state);
                    }
                }
            }

            if (local)
            {
                _parties[partyId] = party!;
            }
            else
            {
                _parties.TryRemove(partyId, out _);
                _lootTurns.TryRemove(partyId, out _);
            }

            foreach (var userId in left)
            {
                if (Players.TryGet(userId, out var player) && player.PartyId == partyId)
                {
                    Detach(player);
                    Players.Send(player, new PartyState());
                    if (action == PartyActions.Kick && party is not null && party.Member(userId) is null)
                    {
                        SendResult(player, PartyActions.Kick, PartyResultCodes.Ok, "");
                    }
                }
            }
        }
    }

    /// <summary>입장 · 다른 서버에서 옮겨 옴: 저장소에서 파티를 찾아 붙이고 <c>PartyState</c> 를 보낸다.</summary>
    public async Task LoadAsync(WorldPlayer player)
    {
        try
        {
            if (await store.FindPartyAsync(player.UserId).ConfigureAwait(false) is not { } partyId
                || await store.GetPartyAsync(partyId).ConfigureAwait(false) is not { } party
                || party.Member(player.UserId) is null)
            {
                return;
            }

            lock (_gate)
            {
                if (!Players.TryGet(player.UserId, out var current) || current != player)
                {
                    return;
                }

                if (!_versions.TryGet(partyId, out var seen) || seen <= party.Version)
                {
                    _versions.Set(partyId, party.Version);
                    _parties[partyId] = party;
                }
                else if (!_parties.TryGetValue(partyId, out var latest) || latest.Member(player.UserId) is null)
                {
                    return; // 읽는 사이 해산했거나 빠졌다
                }

                Attach(player, partyId);
                Players.Send(player, StateOf(_parties[partyId]));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "파티를 읽지 못했다: {UserId}", player.UserId);
        }
    }

    private void Attach(WorldPlayer player, string partyId)
    {
        if (player.PartyId == partyId && player.Link is not null)
        {
            return;
        }

        player.PartyId = partyId;
        player.Link = new PartyLink(PartyKey(partyId));
        Players.Zones.SetParty(player.Session.Id, player.Link);
    }

    /// <summary>파티 ID → 존 안에서 쓰는 번호. 어느 서버에서나 같다 (경계 너머 다른 서버의 파티원도 알아보게).</summary>
    private static long PartyKey(string partyId)
        => BitConverter.ToInt64(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(partyId))) | 1;

    private void Detach(WorldPlayer player)
    {
        player.PartyId = null;
        player.Link = null;
        Players.Zones.SetParty(player.Session.Id, null);
    }

    /// <summary>존에 다시 들어간 뒤 (같은 서버 존 이동 · 제자리) 파티 연결을 새 존에 다시 건다.</summary>
    public void Reattach(WorldPlayer player)
    {
        if (player.Link is { } link)
        {
            Players.Zones.SetParty(player.Session.Id, link);
        }
    }

    private static PartyState StateOf(WorldParty party)
    {
        var state = new PartyState { PartyId = party.PartyId, LeaderId = party.Member(party.LeaderId)?.CharacterId ?? "", LootRule = party.LootRule };
        foreach (var m in party.Members)
        {
            state.Members.Add(new PartyMember { Id = m.CharacterId, Name = m.Name });
        }

        return state;
    }

    // ── 파티 채팅 ─────────────────────────────────────────────

    /// <summary>파티 채팅 (필터를 거친 뒤): 이 서버의 파티원에게 바로, 다른 서버에 파티원이 있으면 백플레인으로. 파티가 없으면 false.</summary>
    public bool Chat(long sessionId, string speaker, string text)
    {
        if (!Players.TryGetBySession(sessionId, out var player) || player.PartyId is not { } partyId || !_parties.TryGetValue(partyId, out var party))
        {
            return false;
        }

        DeliverChat(party, speaker, text);
        _ = router.SendAsync(partyId, party.Members.Select(m => m.UserId).Where(u => !Players.Contains(u)).ToList(),
            new WorldBusMessage { Kind = WorldBusMessageKind.PartyChat, ReplyTo = ServerId, PartyId = partyId, From = speaker, Text = text });
        return true;
    }

    private void DeliverChat(WorldParty party, string speaker, string text)
    {
        foreach (var member in party.Members)
        {
            if (Players.TryGet(member.UserId, out var player) && player.DetachedUntil is null && player.PartyId == party.PartyId)
            {
                Neo.World.Chat.WorldChat.Deliver(player.Session, ChatChannels.Party, 0, speaker, "", text);
            }
        }
    }

    // ── 백플레인 ──────────────────────────────────────────────

    private void OnBusMessage(WorldBusMessage message)
    {
        if (message.ReplyTo == ServerId)
        {
            return; // 보낸 서버는 이미 자기 쪽에 반영했다
        }

        if (message.Kind == WorldBusMessageKind.PartyChanged)
        {
            var party = message.Payload.Length == 0 ? null : JsonSerializer.Deserialize<WorldParty>(message.Payload, Json);
            Apply(message.PartyId, message.Version, party, message.Users ?? [], message.Action);
        }
        else if (Find(message.PartyId) is { } party)
        {
            DeliverChat(party, message.From, message.Text);
        }
    }

    // ── 보상 나누기 ───────────────────────────────────────────

    /// <summary>경험치 · 분배를 나눌 사람: 잡은 사람 + 존이 고른 근처 파티원 (같은 파티 · 캐릭터를 읽은 사람).</summary>
    public List<WorldPlayer> SharingGroup(WorldPlayer killer, IReadOnlyList<long> shares)
    {
        var group = new List<WorldPlayer>(shares.Count) { killer };
        for (var i = 1; i < shares.Count; i++)
        {
            if (Players.TryGetBySession(shares[i], out var mate) && mate != killer && mate.Character is not null && mate.PartyId is not null && mate.PartyId == killer.PartyId)
            {
                group.Add(mate);
            }
        }

        return group;
    }

    /// <summary>아이템을 차례로 나누는 파티에 있다.</summary>
    public bool IsRoundRobin(WorldPlayer player) => player.PartyId is { } id && _parties.TryGetValue(id, out var party) && party.LootRule == PartyLootRules.RoundRobin;

    /// <summary>그 파티의 다음 차례 (0부터). 차례는 서버마다 센다.</summary>
    public uint NextLootTurn(WorldPlayer player) => _lootTurns.AddOrUpdate(player.PartyId ?? "", 0, static (_, turn) => turn + 1);
}
