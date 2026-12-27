using Microsoft.Extensions.Logging;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Guild;

/// <summary>
/// 길드 (M9, docs/MMORPG_SERVER_DESIGN.md §10). 원본은 길드 저장소(<see cref="IWorldGuildStore"/> — DB), 서버는 자기 길드원이 있는 길드만 들고 있다.
/// <list type="bullet">
/// <item>바꾸기(만들기 · 수락 · 떠남 · 강퇴 · 등급 · 넘기기 · 해산)는 그 요청을 받은 서버가 저장소에 버전을 확인하며 쓰고(충돌하면 다시 읽고 다시), 길드원이 있는 서버마다 <c>GuildChanged</c> — 각 서버가 자기 길드원에게 <c>GuildState</c></item>
/// <item>초대는 이름으로: 이 서버에 없으면 모든 서버에 묻는다 (파티와 같다). 초대는 받은 사람의 서버 메모리에 <see cref="WorldGuildOptions.InviteLifetime"/> 동안 · 한 번만</item>
/// <item>접속 상태: <c>GuildState</c> 를 보낼 때 월드 세션 잠금(계정 단위 — 잠금의 캐릭터가 그 길드원이면 접속)으로 정하고, 그 뒤로는 입장 · 로그아웃 때 <c>GuildPresence</c></item>
/// <item>금고: 원장 소유자 <c>guild:{길드 ID}</c> — 넣기(캐릭터 → 길드) · 꺼내기(길드 → 캐릭터)는 원장 작업 하나(여러 소유자), 참조 ID 로 한 번만. 잔액이 정본이라 서버 여러 대가 동시에 꺼내도 0 아래로 가지 않는다</item>
/// <item>만들기 비용: 길드를 먼저 쓰고(이름을 잡는다) 원장에서 비용을 뺀다 — 모자라면 길드를 지운다</item>
/// </list>
/// </summary>
public sealed class WorldGuildFeature(
    WorldFeatureContext context, WorldInventory inventory, IWorldBus bus, IWorldSessionStore sessions, WorldUserRouter router, ILogger<WorldGuildFeature> logger, IWorldGuildStore? guilds = null)
    : WorldFeature(context, logger)
{
    private const int GuildAttempts = 8;
    private readonly WorldFeatureContext _context = context;
    private readonly WorldInventory _inventory = inventory;
    private Parts? _parts;

    /// <summary>길드를 쓸 때만 있다 (저장 · 길드 저장소가 있어야 한다).</summary>
    private sealed record Parts(IWorldGuildStore Store, WorldGuildRoster Roster, WorldGuildBank Bank, WorldGuildInvites Invites);

    private WorldGuildOptions GuildOptions => Options.Guild;

    private IWorldGuildStore Store => _parts!.Store;

    private WorldGuildRoster Roster => _parts!.Roster;

    private WorldGuildBank Bank => _parts!.Bank;

    private WorldGuildInvites Invites => _parts!.Invites;

    /// <inheritdoc cref="WorldGuildRoster.Of"/>
    public WorldGuild? GuildOf(string userId) => _parts?.Roster.Of(userId);

    /// <summary>길드가 바뀌었다 (이 서버가 쓴 것만 — 길드 ID, 동작 <see cref="GuildActions"/>). 통계 · 로그용.</summary>
    public event Action<string, byte>? Changed;

    /// <summary>길드 금고가 바뀌었다 (이 서버가 반영한 것만 — 길드 ID, 바뀐 양, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, long, double>? BankChanged;

    private Parts? Build()
    {
        if (Persistence is not { } persistence || guilds is not { } store)
        {
            return null;
        }

        var roster = new WorldGuildRoster(_context, persistence, store, sessions, router, Logger);
        var bank = new WorldGuildBank(_context, persistence, _inventory, store, roster, Logger);
        roster.Changed += (guildId, action) => Changed?.Invoke(guildId, action);
        bank.Changed += (guildId, delta, elapsed) => BankChanged?.Invoke(guildId, delta, elapsed);
        return new Parts(store, roster, bank, new WorldGuildInvites(_context, bus, router, store, roster, JoinGuildAsync));
    }

    // ── 클라이언트 요청 (I/O 스레드 — 기다리지 않는다) ──────────────

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        _parts = Build();
        registry.On<GuildCreate>((player, message) => Run(player, GuildActions.Create, p => CreateGuildAsync(p, message.Name)));
        registry.On<GuildInvite>((player, message) => Run(player, GuildActions.Invite, p => Invites.InviteAsync(p, message.Target)));
        registry.On<GuildRespond>((player, message) => Run(player, GuildActions.Respond, p => Invites.RespondAsync(p, message.GuildId, message.Accept)));
        registry.On<GuildLeave>((player, _) => Run(player, GuildActions.Leave,
            async p => Roster.SendResult(p, GuildActions.Leave, await LeaveGuildAsync(p).ConfigureAwait(false), "")));
        registry.On<GuildKick>((player, message) => Run(player, GuildActions.Kick, p => ManageGuildAsync(p, GuildActions.Kick, message.MemberId, 0)));
        registry.On<GuildSetRank>((player, message) => Run(player, GuildActions.SetRank, p => ManageGuildAsync(p, GuildActions.SetRank, message.MemberId, message.Rank)));
        registry.On<GuildTransfer>((player, message) => Run(player, GuildActions.Transfer, p => ManageGuildAsync(p, GuildActions.Transfer, message.MemberId, 0)));
        registry.On<GuildDisband>((player, _) => Run(player, GuildActions.Disband,
            async p => Roster.SendResult(p, GuildActions.Disband, await DisbandGuildAsync(p).ConfigureAwait(false), "")));
        registry.On<GuildDeposit>((player, message) => Run(player, GuildActions.Deposit, p => Bank.MoveAsync(p, GuildActions.Deposit, message.Gold)));
        registry.On<GuildWithdraw>((player, message) => Run(player, GuildActions.Withdraw, p => Bank.MoveAsync(p, GuildActions.Withdraw, message.Gold)));
        _parts?.Roster.Register(registry);
        _parts?.Invites.Register(registry);
    }

    protected internal override void OnEntered(WorldPlayer player) => _ = _parts?.Roster.LoadAsync(player, announce: true);

    protected internal override void OnReattached(WorldPlayer player) => _ = _parts?.Roster.LoadAsync(player, announce: false);

    private void Run(WorldPlayer player, byte action, Func<WorldPlayer, Task> work)
    {
        if (_parts is null || player.Character is null)
        {
            Players.Send(player, new GuildResult { Action = action, Code = GuildResultCodes.Unavailable, Name = "" });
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
                Logger.LogWarning(ex, "길드 요청 실패: {UserId} 동작 {Action}", player.UserId, action);
                Roster.SendResult(player, action, GuildResultCodes.Busy, "");
            }
        });
    }

    // ── 만들기 ────────────────────────────────────────────────

    private async Task CreateGuildAsync(WorldPlayer player, string name)
    {
        name = name.Trim();
        if (!GuildOptions.IsValidName(name))
        {
            Roster.SendResult(player, GuildActions.Create, GuildResultCodes.InvalidName, name);
            return;
        }

        if (await Store.FindAsync(player.CharacterId).ConfigureAwait(false) is not null)
        {
            Roster.SendResult(player, GuildActions.Create, GuildResultCodes.AlreadyInGuild, name);
            return;
        }

        var cost = GuildOptions.CreateCost;
        var available = _inventory.AvailableGold(player);
        if (cost > 0 && available is null)
        {
            Roster.SendResult(player, GuildActions.Create, GuildResultCodes.Loading, name);
            return;
        }

        if (cost > 0 && available < cost)
        {
            Roster.SendResult(player, GuildActions.Create, GuildResultCodes.NotEnoughGold, name);
            return;
        }

        var guild = new WorldGuild
        {
            GuildId = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = 1,
            Members = [new WorldGuildMember(player.CharacterId, player.UserId, player.ChatName, GuildRanks.Master)],
        };
        switch (await Store.CreateAsync(guild).ConfigureAwait(false))
        {
            case GuildCreateResult.NameTaken:
                Roster.SendResult(player, GuildActions.Create, GuildResultCodes.NameTaken, name);
                return;
            case GuildCreateResult.AlreadyInGuild:
                Roster.SendResult(player, GuildActions.Create, GuildResultCodes.AlreadyInGuild, name);
                return;
        }

        if (cost > 0)
        {
            // 이름을 잡은 뒤 비용을 낸다 — 모자라거나 실패하면 길드를 지운다 (참조 ID = 길드 ID, 다시 보내도 한 번만)
            var code = await Bank.PayAsync(player, $"{player.CharacterId}:guild-create:{guild.GuildId}", () => Persistence!.Economy.ChangeAsync(
                player.CharacterId, WorldLedgerReasons.Guild, $"{player.CharacterId}:guild-create:{guild.GuildId}", [AssetChange.Currency(Persistence.Options.GoldCode, -cost)])).ConfigureAwait(false);
            if (code != GuildResultCodes.Ok)
            {
                await Store.DeleteAsync(guild.GuildId, guild.Version).ConfigureAwait(false);
                Roster.SendResult(player, GuildActions.Create, code, name);
                return;
            }

            lock (player)
            {
                player.Bag.WalletGold -= cost;
            }

            _inventory.SendInventory(player);
        }

        await Roster.ChangedAsync(guild.GuildId, guild.Version, guild, [], GuildActions.Create).ConfigureAwait(false);
        Logger.LogInformation("길드 만듦: {Guild} {Name} 길드장 {Character}", guild.GuildId, name, player.CharacterId);
        Roster.SendResult(player, GuildActions.Create, GuildResultCodes.Ok, name);
    }

    /// <summary>
    /// 버전 충돌 뒤 잠깐 쉰다 (10~40ms × 몇 번째, 무작위) — 같은 길드에 동시에 여럿이 쓰면(길드원 아홉이 한꺼번에 수락 등) 쉬지 않고 다시 읽을 때
    /// 같은 쪽끼리 계속 부딪혀 시도를 다 쓴다 (봇 1,000 부하에서 수락 48건이 Busy 였다). 엇갈려 다시 하면 차례로 들어간다.
    /// </summary>
    private static Task BackOffAsync(int attempt)
        => Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 40) * (attempt + 1)));

    // ── 들어옴 ────────────────────────────────────────────────

    private async Task<byte> JoinGuildAsync(WorldPlayer player, string guildId)
    {
        var me = new WorldGuildMember(player.CharacterId, player.UserId, player.ChatName, GuildRanks.Member);
        for (var attempt = 0; attempt < GuildAttempts; attempt++)
        {
            if (await Store.FindAsync(player.CharacterId).ConfigureAwait(false) is not null)
            {
                return GuildResultCodes.AlreadyInGuild;
            }

            if (await Store.GetAsync(guildId).ConfigureAwait(false) is not { } current)
            {
                return GuildResultCodes.NotFound; // 그 사이 해산했다
            }

            if (current.Members.Count >= GuildOptions.MaxMembers)
            {
                return GuildResultCodes.Full;
            }

            var next = current.Copy();
            next.Version = current.Version + 1;
            next.Members.Add(me);
            switch (await Store.WriteAsync(next, current.Version).ConfigureAwait(false))
            {
                case GuildWriteResult.Ok:
                    await Roster.ChangedAsync(guildId, next.Version, next, [], GuildActions.Respond).ConfigureAwait(false);
                    return GuildResultCodes.Ok;
                case GuildWriteResult.Taken:
                    return GuildResultCodes.AlreadyInGuild;
            }
        }

        return GuildResultCodes.Busy;
    }

    // ── 떠남 · 강퇴 · 등급 · 넘기기 · 해산 ─────────────────────

    private async Task<byte> LeaveGuildAsync(WorldPlayer player)
    {
        if (await Roster.IdOfAsync(player).ConfigureAwait(false) is not { } guildId)
        {
            return GuildResultCodes.NotInGuild;
        }

        var alone = false;
        var code = await MutateGuildAsync(guildId, GuildActions.Leave, current =>
        {
            if (current.Member(player.CharacterId) is not { } me)
            {
                return (GuildResultCodes.NotInGuild, null, []);
            }

            if (me.Rank == GuildRanks.Master)
            {
                if (current.Members.Count > 1)
                {
                    return (GuildResultCodes.MasterMustTransfer, null, []);
                }

                alone = true; // 혼자 남은 길드장 — 해산과 같다 (금고를 먼저 본다)
                return (GuildResultCodes.Ok, null, [player.CharacterId]);
            }

            var next = current.Copy();
            next.Members.RemoveAll(m => m.CharacterId == player.CharacterId);
            return (GuildResultCodes.Ok, next, [player.CharacterId]);
        }, bankMustBeEmpty: true).ConfigureAwait(false);
        return alone && code == GuildResultCodes.Ok ? GuildResultCodes.Ok : code;
    }

    private async Task<byte> DisbandGuildAsync(WorldPlayer player)
    {
        if (await Roster.IdOfAsync(player).ConfigureAwait(false) is not { } guildId)
        {
            return GuildResultCodes.NotInGuild;
        }

        return await MutateGuildAsync(guildId, GuildActions.Disband, current =>
        {
            if (current.Member(player.CharacterId) is not { } me)
            {
                return (GuildResultCodes.NotInGuild, null, []);
            }

            return me.Rank != GuildRanks.Master
                ? (GuildResultCodes.NoPermission, null, [])
                : (GuildResultCodes.Ok, null, [.. current.Members.Select(m => m.CharacterId)]);
        }, bankMustBeEmpty: true).ConfigureAwait(false);
    }

    private async Task ManageGuildAsync(WorldPlayer player, byte action, string memberId, byte rank)
    {
        if (await Roster.IdOfAsync(player).ConfigureAwait(false) is not { } guildId)
        {
            Roster.SendResult(player, action, GuildResultCodes.NotInGuild, "");
            return;
        }

        var name = "";
        var code = await MutateGuildAsync(guildId, action, current =>
        {
            if (current.Member(player.CharacterId) is not { } me)
            {
                return (GuildResultCodes.NotInGuild, null, []);
            }

            if (current.Member(memberId) is not { } target)
            {
                return (GuildResultCodes.NotFound, null, []);
            }

            name = target.Name;
            if (target.CharacterId == me.CharacterId)
            {
                return (GuildResultCodes.Self, null, []);
            }

            var next = current.Copy();
            switch (action)
            {
                case GuildActions.Kick:
                    // 자기보다 낮은 등급만 (길드장은 누구나, 간부는 길드원만)
                    if (me.Rank >= target.Rank || me.Rank > GuildRanks.Officer)
                    {
                        return (GuildResultCodes.NoPermission, null, []);
                    }

                    next.Members.RemoveAll(m => m.CharacterId == target.CharacterId);
                    return (GuildResultCodes.Ok, next, [target.CharacterId]);

                case GuildActions.SetRank:
                    if (me.Rank != GuildRanks.Master)
                    {
                        return (GuildResultCodes.NoPermission, null, []);
                    }

                    if (rank is not (GuildRanks.Officer or GuildRanks.Member))
                    {
                        return (GuildResultCodes.InvalidRank, null, []);
                    }

                    Replace(next, target with { Rank = rank });
                    return (GuildResultCodes.Ok, next, []);

                default: // 넘기기
                    if (me.Rank != GuildRanks.Master)
                    {
                        return (GuildResultCodes.NoPermission, null, []);
                    }

                    Replace(next, target with { Rank = GuildRanks.Master });
                    Replace(next, me with { Rank = GuildRanks.Officer });
                    return (GuildResultCodes.Ok, next, []);
            }
        }).ConfigureAwait(false);
        Roster.SendResult(player, action, code, name);
    }

    private static void Replace(WorldGuild guild, WorldGuildMember member)
    {
        var index = guild.Members.FindIndex(m => m.CharacterId == member.CharacterId);
        guild.Members[index] = member;
    }

    /// <summary>
    /// 저장소의 길드를 읽어 바꾸고 쓴다 — 다른 서버가 먼저 바꿨으면 다시 읽어 다시 (<see cref="GuildAttempts"/> 번).
    /// <paramref name="change"/> 가 Next = null 을 주면 해산 (Left = 모두). <paramref name="bankMustBeEmpty"/> 면 해산 전에 금고를 본다.
    /// </summary>
    private async Task<byte> MutateGuildAsync(string guildId, byte action, Func<WorldGuild, (byte Code, WorldGuild? Next, string[] Left)> change, bool bankMustBeEmpty = false)
    {
        for (var attempt = 0; attempt < GuildAttempts; attempt++)
        {
            if (await Store.GetAsync(guildId).ConfigureAwait(false) is not { } current)
            {
                return GuildResultCodes.NotInGuild;
            }

            var (code, next, left) = change(current);
            if (code != GuildResultCodes.Ok)
            {
                return code;
            }

            if (next is null)
            {
                // 해산: 금고가 비어 있어야 한다 (남은 골드가 갈 곳이 없다 — 길드장이 먼저 꺼낸다)
                if (bankMustBeEmpty && await WorldGuildBank.BalanceAsync(Persistence!, guildId).ConfigureAwait(false) > 0)
                {
                    return GuildResultCodes.BankNotEmpty;
                }

                if (await Store.DeleteAsync(guildId, current.Version).ConfigureAwait(false))
                {
                    await Roster.ChangedAsync(guildId, current.Version + 1, null, [.. current.Members.Select(m => m.CharacterId)], action, current.Members).ConfigureAwait(false);
                    Logger.LogInformation("길드 해산: {Guild} {Name}", guildId, current.Name);
                    return GuildResultCodes.Ok;
                }

                await BackOffAsync(attempt).ConfigureAwait(false);
                continue;
            }

            next.Version = current.Version + 1;
            if (await Store.WriteAsync(next, current.Version).ConfigureAwait(false) == GuildWriteResult.Ok)
            {
                await Roster.ChangedAsync(guildId, next.Version, next, left, action, current.Members).ConfigureAwait(false);
                return GuildResultCodes.Ok;
            }

            await BackOffAsync(attempt).ConfigureAwait(false);
        }

        return GuildResultCodes.Busy;
    }

    // ── 접속 · 정리 ───────────────────────────────────────────

    /// <summary>로그아웃 (유예 끝 · 제재): 길드원에게 퇴장을 알린다. 길드에서 빠지지는 않는다.</summary>
    protected internal override async Task OnLogoutAsync(WorldPlayer player)
    {
        if (_parts is null || player.GuildId is not { } guildId)
        {
            return;
        }

        try
        {
            await Roster.PresenceAsync(player, guildId, online: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "길드원에게 퇴장을 알리지 못했다: {Character}", player.CharacterId);
        }
    }

    protected internal override void Housekeep()
    {
        _parts?.Roster.Sweep();
        _parts?.Invites.Sweep();
    }

    /// <inheritdoc cref="WorldGuildRoster.Chat"/>
    public bool SendGuildChat(long sessionId, string speaker, string text) => _parts?.Roster.Chat(sessionId, speaker, text) ?? false;
}

internal static class WorldGuildPlayerExtensions
{
    private sealed class Membership
    {
        public volatile string? GuildId;
    }

    extension(WorldPlayer player)
    {
        /// <summary>길드 ID (없거나 아직 모르면 null, M9).</summary>
        internal string? GuildId { get => player.State<Membership>().GuildId; set => player.State<Membership>().GuildId = value; }
    }
}
