using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Party;

/// <summary>
/// 파티 (M7, docs/MMORPG_SERVER_DESIGN.md §10). 원본은 파티 저장소(<see cref="IWorldPartyStore"/>), 서버는 자기 플레이어가 있는 파티만 들고 있다.
/// <list type="bullet">
/// <item>바꾸기(초대 수락 · 떠남 · 강퇴 · 위임 · 분배)는 그 요청을 받은 서버가 저장소에 버전을 확인하며 쓰고(충돌하면 다시 읽고 다시), 파티원이 있는 서버마다 <c>PartyChanged</c> — 각 서버가 자기 파티원에게 <c>PartyState</c></item>
/// <item>초대는 이름으로: 이 서버에 없으면 모든 서버에 묻는다 (귓속말과 같다). 초대는 저장소에 <see cref="WorldPartyOptions.InviteLifetime"/> 동안 · 한 번만</item>
/// <item>위치 · HP: 서버마다 <see cref="WorldPartyOptions.VitalsInterval"/> 에 한 번, 자기 파티원 것을 묶어 보낸다 (다른 서버의 파티원이 있을 때만 백플레인으로)</item>
/// <item>파티 채팅: 이 서버의 파티원에게 바로, 다른 서버에 파티원이 있으면 백플레인으로</item>
/// <item>재접속 유예 · 존 이동(다른 서버 포함)으로는 파티에서 빠지지 않는다. 유예가 끝나거나(로그아웃) 제재로 나가면 떠난다</item>
/// </list>
/// </summary>
public sealed class WorldPartyFeature(WorldFeatureContext context, IWorldBus bus, WorldUserRouter router, ILogger<WorldPartyFeature> logger, IWorldPartyStore? parties = null)
    : WorldFeature(context, logger)
{
    private const int PartyAttempts = 5;
    private static readonly JsonSerializerOptions PartyJson = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, WorldParty> _parties = new();
    private readonly WorldVersionMap _partyVersions = new(context.Time);
    private readonly ConcurrentDictionary<string, uint> _lootTurns = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(byte Code, string Name)>> _inviteAcks = new();
    private readonly Lock _partyGate = new();
    private readonly IWorldPartyStore? _partyStore = parties;
    private readonly IWorldBus _bus = bus;
    private readonly WorldUserRouter _router = router;

    private WorldPartyOptions Party => Options.Party;

    /// <summary>이 서버에 있는 사용자의 파티 (모르면 null — 이 서버의 파티원이 없는 파티는 들고 있지 않다).</summary>
    public WorldParty? PartyOf(string userId)
        => Players.TryGet(userId, out var player) && player.PartyId is { } id && _parties.TryGetValue(id, out var party) ? party.Copy() : null;

    // ── 클라이언트 요청 (I/O 스레드 — 기다리지 않는다) ──────────────

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        registry.On<PartyInvite>((player, message) => Run(player, PartyActions.Invite, p => InviteAsync(p, message.Target)));
        registry.On<PartyRespond>((player, message) => Run(player, PartyActions.Respond, p => RespondAsync(p, message.From, message.Accept)));
        registry.On<PartyLeave>((player, _) => Run(player, PartyActions.Leave,
            async p => SendPartyResult(p, PartyActions.Leave, await LeavePartyAsync(p.UserId, p.PartyId, PartyActions.Leave).ConfigureAwait(false), "")));
        registry.On<PartyKick>((player, message) => Run(player, PartyActions.Kick, p => LeaderChangeAsync(p, PartyActions.Kick, message.MemberId, 0)));
        registry.On<PartyPromote>((player, message) => Run(player, PartyActions.Promote, p => LeaderChangeAsync(p, PartyActions.Promote, message.MemberId, 0)));
        registry.On<PartySetLoot>((player, message) => Run(player, PartyActions.LootRule, p => LeaderChangeAsync(p, PartyActions.LootRule, "", message.Rule)));
        registry.OnBus(WorldBusMessageKind.PartyInvite, OnInviteAskedAsync, background: true);
        registry.OnBus(WorldBusMessageKind.PartyInviteAck, message =>
        {
            if (_inviteAcks.TryGetValue(message.RequestId, out var ack))
            {
                ack.TrySetResult((message.Code, message.To));
            }
        });
        foreach (var kind in new[] { WorldBusMessageKind.PartyChanged, WorldBusMessageKind.PartyChat, WorldBusMessageKind.PartyVitals, WorldBusMessageKind.PartyNotice })
        {
            registry.OnBus(kind, OnPartyBusMessage);
        }
    }

    protected internal override void OnEntered(WorldPlayer player) => _ = LoadPartyAsync(player);

    /// <summary>새 세션에 파티를 다시.</summary>
    protected internal override void OnReattached(WorldPlayer player) => _ = LoadPartyAsync(player);

    private void Run(WorldPlayer player, byte action, Func<WorldPlayer, Task> work)
    {
        if (_partyStore is null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await work(player).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "파티 요청 실패: {UserId} 동작 {Action}", player.UserId, action);
                SendPartyResult(player, action, PartyResultCodes.Busy, "");
            }
        });
    }

    // ── 초대 ──────────────────────────────────────────────────

    private async Task InviteAsync(WorldPlayer player, string target)
    {
        target = target.Trim();
        if (target.Length == 0)
        {
            SendPartyResult(player, PartyActions.Invite, PartyResultCodes.NotFound, target);
            return;
        }

        if (string.Equals(target, player.ChatName, StringComparison.OrdinalIgnoreCase))
        {
            SendPartyResult(player, PartyActions.Invite, PartyResultCodes.Self, target);
            return;
        }

        if (player.PartyId is { } partyId && await _partyStore!.GetPartyAsync(partyId).ConfigureAwait(false) is { } party)
        {
            if (party.LeaderId != player.UserId)
            {
                SendPartyResult(player, PartyActions.Invite, PartyResultCodes.NotLeader, target);
                return;
            }

            if (party.Members.Count >= Party.MaxMembers)
            {
                SendPartyResult(player, PartyActions.Invite, PartyResultCodes.Full, target);
                return;
            }
        }

        var invite = new WorldPartyInvite(player.UserId, player.CharacterId, player.ChatName);
        var (code, name) = Players.FindByName(target) is { } local
            ? await OfferInviteAsync(local, invite).ConfigureAwait(false)
            : await AskInviteAsync(target, invite).ConfigureAwait(false);
        SendPartyResult(player, PartyActions.Invite, code, name);
    }

    /// <summary>이 서버의 그 이름 캐릭터에게 초대를 건다.</summary>
    private async Task<(byte Code, string Name)> OfferInviteAsync(WorldPlayer target, WorldPartyInvite invite)
    {
        if (target.UserId == invite.FromUserId)
        {
            return (PartyResultCodes.Self, target.ChatName);
        }

        if (target.PartyId is not null)
        {
            return (PartyResultCodes.AlreadyInParty, target.ChatName);
        }

        await _partyStore!.StoreInviteAsync(target.UserId, invite, Party.InviteLifetime).ConfigureAwait(false);
        Players.Send(target, new PartyInvited { FromId = invite.FromCharacterId, FromName = invite.FromName });
        return (PartyResultCodes.Ok, target.ChatName);
    }

    /// <summary>모든 서버에 묻는다 — 그 캐릭터가 있는 서버가 초대를 걸고 답한다. 아무도 답하지 않으면 없음.</summary>
    private async Task<(byte Code, string Name)> AskInviteAsync(string target, WorldPartyInvite invite)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<(byte, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _inviteAcks[requestId] = reply;
        try
        {
            await _bus.PublishAsync(null, new WorldBusMessage
            {
                Kind = WorldBusMessageKind.PartyInvite, RequestId = requestId, ReplyTo = ServerId,
                UserId = invite.FromUserId, Payload = invite.FromCharacterId, From = invite.FromName, To = target,
            }).ConfigureAwait(false);
            return await reply.Task.WaitAsync(Party.RequestTimeout, Time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (PartyResultCodes.NotFound, target);
        }
        finally
        {
            _inviteAcks.TryRemove(requestId, out _);
        }
    }

    private async Task RespondAsync(WorldPlayer player, string fromCharacterId, bool accept)
    {
        var invite = await _partyStore!.TakeInviteAsync(player.UserId, fromCharacterId).ConfigureAwait(false);
        if (invite is null)
        {
            SendPartyResult(player, PartyActions.Respond, PartyResultCodes.NoInvite, "");
            return;
        }

        if (!accept)
        {
            await NotifyAsync(invite.FromUserId, PartyActions.Invite, PartyResultCodes.Declined, player.ChatName).ConfigureAwait(false);
            SendPartyResult(player, PartyActions.Respond, PartyResultCodes.Ok, invite.FromName);
            return;
        }

        SendPartyResult(player, PartyActions.Respond, await JoinAsync(player, invite).ConfigureAwait(false), invite.FromName);
    }

    /// <summary>초대한 사람의 파티에 넣는다 — 파티가 없으면 초대한 사람을 파티장으로 새로 만든다.</summary>
    private async Task<byte> JoinAsync(WorldPlayer player, WorldPartyInvite invite)
    {
        var me = new WorldPartyMember(player.UserId, player.CharacterId, player.ChatName);
        for (var attempt = 0; attempt < PartyAttempts; attempt++)
        {
            if (await _partyStore!.FindPartyAsync(player.UserId).ConfigureAwait(false) is not null)
            {
                return PartyResultCodes.AlreadyInParty;
            }

            var partyId = await _partyStore.FindPartyAsync(invite.FromUserId).ConfigureAwait(false);
            if (partyId is null)
            {
                var party = new WorldParty
                {
                    PartyId = Guid.NewGuid().ToString("N"),
                    Version = 1,
                    LeaderId = invite.FromUserId,
                    LootRule = Party.DefaultLootRule,
                    Members = [new WorldPartyMember(invite.FromUserId, invite.FromCharacterId, invite.FromName), me],
                };
                if (await _partyStore.WritePartyAsync(party, 0, [invite.FromUserId, player.UserId], []).ConfigureAwait(false) == PartyWriteResult.Ok)
                {
                    await PartyChangedAsync(party.PartyId, party.Version, party, [], PartyActions.Respond).ConfigureAwait(false);
                    Logger.LogInformation("파티 만듦: {Party} 파티장 {Leader} + {UserId}", party.PartyId, invite.FromUserId, player.UserId);
                    return PartyResultCodes.Ok;
                }

                continue; // 그 사이 누가 파티에 들어갔다 — 다시 본다
            }

            var current = await _partyStore.GetPartyAsync(partyId).ConfigureAwait(false);
            if (current is null)
            {
                continue;
            }

            if (current.LeaderId != invite.FromUserId)
            {
                return PartyResultCodes.NotLeader;
            }

            if (current.Members.Count >= Party.MaxMembers)
            {
                return PartyResultCodes.Full;
            }

            var next = current.Copy();
            next.Version = current.Version + 1;
            next.Members.Add(me);
            switch (await _partyStore.WritePartyAsync(next, current.Version, [player.UserId], []).ConfigureAwait(false))
            {
                case PartyWriteResult.Ok:
                    await PartyChangedAsync(next.PartyId, next.Version, next, [], PartyActions.Respond).ConfigureAwait(false);
                    return PartyResultCodes.Ok;
                case PartyWriteResult.Taken:
                    return PartyResultCodes.AlreadyInParty;
            }
        }

        return PartyResultCodes.Busy;
    }

    // ── 떠남 · 강퇴 · 위임 · 분배 ──────────────────────────────

    /// <summary>파티를 떠난다 (파티장이면 다음 사람이 파티장, 한 명만 남으면 해산).</summary>
    private async Task<byte> LeavePartyAsync(string userId, string? knownPartyId, byte action)
    {
        var partyId = knownPartyId ?? await _partyStore!.FindPartyAsync(userId).ConfigureAwait(false);
        if (partyId is null)
        {
            return PartyResultCodes.NotInParty;
        }

        return await MutateAsync(partyId, action, current => current.Member(userId) is null ? (PartyResultCodes.NotInParty, null, []) : Without(current, userId)).ConfigureAwait(false);
    }

    private async Task LeaderChangeAsync(WorldPlayer player, byte action, string memberId, byte rule)
    {
        if (player.PartyId is not { } partyId)
        {
            SendPartyResult(player, action, PartyResultCodes.NotInParty, "");
            return;
        }

        var name = "";
        var code = await MutateAsync(partyId, action, current =>
        {
            if (current.Member(player.UserId) is null)
            {
                return (PartyResultCodes.NotInParty, null, []);
            }

            if (current.LeaderId != player.UserId)
            {
                return (PartyResultCodes.NotLeader, null, []);
            }

            if (action == PartyActions.LootRule)
            {
                if (!PartyLootRules.IsValid(rule))
                {
                    return (PartyResultCodes.InvalidRule, null, []);
                }

                var looted = current.Copy();
                looted.LootRule = rule;
                return (PartyResultCodes.Ok, looted, []);
            }

            if (current.MemberByCharacter(memberId) is not { } target)
            {
                return (PartyResultCodes.NotFound, null, []);
            }

            name = target.Name;
            if (target.UserId == player.UserId)
            {
                return (PartyResultCodes.Self, null, []);
            }

            if (action == PartyActions.Kick)
            {
                return Without(current, target.UserId);
            }

            var promoted = current.Copy();
            promoted.LeaderId = target.UserId;
            return (PartyResultCodes.Ok, promoted, []);
        }).ConfigureAwait(false);
        SendPartyResult(player, action, code, name);
    }

    /// <summary>한 명을 뺀 파티 (둘이었으면 해산 = null).</summary>
    private static (byte Code, WorldParty? Next, string[] Left) Without(WorldParty current, string userId)
    {
        if (current.Members.Count <= 2)
        {
            return (PartyResultCodes.Ok, null, [.. current.Members.Select(m => m.UserId)]);
        }

        var next = current.Copy();
        next.Members.RemoveAll(m => m.UserId == userId);
        if (next.LeaderId == userId)
        {
            next.LeaderId = next.Members[0].UserId;
        }

        return (PartyResultCodes.Ok, next, [userId]);
    }

    /// <summary>
    /// 저장소의 파티를 읽어 바꾸고 쓴다 — 다른 서버가 먼저 바꿨으면 다시 읽어 다시 (<see cref="PartyAttempts"/> 번).
    /// <paramref name="change"/> 가 Next = null 을 주면 해산 (Left = 모두).
    /// </summary>
    private async Task<byte> MutateAsync(string partyId, byte action, Func<WorldParty, (byte Code, WorldParty? Next, string[] Left)> change)
    {
        for (var attempt = 0; attempt < PartyAttempts; attempt++)
        {
            var current = await _partyStore!.GetPartyAsync(partyId).ConfigureAwait(false);
            if (current is null)
            {
                return PartyResultCodes.NotInParty;
            }

            var (code, next, left) = change(current);
            if (code != PartyResultCodes.Ok)
            {
                return code;
            }

            if (next is null)
            {
                if (await _partyStore.DeletePartyAsync(partyId, current.Version, left).ConfigureAwait(false))
                {
                    await PartyChangedAsync(partyId, current.Version + 1, null, left, action).ConfigureAwait(false);
                    Logger.LogInformation("파티 해산: {Party}", partyId);
                    return PartyResultCodes.Ok;
                }

                continue;
            }

            next.Version = current.Version + 1;
            if (await _partyStore.WritePartyAsync(next, current.Version, [], left).ConfigureAwait(false) == PartyWriteResult.Ok)
            {
                await PartyChangedAsync(partyId, next.Version, next, left, action).ConfigureAwait(false);
                return PartyResultCodes.Ok;
            }
        }

        return PartyResultCodes.Busy;
    }

    /// <summary>로그아웃 (유예 끝 · 제재): 파티를 떠난다. 실패는 기록만 (파티원이 강퇴할 수 있다).</summary>
    protected internal override async Task OnLogoutAsync(WorldPlayer player)
    {
        if (_partyStore is null)
        {
            return;
        }

        try
        {
            await LeavePartyAsync(player.UserId, null, PartyActions.Leave).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "로그아웃하며 파티를 떠나지 못했다: {UserId}", player.UserId);
        }
    }

    // ── 바뀐 파티 알리기 ───────────────────────────────────────

    /// <summary>이 서버에 먼저 반영하고 파티원(빠진 사람 포함)이 있는 서버에 알린다.</summary>
    private async Task PartyChangedAsync(string partyId, long version, WorldParty? party, IReadOnlyList<string> left, byte action)
    {
        ApplyPartyChange(partyId, version, party, left, action);
        var remote = (party?.Members.Select(m => m.UserId) ?? []).Concat(left).Where(u => !Players.Contains(u)).Distinct().ToList();
        await _router.SendAsync(partyId, remote, new WorldBusMessage
        {
            Kind = WorldBusMessageKind.PartyChanged, ReplyTo = ServerId, PartyId = partyId, Version = version, Action = action,
            Payload = party is null ? "" : JsonSerializer.Serialize(party, PartyJson), Users = left,
        }).ConfigureAwait(false);
    }

    /// <summary>이 서버에 파티원이 더 없는 파티 기록을 치운다 (버전은 잠시 뒤에 — <see cref="WorldVersionMap"/>).</summary>
    protected internal override void Housekeep()
    {
        lock (_partyGate)
        {
            var local = Players.All.Select(p => p.PartyId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var partyId in _partyVersions.Sweep(local.Contains))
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
    private void ApplyPartyChange(string partyId, long version, WorldParty? party, IReadOnlyList<string> left, byte action)
    {
        lock (_partyGate)
        {
            if (_partyVersions.TryGet(partyId, out var seen) && seen >= version)
            {
                return;
            }

            _partyVersions.Set(partyId, version);
            var local = false;
            if (party is not null)
            {
                var state = StateOf(party);
                foreach (var member in party.Members)
                {
                    if (Players.TryGet(member.UserId, out var player))
                    {
                        local = true;
                        AttachParty(player, partyId);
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
                    DetachParty(player);
                    Players.Send(player, new PartyState());
                    if (action == PartyActions.Kick && party is not null && party.Member(userId) is null)
                    {
                        SendPartyResult(player, PartyActions.Kick, PartyResultCodes.Ok, "");
                    }
                }
            }
        }
    }

    /// <summary>입장 · 다른 서버에서 옮겨 옴: 저장소에서 파티를 찾아 붙이고 <c>PartyState</c> 를 보낸다.</summary>
    private async Task LoadPartyAsync(WorldPlayer player)
    {
        if (_partyStore is null)
        {
            return;
        }

        try
        {
            if (await _partyStore.FindPartyAsync(player.UserId).ConfigureAwait(false) is not { } partyId
                || await _partyStore.GetPartyAsync(partyId).ConfigureAwait(false) is not { } party
                || party.Member(player.UserId) is null)
            {
                return;
            }

            lock (_partyGate)
            {
                if (!Players.TryGet(player.UserId, out var current) || current != player)
                {
                    return;
                }

                if (!_partyVersions.TryGet(partyId, out var seen) || seen <= party.Version)
                {
                    _partyVersions.Set(partyId, party.Version);
                    _parties[partyId] = party;
                }
                else if (!_parties.TryGetValue(partyId, out var latest) || latest.Member(player.UserId) is null)
                {
                    return; // 읽는 사이 해산했거나 빠졌다
                }

                AttachParty(player, partyId);
                Players.Send(player, StateOf(_parties[partyId]));
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "파티를 읽지 못했다: {UserId}", player.UserId);
        }
    }

    private void AttachParty(WorldPlayer player, string partyId)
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

    private void DetachParty(WorldPlayer player)
    {
        player.PartyId = null;
        player.Link = null;
        Players.Zones.SetParty(player.Session.Id, null);
    }

    /// <summary>존에 다시 들어간 뒤 (같은 서버 존 이동 · 제자리) 파티 연결을 새 존에 다시 건다.</summary>
    protected internal override void OnZoneChanged(WorldPlayer player)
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

    // ── 위치 · HP ─────────────────────────────────────────────

    /// <summary>파티원이 있는 서버를 다시 찾는 간격 — 위치 · HP 는 계속 다시 보내므로 옮긴 직후 잠깐 빠져도 된다.</summary>
    private static readonly TimeSpan VitalsRouteLifetime = TimeSpan.FromSeconds(2);

    /// <summary>사용자 ID → 있는 서버. 위치 · HP 루프만 쓴다.</summary>
    private readonly Dictionary<string, (string? Server, DateTimeOffset Until)> _vitalsRoutes = new(StringComparer.Ordinal);

    private sealed record VitalsEntry(string PartyId, string UserId, string CharacterId, int Level, ushort MapId, ushort Channel, uint Instance, uint EntityId, float X, float Z, byte HpPct, bool Dead);

    protected internal override async Task RunAsync(CancellationToken stopping)
    {
        if (_partyStore is null)
        {
            return;
        }

        using var timer = new PeriodicTimer(Party.VitalsInterval, Time);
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
                    Logger.LogWarning(ex, "파티원 위치 · HP 를 보내지 못했다");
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
        var now = Time.GetUtcNow();
        foreach (var expired in _vitalsRoutes.Where(r => r.Value.Until <= now).Select(r => r.Key).ToList())
        {
            _vitalsRoutes.Remove(expired);
        }

        Dictionary<string, List<VitalsEntry>>? remote = null;
        foreach (var group in entries.GroupBy(e => e.PartyId))
        {
            if (!_parties.TryGetValue(group.Key, out var party))
            {
                continue;
            }

            var servers = new HashSet<string>(StringComparer.Ordinal);
            foreach (var member in party.Members.Where(m => !Players.Contains(m.UserId)))
            {
                if (!_vitalsRoutes.TryGetValue(member.UserId, out var route))
                {
                    _vitalsRoutes[member.UserId] = route = (await _router.LocateAsync(member.UserId).ConfigureAwait(false), now + VitalsRouteLifetime);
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
            await _bus.PublishAsync(server, new WorldBusMessage { Kind = WorldBusMessageKind.PartyVitals, ReplyTo = ServerId, Payload = JsonSerializer.Serialize(batch, PartyJson) }).ConfigureAwait(false);
        }
    }

    /// <summary>이 서버의 파티원에게 (자기 것은 빼고).</summary>
    private void DeliverVitals(List<VitalsEntry> entries)
    {
        foreach (var group in entries.GroupBy(e => e.PartyId))
        {
            if (!_parties.TryGetValue(group.Key, out var party))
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

    // ── 파티 채팅 ─────────────────────────────────────────────

    /// <summary>파티 채팅 (필터를 거친 뒤): 이 서버의 파티원에게 바로, 다른 서버에 파티원이 있으면 백플레인으로. 파티가 없으면 false.</summary>
    public bool SendPartyChat(long sessionId, string speaker, string text)
    {
        if (!Players.TryGetBySession(sessionId, out var player) || player.PartyId is not { } partyId || !_parties.TryGetValue(partyId, out var party))
        {
            return false;
        }

        DeliverPartyChat(party, speaker, text);
        _ = _router.SendAsync(partyId, party.Members.Select(m => m.UserId).Where(u => !Players.Contains(u)).ToList(),
            new WorldBusMessage { Kind = WorldBusMessageKind.PartyChat, ReplyTo = ServerId, PartyId = partyId, From = speaker, Text = text });
        return true;
    }

    private void DeliverPartyChat(WorldParty party, string speaker, string text)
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

    private async Task OnInviteAskedAsync(WorldBusMessage message)
    {
        if (_partyStore is not null && message.ReplyTo != ServerId && Players.FindByName(message.To) is { } target && !string.IsNullOrEmpty(message.ReplyTo))
        {
            var (code, name) = await OfferInviteAsync(target, new WorldPartyInvite(message.UserId, message.Payload, message.From)).ConfigureAwait(false);
            await _bus.PublishAsync(message.ReplyTo, new WorldBusMessage { Kind = WorldBusMessageKind.PartyInviteAck, RequestId = message.RequestId, Code = code, To = name }).ConfigureAwait(false);
        }
    }

    private void OnPartyBusMessage(WorldBusMessage message)
    {
        if (message.ReplyTo == ServerId)
        {
            return; // 보낸 서버는 이미 자기 쪽에 반영했다
        }

        switch (message.Kind)
        {
            case WorldBusMessageKind.PartyChanged:
                var party = message.Payload.Length == 0 ? null : JsonSerializer.Deserialize<WorldParty>(message.Payload, PartyJson);
                ApplyPartyChange(message.PartyId, message.Version, party, message.Users ?? [], message.Action);
                break;

            case WorldBusMessageKind.PartyChat:
                if (_parties.TryGetValue(message.PartyId, out var chatParty))
                {
                    DeliverPartyChat(chatParty, message.From, message.Text);
                }

                break;

            case WorldBusMessageKind.PartyVitals:
                if (JsonSerializer.Deserialize<List<VitalsEntry>>(message.Payload, PartyJson) is { Count: > 0 } entries)
                {
                    DeliverVitals(entries);
                }

                break;

            case WorldBusMessageKind.PartyNotice:
                if (Players.TryGet(message.UserId, out var noticed))
                {
                    SendPartyResult(noticed, message.Action, message.Code, message.From);
                }

                break;
        }
    }

    // ── 보내기 ────────────────────────────────────────────────

    /// <summary>그 사용자에게 <c>PartyResult</c> 알림 (이 서버에 없으면 있는 서버에).</summary>
    private async Task NotifyAsync(string userId, byte action, byte code, string name)
    {
        if (Players.TryGet(userId, out var player))
        {
            SendPartyResult(player, action, code, name);
            return;
        }

        await _router.SendAsync(userId, [userId], new WorldBusMessage { Kind = WorldBusMessageKind.PartyNotice, ReplyTo = ServerId, UserId = userId, Action = action, Code = code, From = name }).ConfigureAwait(false);
    }

    internal void SendPartyResult(WorldPlayer player, byte action, byte code, string name)
        => Players.Send(player, new PartyResult { Action = action, Code = code, Name = name });

    // ── 보상 나누기 ──

    /// <summary>경험치 · 분배를 나눌 사람: 잡은 사람 + 존이 고른 근처 파티원 (같은 파티 · 캐릭터를 읽은 사람).</summary>
    internal List<WorldPlayer> SharingGroup(WorldPlayer killer, IReadOnlyList<long> shares)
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
    internal bool IsRoundRobin(WorldPlayer player) => player.PartyId is { } id && _parties.TryGetValue(id, out var party) && party.LootRule == PartyLootRules.RoundRobin;

    /// <summary>그 파티의 다음 차례 (0부터). 차례는 서버마다 센다.</summary>
    internal uint NextLootTurn(WorldPlayer player) => _lootTurns.AddOrUpdate(player.PartyId ?? "", 0, static (_, turn) => turn + 1);
}

internal static class WorldPartyPlayerExtensions
{
    private sealed class Membership
    {
        public volatile string? PartyId;
        public volatile PartyLink? Link;
    }

    extension(WorldPlayer player)
    {
        /// <summary>파티 ID (없으면 null).</summary>
        internal string? PartyId { get => player.State<Membership>().PartyId; set => player.State<Membership>().PartyId = value; }

        /// <summary>존과의 파티 연결 (파티가 있을 때).</summary>
        internal PartyLink? Link { get => player.State<Membership>().Link; set => player.State<Membership>().Link = value; }
    }
}
