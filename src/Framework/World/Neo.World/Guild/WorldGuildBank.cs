using Microsoft.Extensions.Logging;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;

namespace Neo.World.Guild;

/// <summary>
/// 길드 금고 · 길드가 받는 비용: 원장 소유자 <c>guild:{길드 ID}</c> 와 캐릭터 사이를 원장 작업 하나로 옮긴다 (참조 ID 로 한 번만).
/// 잔액이 정본이라 서버 여러 대가 동시에 꺼내도 0 아래로 가지 않는다.
/// </summary>
internal sealed class WorldGuildBank(WorldFeatureContext context, WorldPersistence persistence, WorldInventory inventory, IWorldGuildStore store, WorldGuildRoster roster, ILogger logger)
{
    private WorldGuildOptions GuildOptions { get; } = context.Options.Guild;

    private string ServerId { get; } = context.Players.ServerId;

    /// <summary>이 서버가 금고를 바꿨다: 길드 ID, 바뀐 양, 걸린 시간 ms.</summary>
    public event Action<string, long, double>? Changed;

    public static async Task<long> BalanceAsync(WorldPersistence persistence, string guildId)
    {
        var wallet = await persistence.Economy.GetWalletAsync(WorldGuild.BankOwner(guildId)).ConfigureAwait(false);
        return wallet.Currencies.FirstOrDefault(c => c.Code == persistence.Options.GoldCode)?.Amount ?? 0;
    }

    /// <summary>넣기 · 꺼내기 (<see cref="GuildActions.Deposit"/> · <see cref="GuildActions.Withdraw"/>).</summary>
    public async Task MoveAsync(WorldPlayer player, byte action, uint gold)
    {
        if (gold == 0)
        {
            roster.SendResult(player, action, GuildResultCodes.InvalidAmount, "");
            return;
        }

        if (await roster.IdOfAsync(player).ConfigureAwait(false) is not { } guildId
            || await store.GetAsync(guildId).ConfigureAwait(false) is not { } guild
            || guild.Member(player.CharacterId) is not { } me)
        {
            roster.SendResult(player, action, GuildResultCodes.NotInGuild, "");
            return;
        }

        if (action == GuildActions.Withdraw && me.Rank > GuildOptions.WithdrawRank)
        {
            roster.SendResult(player, action, GuildResultCodes.NoPermission, guild.Name);
            return;
        }

        if (inventory.AvailableGold(player) is not { } available)
        {
            roster.SendResult(player, action, GuildResultCodes.Loading, guild.Name);
            return;
        }

        if (action == GuildActions.Deposit && available < gold)
        {
            roster.SendResult(player, action, GuildResultCodes.NotEnoughGold, guild.Name);
            return;
        }

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var bank = WorldGuild.BankOwner(guildId);
        var deposit = action == GuildActions.Deposit;
        var reference = $"{player.CharacterId}:guild-{(deposit ? "deposit" : "withdraw")}:{Guid.NewGuid():N}";
        var assets = new[] { AssetChange.Currency(persistence.Options.GoldCode, gold) };
        var code = await PayAsync(deposit ? player : null, reference, () => deposit
            ? persistence.Economy.MoveAsync(WorldLedgerReasons.Guild, reference, player.CharacterId, bank, assets)
            : persistence.Economy.MoveAsync(WorldLedgerReasons.Guild, reference, bank, player.CharacterId, assets)).ConfigureAwait(false);
        if (code != GuildResultCodes.Ok)
        {
            roster.SendResult(player, action, code, guild.Name);
            return;
        }

        var delta = deposit ? (long)gold : -(long)gold;
        lock (player)
        {
            player.Bag.WalletGold -= delta;
        }

        inventory.SendInventory(player);
        Changed?.Invoke(guildId, delta, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        roster.SendResult(player, action, GuildResultCodes.Ok, guild.Name);
        var balance = await BalanceAsync(persistence, guildId).ConfigureAwait(false);
        roster.DeliverBank(guildId, balance, player.ChatName, delta);
        await roster.PublishAsync(new WorldBusMessage { Kind = WorldBusMessageKind.GuildBank, ReplyTo = ServerId, GuildId = guildId, Amount = balance, Delta = delta, From = player.ChatName }, guild.Members).ConfigureAwait(false);
    }

    /// <summary>
    /// 캐릭터의 골드를 쓰는 원장 작업: 모아 둔 골드를 먼저 반영하고 → 작업(응답을 못 받으면 같은 참조 ID 로 <see cref="WorldGuildOptions.LedgerAttempts"/> 번).
    /// 잔액 부족은 <see cref="GuildResultCodes.NotEnoughGold"/>.
    /// </summary>
    public async Task<byte> PayAsync(WorldPlayer? payer, string referenceId, Func<Task<Result<LedgerReceiptDto>>> operation)
    {
        if (payer is not null && !await persistence.Economy.FlushGoldAsync(payer.CharacterId).ConfigureAwait(false))
        {
            return GuildResultCodes.Busy;
        }

        return await WorldLedger.ApplyAsync(operation, WorldLedgerReasons.Guild, referenceId, GuildOptions.LedgerAttempts, logger).ConfigureAwait(false) switch
        {
            WorldLedgerOutcome.Applied or WorldLedgerOutcome.Replayed => GuildResultCodes.Ok,
            WorldLedgerOutcome.Insufficient => GuildResultCodes.NotEnoughGold,
            _ => GuildResultCodes.Busy,
        };
    }
}
