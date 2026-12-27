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
    private readonly WorldFeatureContext _context = context;
    private Parts? _parts;

    /// <summary>파티를 쓸 때만 있다 (파티 저장소가 있어야 한다).</summary>
    private sealed record Parts(IWorldPartyStore Store, WorldPartyRoster Roster, WorldPartyVitals Vitals, WorldPartyInvites Invites);

    private WorldPartyOptions Party => Options.Party;

    private IWorldPartyStore Store => _parts!.Store;

    private WorldPartyRoster Roster => _parts!.Roster;

    private WorldPartyInvites Invites => _parts!.Invites;

    /// <inheritdoc cref="WorldPartyRoster.Of"/>
    public WorldParty? PartyOf(string userId) => _parts?.Roster.Of(userId);

    private Parts? Build()
    {
        if (parties is not { } store)
        {
            return null;
        }

        var roster = new WorldPartyRoster(_context, store, router, Logger);
        return new Parts(store, roster, new WorldPartyVitals(_context, roster, bus, router, Logger), new WorldPartyInvites(_context, bus, router, store, roster, JoinAsync));
    }

    // ── 클라이언트 요청 (I/O 스레드 — 기다리지 않는다) ──────────────

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        _parts = Build();
        registry.On<PartyInvite>((player, message) => Run(player, PartyActions.Invite, p => Invites.InviteAsync(p, message.Target)));
        registry.On<PartyRespond>((player, message) => Run(player, PartyActions.Respond, p => Invites.RespondAsync(p, message.From, message.Accept)));
        registry.On<PartyLeave>((player, _) => Run(player, PartyActions.Leave,
            async p => Roster.SendResult(p, PartyActions.Leave, await LeavePartyAsync(p.UserId, p.PartyId, PartyActions.Leave).ConfigureAwait(false), "")));
        registry.On<PartyKick>((player, message) => Run(player, PartyActions.Kick, p => LeaderChangeAsync(p, PartyActions.Kick, message.MemberId, 0)));
        registry.On<PartyPromote>((player, message) => Run(player, PartyActions.Promote, p => LeaderChangeAsync(p, PartyActions.Promote, message.MemberId, 0)));
        registry.On<PartySetLoot>((player, message) => Run(player, PartyActions.LootRule, p => LeaderChangeAsync(p, PartyActions.LootRule, "", message.Rule)));
        if (_parts is { } parts)
        {
            parts.Roster.Register(registry);
            parts.Vitals.Register(registry);
            parts.Invites.Register(registry);
        }
    }

    protected internal override void OnEntered(WorldPlayer player) => _ = _parts?.Roster.LoadAsync(player);

    /// <summary>새 세션에 파티를 다시.</summary>
    protected internal override void OnReattached(WorldPlayer player) => _ = _parts?.Roster.LoadAsync(player);

    private void Run(WorldPlayer player, byte action, Func<WorldPlayer, Task> work)
    {
        if (_parts is null)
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
                Roster.SendResult(player, action, PartyResultCodes.Busy, "");
            }
        });
    }

    // ── 들어옴 ────────────────────────────────────────────────

    /// <summary>초대한 사람의 파티에 넣는다 — 파티가 없으면 초대한 사람을 파티장으로 새로 만든다.</summary>
    private async Task<byte> JoinAsync(WorldPlayer player, WorldPartyInvite invite)
    {
        var me = new WorldPartyMember(player.UserId, player.CharacterId, player.ChatName);
        for (var attempt = 0; attempt < PartyAttempts; attempt++)
        {
            if (await Store.FindPartyAsync(player.UserId).ConfigureAwait(false) is not null)
            {
                return PartyResultCodes.AlreadyInParty;
            }

            var partyId = await Store.FindPartyAsync(invite.FromUserId).ConfigureAwait(false);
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
                if (await Store.WritePartyAsync(party, 0, [invite.FromUserId, player.UserId], []).ConfigureAwait(false) == PartyWriteResult.Ok)
                {
                    await Roster.ChangedAsync(party.PartyId, party.Version, party, [], PartyActions.Respond).ConfigureAwait(false);
                    Logger.LogInformation("파티 만듦: {Party} 파티장 {Leader} + {UserId}", party.PartyId, invite.FromUserId, player.UserId);
                    return PartyResultCodes.Ok;
                }

                continue; // 그 사이 누가 파티에 들어갔다 — 다시 본다
            }

            var current = await Store.GetPartyAsync(partyId).ConfigureAwait(false);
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
            switch (await Store.WritePartyAsync(next, current.Version, [player.UserId], []).ConfigureAwait(false))
            {
                case PartyWriteResult.Ok:
                    await Roster.ChangedAsync(next.PartyId, next.Version, next, [], PartyActions.Respond).ConfigureAwait(false);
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
        var partyId = knownPartyId ?? await Store.FindPartyAsync(userId).ConfigureAwait(false);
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
            Roster.SendResult(player, action, PartyResultCodes.NotInParty, "");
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
        Roster.SendResult(player, action, code, name);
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
            var current = await Store.GetPartyAsync(partyId).ConfigureAwait(false);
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
                if (await Store.DeletePartyAsync(partyId, current.Version, left).ConfigureAwait(false))
                {
                    await Roster.ChangedAsync(partyId, current.Version + 1, null, left, action).ConfigureAwait(false);
                    Logger.LogInformation("파티 해산: {Party}", partyId);
                    return PartyResultCodes.Ok;
                }

                continue;
            }

            next.Version = current.Version + 1;
            if (await Store.WritePartyAsync(next, current.Version, [], left).ConfigureAwait(false) == PartyWriteResult.Ok)
            {
                await Roster.ChangedAsync(partyId, next.Version, next, left, action).ConfigureAwait(false);
                return PartyResultCodes.Ok;
            }
        }

        return PartyResultCodes.Busy;
    }

    /// <summary>로그아웃 (유예 끝 · 제재): 파티를 떠난다. 실패는 기록만 (파티원이 강퇴할 수 있다).</summary>
    protected internal override async Task OnLogoutAsync(WorldPlayer player)
    {
        if (_parts is null)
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

    // ── 나머지는 나눈 곳에 ─────────────────────────────────────

    protected internal override void OnZoneChanged(WorldPlayer player) => _parts?.Roster.Reattach(player);

    protected internal override void Housekeep() => _parts?.Roster.Sweep();

    protected internal override Task RunAsync(CancellationToken stopping) => _parts?.Vitals.RunAsync(stopping) ?? Task.CompletedTask;

    /// <inheritdoc cref="WorldPartyRoster.Chat"/>
    public bool SendPartyChat(long sessionId, string speaker, string text) => _parts?.Roster.Chat(sessionId, speaker, text) ?? false;

    /// <inheritdoc cref="WorldPartyRoster.SharingGroup"/>
    internal List<WorldPlayer> SharingGroup(WorldPlayer killer, IReadOnlyList<long> shares) => _parts?.Roster.SharingGroup(killer, shares) ?? [killer];

    /// <inheritdoc cref="WorldPartyRoster.IsRoundRobin"/>
    internal bool IsRoundRobin(WorldPlayer player) => _parts?.Roster.IsRoundRobin(player) ?? false;

    /// <inheritdoc cref="WorldPartyRoster.NextLootTurn"/>
    internal uint NextLootTurn(WorldPlayer player) => _parts?.Roster.NextLootTurn(player) ?? 0;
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
