using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Guild;
using Neo.World.Protocol;

namespace Neo.World.Entry;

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
public sealed partial class WorldEntryHost
{
    private const int GuildAttempts = 8;
    private static readonly JsonSerializerOptions GuildJson = new(JsonSerializerDefaults.Web);
    private readonly ConcurrentDictionary<string, WorldGuild> _guilds = new();
    private readonly WorldVersionMap _guildVersions;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _guildSends = new();
    private readonly ConcurrentDictionary<(string UserId, string GuildId), GuildInviteEntry> _guildInvites = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<(byte Code, string Name)>> _guildInviteAcks = new();
    private readonly Lock _guildGate = new();

    private sealed record GuildInviteEntry(string GuildId, string GuildName, string FromUserId, string FromName, DateTimeOffset Expires);

    private WorldGuildOptions GuildOptions => _world.Guild;

    private bool GuildsEnabled => _persistence is not null && _guildStore is not null;

    /// <summary>이 서버에 있는 사용자 캐릭터의 길드 (모르면 null).</summary>
    public WorldGuild? GuildOf(string userId)
        => _players.TryGetValue(userId, out var player) && player.GuildId is { } id && _guilds.TryGetValue(id, out var guild) ? guild.Copy() : null;

    /// <summary>길드가 바뀌었다 (이 서버가 쓴 것만 — 길드 ID, 동작 <see cref="GuildActions"/>). 통계 · 로그용.</summary>
    public event Action<string, byte>? GuildChanged;

    /// <summary>길드 금고가 바뀌었다 (이 서버가 반영한 것만 — 길드 ID, 바뀐 양, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, long, double>? GuildBankChanged;

    // ── 클라이언트 요청 (I/O 스레드 — 기다리지 않는다) ──────────────

    internal void OnGuildCreate(IWorldSession session, string name) => RunGuild(session, GuildActions.Create, player => CreateGuildAsync(player, name));

    internal void OnGuildInvite(IWorldSession session, string target) => RunGuild(session, GuildActions.Invite, player => InviteToGuildAsync(player, target));

    internal void OnGuildRespond(IWorldSession session, string guildId, bool accept) => RunGuild(session, GuildActions.Respond, player => RespondGuildAsync(player, guildId, accept));

    internal void OnGuildLeave(IWorldSession session) => RunGuild(session, GuildActions.Leave, async player => SendGuildResult(player, GuildActions.Leave, await LeaveGuildAsync(player).ConfigureAwait(false), ""));

    internal void OnGuildKick(IWorldSession session, string memberId) => RunGuild(session, GuildActions.Kick, player => ManageGuildAsync(player, GuildActions.Kick, memberId, 0));

    internal void OnGuildSetRank(IWorldSession session, string memberId, byte rank) => RunGuild(session, GuildActions.SetRank, player => ManageGuildAsync(player, GuildActions.SetRank, memberId, rank));

    internal void OnGuildTransfer(IWorldSession session, string memberId) => RunGuild(session, GuildActions.Transfer, player => ManageGuildAsync(player, GuildActions.Transfer, memberId, 0));

    internal void OnGuildDisband(IWorldSession session) => RunGuild(session, GuildActions.Disband, async player => SendGuildResult(player, GuildActions.Disband, await DisbandGuildAsync(player).ConfigureAwait(false), ""));

    internal void OnGuildDeposit(IWorldSession session, uint gold) => RunGuild(session, GuildActions.Deposit, player => BankAsync(player, GuildActions.Deposit, gold));

    internal void OnGuildWithdraw(IWorldSession session, uint gold) => RunGuild(session, GuildActions.Withdraw, player => BankAsync(player, GuildActions.Withdraw, gold));

    private void RunGuild(IWorldSession session, byte action, Func<WorldPlayer, Task> work)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        if (!GuildsEnabled || player.Character is null)
        {
            SendGuildResult(player, action, GuildResultCodes.Unavailable, "");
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
                _logger.LogWarning(ex, "길드 요청 실패: {UserId} 동작 {Action}", player.UserId, action);
                SendGuildResult(player, action, GuildResultCodes.Busy, "");
            }
        });
    }

    // ── 만들기 ────────────────────────────────────────────────

    private async Task CreateGuildAsync(WorldPlayer player, string name)
    {
        name = name.Trim();
        if (!GuildOptions.IsValidName(name))
        {
            SendGuildResult(player, GuildActions.Create, GuildResultCodes.InvalidName, name);
            return;
        }

        if (await _guildStore!.FindAsync(player.CharacterId).ConfigureAwait(false) is not null)
        {
            SendGuildResult(player, GuildActions.Create, GuildResultCodes.AlreadyInGuild, name);
            return;
        }

        var cost = GuildOptions.CreateCost;
        var available = AvailableGold(player);
        if (cost > 0 && available is null)
        {
            SendGuildResult(player, GuildActions.Create, GuildResultCodes.Loading, name);
            return;
        }

        if (cost > 0 && available < cost)
        {
            SendGuildResult(player, GuildActions.Create, GuildResultCodes.NotEnoughGold, name);
            return;
        }

        var guild = new WorldGuild
        {
            GuildId = Guid.NewGuid().ToString("N"),
            Name = name,
            Version = 1,
            Members = [new WorldGuildMember(player.CharacterId, player.UserId, player.ChatName, GuildRanks.Master)],
        };
        switch (await _guildStore.CreateAsync(guild).ConfigureAwait(false))
        {
            case GuildCreateResult.NameTaken:
                SendGuildResult(player, GuildActions.Create, GuildResultCodes.NameTaken, name);
                return;
            case GuildCreateResult.AlreadyInGuild:
                SendGuildResult(player, GuildActions.Create, GuildResultCodes.AlreadyInGuild, name);
                return;
        }

        if (cost > 0)
        {
            // 이름을 잡은 뒤 비용을 낸다 — 모자라거나 실패하면 길드를 지운다 (참조 ID = 길드 ID, 다시 보내도 한 번만)
            var code = await PayAsync(player, $"{player.CharacterId}:guild-create:{guild.GuildId}", () => _persistence!.Economy.ChangeAsync(
                player.CharacterId, WorldLedgerReasons.Guild, $"{player.CharacterId}:guild-create:{guild.GuildId}", [AssetChange.Currency(_persistence.Options.GoldCode, -cost)])).ConfigureAwait(false);
            if (code != GuildResultCodes.Ok)
            {
                await _guildStore.DeleteAsync(guild.GuildId, guild.Version).ConfigureAwait(false);
                SendGuildResult(player, GuildActions.Create, code, name);
                return;
            }

            lock (player)
            {
                player.WalletGold -= cost;
            }

            SendInventory(player);
        }

        await GuildChangedAsync(guild.GuildId, guild.Version, guild, [], GuildActions.Create).ConfigureAwait(false);
        _logger.LogInformation("길드 만듦: {Guild} {Name} 길드장 {Character}", guild.GuildId, name, player.CharacterId);
        SendGuildResult(player, GuildActions.Create, GuildResultCodes.Ok, name);
    }

    /// <summary>쓸 수 있는 골드 (원장 + 아직 반영 안 된 것). 가방을 아직 못 읽었으면 null.</summary>
    private static long? AvailableGold(WorldPlayer player)
    {
        lock (player)
        {
            return player.Items is null ? null : player.WalletGold + Interlocked.Read(ref player.GoldEarned);
        }
    }

    /// <summary>
    /// 버전 충돌 뒤 잠깐 쉰다 (10~40ms × 몇 번째, 무작위) — 같은 길드에 동시에 여럿이 쓰면(길드원 아홉이 한꺼번에 수락 등) 쉬지 않고 다시 읽을 때
    /// 같은 쪽끼리 계속 부딪혀 시도를 다 쓴다 (봇 1,000 부하에서 수락 48건이 Busy 였다). 엇갈려 다시 하면 차례로 들어간다.
    /// </summary>
    private static Task BackOffAsync(int attempt)
        => Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(10, 40) * (attempt + 1)));

    /// <summary>
    /// 캐릭터의 골드를 쓰는 원장 작업: 모아 둔 골드를 먼저 반영하고 → 작업(응답을 못 받으면 같은 참조 ID 로 <see cref="WorldGuildOptions.LedgerAttempts"/> 번).
    /// 잔액 부족은 <see cref="GuildResultCodes.NotEnoughGold"/>.
    /// </summary>
    private async Task<byte> PayAsync(WorldPlayer? payer, string referenceId, Func<Task<Result<LedgerReceiptDto>>> operation)
    {
        if (payer is not null && !await _persistence!.Economy.FlushGoldAsync(payer.CharacterId).ConfigureAwait(false))
        {
            return GuildResultCodes.Busy;
        }

        return await WorldLedger.ApplyAsync(operation, WorldLedgerReasons.Guild, referenceId, GuildOptions.LedgerAttempts, _logger).ConfigureAwait(false) switch
        {
            WorldLedgerOutcome.Applied or WorldLedgerOutcome.Replayed => GuildResultCodes.Ok,
            WorldLedgerOutcome.Insufficient => GuildResultCodes.NotEnoughGold,
            _ => GuildResultCodes.Busy,
        };
    }

    // ── 초대 ──────────────────────────────────────────────────

    private async Task InviteToGuildAsync(WorldPlayer player, string target)
    {
        target = target.Trim();
        if (target.Length == 0)
        {
            SendGuildResult(player, GuildActions.Invite, GuildResultCodes.NotFound, target);
            return;
        }

        if (string.Equals(target, player.ChatName, StringComparison.OrdinalIgnoreCase))
        {
            SendGuildResult(player, GuildActions.Invite, GuildResultCodes.Self, target);
            return;
        }

        if (await CurrentGuildAsync(player).ConfigureAwait(false) is not { } guild || guild.Member(player.CharacterId) is not { } me)
        {
            SendGuildResult(player, GuildActions.Invite, GuildResultCodes.NotInGuild, target);
            return;
        }

        if (me.Rank > GuildOptions.InviteRank)
        {
            SendGuildResult(player, GuildActions.Invite, GuildResultCodes.NoPermission, target);
            return;
        }

        if (guild.Members.Count >= GuildOptions.MaxMembers)
        {
            SendGuildResult(player, GuildActions.Invite, GuildResultCodes.Full, target);
            return;
        }

        var invite = new GuildInviteEntry(guild.GuildId, guild.Name, player.UserId, player.ChatName, default);
        var (code, name) = FindLocal(target) is { } local
            ? await OfferGuildInviteAsync(local, invite).ConfigureAwait(false)
            : await AskGuildInviteAsync(target, invite).ConfigureAwait(false);
        SendGuildResult(player, GuildActions.Invite, code, name);
    }

    /// <summary>이 서버의 그 이름 캐릭터에게 초대를 건다 (이 서버 메모리에).</summary>
    private async Task<(byte Code, string Name)> OfferGuildInviteAsync(WorldPlayer target, GuildInviteEntry invite)
    {
        if (target.UserId == invite.FromUserId)
        {
            return (GuildResultCodes.Self, target.ChatName);
        }

        if (target.GuildId is not null || await _guildStore!.FindAsync(target.CharacterId).ConfigureAwait(false) is not null)
        {
            return (GuildResultCodes.AlreadyInGuild, target.ChatName);
        }

        _guildInvites[(target.UserId, invite.GuildId)] = invite with { Expires = _time.GetUtcNow() + GuildOptions.InviteLifetime };
        SendToPlayer(target, new GuildInvited { GuildId = invite.GuildId, GuildName = invite.GuildName, FromName = invite.FromName });
        return (GuildResultCodes.Ok, target.ChatName);
    }

    /// <summary>모든 서버에 묻는다 — 그 캐릭터가 있는 서버가 초대를 걸고 답한다. 아무도 답하지 않으면 없음.</summary>
    private async Task<(byte Code, string Name)> AskGuildInviteAsync(string target, GuildInviteEntry invite)
    {
        var requestId = Guid.NewGuid().ToString("N");
        var reply = new TaskCompletionSource<(byte, string)>(TaskCreationOptions.RunContinuationsAsynchronously);
        _guildInviteAcks[requestId] = reply;
        try
        {
            await _bus.PublishAsync(null, new WorldBusMessage
            {
                Kind = WorldBusMessageKind.GuildInvite, RequestId = requestId, ReplyTo = ServerId,
                UserId = invite.FromUserId, GuildId = invite.GuildId, Payload = invite.GuildName, From = invite.FromName, To = target,
            }).ConfigureAwait(false);
            return await reply.Task.WaitAsync(GuildOptions.RequestTimeout, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return (GuildResultCodes.NotFound, target);
        }
        finally
        {
            _guildInviteAcks.TryRemove(requestId, out _);
        }
    }

    private async Task RespondGuildAsync(WorldPlayer player, string guildId, bool accept)
    {
        if (!_guildInvites.TryRemove((player.UserId, guildId), out var invite) || invite.Expires <= _time.GetUtcNow())
        {
            SendGuildResult(player, GuildActions.Respond, GuildResultCodes.NoInvite, "");
            return;
        }

        if (!accept)
        {
            await NotifyGuildAsync(invite.FromUserId, GuildActions.Invite, GuildResultCodes.Declined, player.ChatName).ConfigureAwait(false);
            SendGuildResult(player, GuildActions.Respond, GuildResultCodes.Ok, invite.GuildName);
            return;
        }

        SendGuildResult(player, GuildActions.Respond, await JoinGuildAsync(player, guildId).ConfigureAwait(false), invite.GuildName);
    }

    private async Task<byte> JoinGuildAsync(WorldPlayer player, string guildId)
    {
        var me = new WorldGuildMember(player.CharacterId, player.UserId, player.ChatName, GuildRanks.Member);
        for (var attempt = 0; attempt < GuildAttempts; attempt++)
        {
            if (await _guildStore!.FindAsync(player.CharacterId).ConfigureAwait(false) is not null)
            {
                return GuildResultCodes.AlreadyInGuild;
            }

            if (await _guildStore.GetAsync(guildId).ConfigureAwait(false) is not { } current)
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
            switch (await _guildStore.WriteAsync(next, current.Version).ConfigureAwait(false))
            {
                case GuildWriteResult.Ok:
                    await GuildChangedAsync(guildId, next.Version, next, [], GuildActions.Respond).ConfigureAwait(false);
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
        if (await GuildIdOfAsync(player).ConfigureAwait(false) is not { } guildId)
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
        if (await GuildIdOfAsync(player).ConfigureAwait(false) is not { } guildId)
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
        if (await GuildIdOfAsync(player).ConfigureAwait(false) is not { } guildId)
        {
            SendGuildResult(player, action, GuildResultCodes.NotInGuild, "");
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
        SendGuildResult(player, action, code, name);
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
            if (await _guildStore!.GetAsync(guildId).ConfigureAwait(false) is not { } current)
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
                if (bankMustBeEmpty && await BankBalanceAsync(guildId).ConfigureAwait(false) > 0)
                {
                    return GuildResultCodes.BankNotEmpty;
                }

                if (await _guildStore.DeleteAsync(guildId, current.Version).ConfigureAwait(false))
                {
                    await GuildChangedAsync(guildId, current.Version + 1, null, [.. current.Members.Select(m => m.CharacterId)], action, current.Members).ConfigureAwait(false);
                    _logger.LogInformation("길드 해산: {Guild} {Name}", guildId, current.Name);
                    return GuildResultCodes.Ok;
                }

                await BackOffAsync(attempt).ConfigureAwait(false);
                continue;
            }

            next.Version = current.Version + 1;
            if (await _guildStore.WriteAsync(next, current.Version).ConfigureAwait(false) == GuildWriteResult.Ok)
            {
                await GuildChangedAsync(guildId, next.Version, next, left, action, current.Members).ConfigureAwait(false);
                return GuildResultCodes.Ok;
            }

            await BackOffAsync(attempt).ConfigureAwait(false);
        }

        return GuildResultCodes.Busy;
    }

    // ── 금고 ──────────────────────────────────────────────────

    private async Task BankAsync(WorldPlayer player, byte action, uint gold)
    {
        if (gold == 0)
        {
            SendGuildResult(player, action, GuildResultCodes.InvalidAmount, "");
            return;
        }

        if (await GuildIdOfAsync(player).ConfigureAwait(false) is not { } guildId
            || await _guildStore!.GetAsync(guildId).ConfigureAwait(false) is not { } guild
            || guild.Member(player.CharacterId) is not { } me)
        {
            SendGuildResult(player, action, GuildResultCodes.NotInGuild, "");
            return;
        }

        if (action == GuildActions.Withdraw && me.Rank > GuildOptions.WithdrawRank)
        {
            SendGuildResult(player, action, GuildResultCodes.NoPermission, guild.Name);
            return;
        }

        if (AvailableGold(player) is not { } available)
        {
            SendGuildResult(player, action, GuildResultCodes.Loading, guild.Name);
            return;
        }

        if (action == GuildActions.Deposit && available < gold)
        {
            SendGuildResult(player, action, GuildResultCodes.NotEnoughGold, guild.Name);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var bank = WorldGuild.BankOwner(guildId);
        var deposit = action == GuildActions.Deposit;
        var reference = $"{player.CharacterId}:guild-{(deposit ? "deposit" : "withdraw")}:{Guid.NewGuid():N}";
        var assets = new[] { AssetChange.Currency(_persistence!.Options.GoldCode, gold) };
        var code = await PayAsync(deposit ? player : null, reference, () => deposit
            ? _persistence.Economy.MoveAsync(WorldLedgerReasons.Guild, reference, player.CharacterId, bank, assets)
            : _persistence.Economy.MoveAsync(WorldLedgerReasons.Guild, reference, bank, player.CharacterId, assets)).ConfigureAwait(false);
        if (code != GuildResultCodes.Ok)
        {
            SendGuildResult(player, action, code, guild.Name);
            return;
        }

        var delta = deposit ? (long)gold : -(long)gold;
        lock (player)
        {
            player.WalletGold -= delta;
        }

        SendInventory(player);
        GuildBankChanged?.Invoke(guildId, delta, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        SendGuildResult(player, action, GuildResultCodes.Ok, guild.Name);
        var balance = await BankBalanceAsync(guildId).ConfigureAwait(false);
        DeliverGuildBank(guildId, balance, player.ChatName, delta);
        await PublishGuildAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildBank, ReplyTo = ServerId, GuildId = guildId, Amount = balance, Delta = delta, From = player.ChatName }, guild.Members).ConfigureAwait(false);
    }

    private async Task<long> BankBalanceAsync(string guildId)
    {
        var wallet = await _persistence!.Economy.GetWalletAsync(WorldGuild.BankOwner(guildId)).ConfigureAwait(false);
        return wallet.Currencies.FirstOrDefault(c => c.Code == _persistence.Options.GoldCode)?.Amount ?? 0;
    }

    private void DeliverGuildBank(string guildId, long balance, string by, long delta)
    {
        if (!_guilds.TryGetValue(guildId, out var guild))
        {
            return;
        }

        var message = new GuildBank { Gold = (uint)Math.Clamp(balance, 0, uint.MaxValue), By = by, Delta = (int)Math.Clamp(delta, int.MinValue, int.MaxValue) };
        foreach (var player in LocalMembers(guild))
        {
            SendToPlayer(player, message);
        }
    }

    // ── 바뀐 길드 알리기 ───────────────────────────────────────

    /// <summary>이 서버에 먼저 반영하고 길드원이 있는 서버에 알린다 (<paramref name="before"/> = 바뀌기 전 길드원 — 빠진 사람의 서버에도).</summary>
    private async Task GuildChangedAsync(string guildId, long version, WorldGuild? guild, IReadOnlyList<string> left, byte action, IReadOnlyList<WorldGuildMember>? before = null)
    {
        ApplyGuildChange(guildId, version, guild, left, action);
        GuildChanged?.Invoke(guildId, action);
        await PublishGuildAsync(new WorldBusMessage
        {
            Kind = WorldBusMessageKind.GuildChanged, ReplyTo = ServerId, GuildId = guildId, Version = version, Action = action,
            Payload = guild is null ? "" : JsonSerializer.Serialize(guild, GuildJson), Users = left,
        }, (guild?.Members ?? []).Concat(before ?? [])).ConfigureAwait(false);
    }

    /// <summary>이 길드원들 가운데 이 서버에 없는 사람이 있는 서버에 보낸다.</summary>
    private Task PublishGuildAsync(WorldBusMessage message, IEnumerable<WorldGuildMember> members)
        => _router.SendAsync(message.GuildId, members.Select(m => m.UserId).Where(u => !_players.ContainsKey(u)).Distinct().ToList(), message);

    /// <summary>이 서버에 길드원이 더 없는 길드 기록(버전은 잠시 뒤에 — <see cref="WorldVersionMap"/>)과 시간이 지난 초대를 치운다.</summary>
    private void SweepGuilds()
    {
        lock (_guildGate)
        {
            var local = _players.Values.Select(p => p.GuildId).OfType<string>().ToHashSet(StringComparer.Ordinal);
            foreach (var guildId in _guildVersions.Sweep(local.Contains))
            {
                _guilds.TryRemove(guildId, out _);
                _guildSends.TryRemove(guildId, out _);
            }
        }

        var now = _time.GetUtcNow();
        foreach (var (key, invite) in _guildInvites)
        {
            if (invite.Expires <= now)
            {
                _guildInvites.TryRemove(new KeyValuePair<(string, string), GuildInviteEntry>(key, invite));
            }
        }
    }

    /// <summary>
    /// 이 서버의 길드원에게 반영한다: 남은 길드원은 길드 연결 · <c>GuildState</c>, 빠진 사람은 빈 <c>GuildState</c> (강퇴면 <c>GuildResult</c> 도).
    /// 서로 다른 서버가 보낸 메시지는 순서가 바뀔 수 있다 — 이미 본 버전 이하는 버린다.
    /// </summary>
    private void ApplyGuildChange(string guildId, long version, WorldGuild? guild, IReadOnlyList<string> left, byte action)
    {
        List<WorldPlayer> recipients = [];
        lock (_guildGate)
        {
            if (_guildVersions.TryGet(guildId, out var seen) && seen >= version)
            {
                return;
            }

            _guildVersions.Set(guildId, version);
            if (guild is not null)
            {
                foreach (var player in LocalMembers(guild))
                {
                    player.GuildId = guildId;
                    recipients.Add(player);
                }
            }

            if (recipients.Count > 0)
            {
                _guilds[guildId] = guild!;
            }
            else
            {
                _guilds.TryRemove(guildId, out _);
            }

            foreach (var characterId in left)
            {
                if (LocalCharacter(characterId) is { } player && player.GuildId == guildId)
                {
                    player.GuildId = null;
                    SendToPlayer(player, new GuildState());
                    if (action == GuildActions.Kick && guild is not null)
                    {
                        SendGuildResult(player, GuildActions.Kick, GuildResultCodes.Ok, guild.Name);
                    }
                }
            }
        }

        if (recipients.Count > 0)
        {
            _ = SendGuildStateAsync(guildId, version, recipients);
        }
    }

    /// <summary>
    /// <c>GuildState</c> 를 만들어 보낸다 — 접속 상태(세션 잠금) · 금고(원장)를 읽으므로 뒤에서. 길드마다 하나씩, 그 사이 새 버전이 왔으면 버린다 (새 버전이 다시 보낸다).
    /// </summary>
    private async Task SendGuildStateAsync(string guildId, long version, IReadOnlyList<WorldPlayer> recipients)
    {
        var gate = _guildSends.GetOrAdd(guildId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_guilds.TryGetValue(guildId, out var guild) || guild.Version != version || !_guildVersions.TryGet(guildId, out var seen) || seen != version)
            {
                return;
            }

            var online = await Task.WhenAll(guild.Members.Select(IsOnlineAsync)).ConfigureAwait(false);
            var bank = await BankBalanceAsync(guildId).ConfigureAwait(false);
            var state = new GuildState { GuildId = guildId, Name = guild.Name, Bank = (uint)Math.Clamp(bank, 0, uint.MaxValue) };
            for (var i = 0; i < guild.Members.Count; i++)
            {
                var m = guild.Members[i];
                state.Members.Add(new GuildMemberInfo { Id = m.CharacterId, Name = m.Name, Rank = m.Rank, Online = online[i] });
            }

            foreach (var player in recipients)
            {
                if (player.GuildId == guildId)
                {
                    SendToPlayer(player, state);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "길드 상태를 보내지 못했다: {Guild}", guildId);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>이 길드원이 월드에 있다 — 이 서버에 있거나, 계정의 세션 잠금이 이 캐릭터 (다른 서버 · 옮기는 중 · 재접속 유예 포함).</summary>
    private async Task<bool> IsOnlineAsync(WorldGuildMember member)
    {
        if (LocalCharacter(member.CharacterId) is not null)
        {
            return true;
        }

        try
        {
            return await _sessions.GetAsync(member.UserId).ConfigureAwait(false) is { } lease && lease.CharacterId == member.CharacterId;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "길드원 접속 확인 실패: {Character}", member.CharacterId);
            return false;
        }
    }

    /// <summary>입장 · 다른 서버에서 옮겨 옴 · 재접속: 저장소에서 길드를 찾아 붙이고 <c>GuildState</c> 를, 처음 들어왔으면 다른 길드원에게 접속을 알린다.</summary>
    private async Task LoadGuildAsync(WorldPlayer player, bool announce)
    {
        if (!GuildsEnabled || player.Character is null)
        {
            return;
        }

        try
        {
            if (await _guildStore!.FindAsync(player.CharacterId).ConfigureAwait(false) is not { } guildId
                || await _guildStore.GetAsync(guildId).ConfigureAwait(false) is not { } guild
                || guild.Member(player.CharacterId) is null)
            {
                return;
            }

            long version;
            lock (_guildGate)
            {
                if (!_players.TryGetValue(player.UserId, out var current) || current != player)
                {
                    return;
                }

                version = guild.Version;
                if (!_guildVersions.TryGet(guildId, out var seen) || seen <= version)
                {
                    _guildVersions.Set(guildId, version);
                    _guilds[guildId] = guild;
                }
                else if (_guilds.TryGetValue(guildId, out var latest) && latest.Member(player.CharacterId) is not null)
                {
                    version = seen;
                }
                else
                {
                    return; // 읽는 사이 해산했거나 빠졌다
                }

                player.GuildId = guildId;
            }

            await SendGuildStateAsync(guildId, version, [player]).ConfigureAwait(false);
            if (announce)
            {
                await GuildPresenceAsync(player, guildId, online: true).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "길드를 읽지 못했다: {Character}", player.CharacterId);
        }
    }

    /// <summary>접속 · 로그아웃을 이 서버와 다른 서버의 길드원에게.</summary>
    private async Task GuildPresenceAsync(WorldPlayer player, string guildId, bool online)
    {
        DeliverGuildPresence(guildId, player.CharacterId, online);
        if ((_guilds.TryGetValue(guildId, out var known) ? known : await _guildStore!.GetAsync(guildId).ConfigureAwait(false)) is { } guild)
        {
            await PublishGuildAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildPresence, ReplyTo = ServerId, GuildId = guildId, Payload = player.CharacterId, Code = online ? (byte)1 : (byte)0 }, guild.Members).ConfigureAwait(false);
        }
    }

    private void DeliverGuildPresence(string guildId, string characterId, bool online)
    {
        if (!_guilds.TryGetValue(guildId, out var guild))
        {
            return;
        }

        var message = new GuildPresence { Id = characterId, Online = online };
        foreach (var player in LocalMembers(guild))
        {
            if (player.CharacterId != characterId)
            {
                SendToPlayer(player, message);
            }
        }
    }

    /// <summary>로그아웃 (유예 끝 · 제재): 길드원에게 퇴장을 알린다. 길드에서 빠지지는 않는다.</summary>
    private async Task GuildLogoutAsync(WorldPlayer player)
    {
        if (player.GuildId is not { } guildId)
        {
            return;
        }

        try
        {
            await GuildPresenceAsync(player, guildId, online: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "길드원에게 퇴장을 알리지 못했다: {Character}", player.CharacterId);
        }
    }

    // ── 길드 채팅 ─────────────────────────────────────────────

    /// <summary>길드 채팅 (필터를 거친 뒤): 이 서버의 길드원에게 바로, 다른 서버에 길드원이 있으면 백플레인으로. 길드가 없으면 false.</summary>
    public bool SendGuildChat(long sessionId, string speaker, string text)
    {
        if (!_bySession.TryGetValue(sessionId, out var player) || player.GuildId is not { } guildId || !_guilds.TryGetValue(guildId, out var guild))
        {
            return false;
        }

        DeliverGuildChat(guild, speaker, text);
        _ = PublishGuildAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildChat, ReplyTo = ServerId, GuildId = guildId, From = speaker, Text = text }, guild.Members);
        return true;
    }

    private void DeliverGuildChat(WorldGuild guild, string speaker, string text)
    {
        foreach (var player in LocalMembers(guild))
        {
            if (player.DetachedUntil is null)
            {
                Neo.World.Chat.WorldChat.Deliver(player.Session, Neo.World.Chat.ChatChannels.Guild, 0, speaker, "", text);
            }
        }
    }

    // ── 백플레인 ──────────────────────────────────────────────

    private async Task OnGuildBusMessageAsync(WorldBusMessage message)
    {
        if (message.ReplyTo == ServerId && message.Kind is not WorldBusMessageKind.GuildInviteAck)
        {
            return; // 보낸 서버는 이미 자기 쪽에 반영했다
        }

        switch (message.Kind)
        {
            case WorldBusMessageKind.GuildInvite:
                if (GuildsEnabled && FindLocal(message.To) is { } target && !string.IsNullOrEmpty(message.ReplyTo))
                {
                    var (code, name) = await OfferGuildInviteAsync(target, new GuildInviteEntry(message.GuildId, message.Payload, message.UserId, message.From, default)).ConfigureAwait(false);
                    await _bus.PublishAsync(message.ReplyTo, new WorldBusMessage { Kind = WorldBusMessageKind.GuildInviteAck, RequestId = message.RequestId, Code = code, To = name }).ConfigureAwait(false);
                }

                break;

            case WorldBusMessageKind.GuildInviteAck:
                if (_guildInviteAcks.TryGetValue(message.RequestId, out var ack))
                {
                    ack.TrySetResult((message.Code, message.To));
                }

                break;

            case WorldBusMessageKind.GuildChanged:
                var guild = message.Payload.Length == 0 ? null : JsonSerializer.Deserialize<WorldGuild>(message.Payload, GuildJson);
                ApplyGuildChange(message.GuildId, message.Version, guild, message.Users ?? [], message.Action);
                break;

            case WorldBusMessageKind.GuildChat:
                if (_guilds.TryGetValue(message.GuildId, out var chatGuild))
                {
                    DeliverGuildChat(chatGuild, message.From, message.Text);
                }

                break;

            case WorldBusMessageKind.GuildPresence:
                DeliverGuildPresence(message.GuildId, message.Payload, message.Code == 1);
                break;

            case WorldBusMessageKind.GuildBank:
                DeliverGuildBank(message.GuildId, message.Amount, message.From, message.Delta);
                break;

            case WorldBusMessageKind.GuildNotice:
                if (_players.TryGetValue(message.UserId, out var noticed))
                {
                    SendGuildResult(noticed, message.Action, message.Code, message.From);
                }

                break;
        }
    }

    // ── 도우미 ────────────────────────────────────────────────

    /// <summary>이 사용자에게 <c>GuildResult</c> 알림 (이 서버에 없으면 있는 서버에).</summary>
    private async Task NotifyGuildAsync(string userId, byte action, byte code, string name)
    {
        if (_players.TryGetValue(userId, out var player))
        {
            SendGuildResult(player, action, code, name);
            return;
        }

        await _router.SendAsync(userId, [userId], new WorldBusMessage { Kind = WorldBusMessageKind.GuildNotice, ReplyTo = ServerId, UserId = userId, Action = action, Code = code, From = name }).ConfigureAwait(false);
    }

    /// <summary>이 캐릭터의 길드 ID — 붙어 있으면 그것, 아니면 저장소에서.</summary>
    private async Task<string?> GuildIdOfAsync(WorldPlayer player)
        => player.GuildId ?? await _guildStore!.FindAsync(player.CharacterId).ConfigureAwait(false);

    private async Task<WorldGuild?> CurrentGuildAsync(WorldPlayer player)
        => await GuildIdOfAsync(player).ConfigureAwait(false) is { } guildId ? await _guildStore!.GetAsync(guildId).ConfigureAwait(false) : null;

    /// <summary>이 서버에 있는 그 길드의 길드원.</summary>
    private IEnumerable<WorldPlayer> LocalMembers(WorldGuild guild)
    {
        foreach (var member in guild.Members)
        {
            if (_players.TryGetValue(member.UserId, out var player) && player.CharacterId == member.CharacterId)
            {
                yield return player;
            }
        }
    }

    private WorldPlayer? LocalCharacter(string characterId)
    {
        foreach (var player in _players.Values)
        {
            if (player.CharacterId == characterId)
            {
                return player;
            }
        }

        return null;
    }

    private void SendGuildResult(WorldPlayer player, byte action, byte code, string name)
        => SendToPlayer(player, new GuildResult { Action = action, Code = code, Name = name });
}
