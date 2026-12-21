using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Storage;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 계정 창고 (M9, docs/MMORPG_SERVER_DESIGN.md §10). 내용은 원장에만 있다 (소유자 <c>account:{계정}</c> — 서버는 들고 있지 않는다).
/// <list type="bullet">
/// <item>창고 NPC 근처(<see cref="WorldStorageOptions.Range"/>)에서 열고, 넣기 · 꺼내기 때마다 다시 거리를 본다</item>
/// <item>넣기 · 꺼내기 = 캐릭터 ↔ 계정 원장 작업 하나 (골드 · 아이템 여럿이 모두 되거나 하나도 안 된다), 참조 ID <c>{캐릭터}:storage-deposit|withdraw:{요청 ID}</c> — 응답을 잃으면 같은 참조 ID 로 다시</item>
/// <item>귀속: 캐릭터 귀속(<see cref="ItemBinds.Character"/>)은 넣을 수 없다, 계정 귀속은 된다 (같은 계정의 다른 캐릭터가 꺼낸다)</item>
/// <item>
/// 복사 방지: ① 월드 세션은 계정당 하나 (§6 — 같은 계정의 두 캐릭터가 서로 다른 서버에 동시에 있을 수 없다, 두 번째 입장은 첫 번째를 내보낸다)
/// ② 이 서버 안에서 계정마다 요청 하나씩 (<c>Busy</c>) ③ 원장이 정본 — 잔액이 모자라면 작업 전체를 거절하므로, 세션이 넘어가는 순간 두 서버가 겹쳐도 같은 것을 두 번 꺼낼 수 없다
/// ④ 참조 ID 로 한 번만
/// </item>
/// <item>거래 창이 열려 있으면 쓰지 않는다 (올린 것이 창고로 사라지지 않게)</item>
/// </list>
/// </summary>
public sealed partial class WorldEntryHost
{
    private readonly ConcurrentDictionary<string, byte> _storageBusy = new(StringComparer.Ordinal);
    private StorageCatalog? _storageCatalog;

    private WorldStorageOptions StorageOptions => _world.Storage;

    private bool StorageEnabled => _persistence is not null && StorageOptions.Enabled;

    /// <summary>창고 넣기 · 꺼내기가 끝났다 (계정, 동작 <see cref="StorageActions"/>, 걸린 시간 ms). 통계 · 로그용.</summary>
    public event Action<string, byte, double>? StorageChanged;

    internal void OnStorageOpen(IWorldSession session, ushort npcId) => RunStorage(session, StorageActions.Open, player => OpenStorageAsync(player, npcId));

    internal void OnStorageDeposit(IWorldSession session, uint gold, IReadOnlyList<ItemStack> items) => RunStorage(session, StorageActions.Deposit, player => MoveStorageAsync(player, StorageActions.Deposit, gold, items));

    internal void OnStorageWithdraw(IWorldSession session, uint gold, IReadOnlyList<ItemStack> items) => RunStorage(session, StorageActions.Withdraw, player => MoveStorageAsync(player, StorageActions.Withdraw, gold, items));

    private void RunStorage(IWorldSession session, byte action, Func<WorldPlayer, Task> work)
    {
        if (!_bySession.TryGetValue(session.Id, out var player))
        {
            return;
        }

        if (!StorageEnabled || player.Character is null)
        {
            SendStorageResult(player, action, StorageResultCodes.Unavailable);
            return;
        }

        if (!_storageBusy.TryAdd(player.UserId, 0))
        {
            SendStorageResult(player, action, StorageResultCodes.Busy);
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
                _logger.LogWarning(ex, "창고 요청 실패: {UserId} 동작 {Action}", player.UserId, action);
                SendStorageResult(player, action, StorageResultCodes.Busy);
            }
            finally
            {
                _storageBusy.TryRemove(player.UserId, out _);
            }
        });
    }

    private async Task OpenStorageAsync(WorldPlayer player, ushort npcId)
    {
        if (StorageOptions.FindNpc(npcId) is not { } npc)
        {
            SendStorageResult(player, StorageActions.Open, StorageResultCodes.NotFound);
            return;
        }

        if (!await NearStorageAsync(player, npc).ConfigureAwait(false))
        {
            SendStorageResult(player, StorageActions.Open, StorageResultCodes.TooFar);
            return;
        }

        player.StorageNpc = npcId;
        await SendStorageAsync(player, npcId).ConfigureAwait(false);
    }

    private async Task MoveStorageAsync(WorldPlayer player, byte action, uint gold, IReadOnlyList<ItemStack> stacks)
    {
        var started = Stopwatch.GetTimestamp();
        var deposit = action == StorageActions.Deposit;
        if (player.StorageNpc is not { } npcId || StorageOptions.FindNpc(npcId) is not { } npc)
        {
            SendStorageResult(player, action, StorageResultCodes.NotOpen);
            return;
        }

        if (player.Trade is not null)
        {
            SendStorageResult(player, action, StorageResultCodes.InTrade);
            return;
        }

        // 아이템 검증: 모르는 · 0개 · 겹침 · 캐릭터 귀속(넣기)
        if ((gold == 0 && stacks.Count == 0) || stacks.Count > StorageOptions.MaxItemsPerRequest)
        {
            SendStorageResult(player, action, StorageResultCodes.InvalidAmount);
            return;
        }

        var items = new List<(ItemDefinition Item, long Count)>();
        foreach (var stack in stacks)
        {
            if (Combat.FindItem(stack.ItemId) is not { } item)
            {
                SendStorageResult(player, action, StorageResultCodes.NotFound, stack.ItemId);
                return;
            }

            if (stack.Count == 0 || items.Exists(i => i.Item.Id == item.Id))
            {
                SendStorageResult(player, action, StorageResultCodes.InvalidAmount, stack.ItemId);
                return;
            }

            if (deposit && !item.CanStore)
            {
                SendStorageResult(player, action, StorageResultCodes.CharacterBound, stack.ItemId);
                return;
            }

            items.Add((item, stack.Count));
        }

        if (!await NearStorageAsync(player, npc).ConfigureAwait(false))
        {
            player.StorageNpc = null;
            SendStorageResult(player, action, StorageResultCodes.TooFar);
            return;
        }

        var owner = WorldStorageOptions.Owner(player.UserId);
        var goldCode = _persistence!.Options.GoldCode;
        if (deposit)
        {
            if (Owns(player, gold, items) is var owns && owns != Trade.TradeResultCodes.Ok)
            {
                SendStorageResult(player, action, owns == Trade.TradeResultCodes.Loading ? StorageResultCodes.Loading : StorageResultCodes.NotOwned);
                return;
            }

            if (StorageOptions.Slots > 0 && items.Count > 0)
            {
                var stored = await _persistence.Economy.GetWalletAsync(owner).ConfigureAwait(false);
                var kinds = stored.Items.Where(i => i.Amount > 0).Select(i => i.Code).ToHashSet(StringComparer.Ordinal);
                kinds.UnionWith(items.Select(i => i.Item.ResolvedCode));
                if (kinds.Count > StorageOptions.Slots)
                {
                    SendStorageResult(player, action, StorageResultCodes.StorageFull);
                    return;
                }
            }
        }
        else
        {
            if (AvailableGold(player) is null)
            {
                SendStorageResult(player, action, StorageResultCodes.Loading);
                return;
            }

            if (!HasRoom(player, items, []))
            {
                SendStorageResult(player, action, StorageResultCodes.BagFull);
                return;
            }
        }

        var assets = new List<AssetChange>();
        if (gold > 0)
        {
            assets.Add(AssetChange.Currency(goldCode, gold));
        }

        assets.AddRange(items.Select(i => AssetChange.Item(i.Item.ResolvedCode, i.Count)));
        var reference = $"{player.CharacterId}:storage-{(deposit ? "deposit" : "withdraw")}:{Guid.NewGuid():N}";
        var code = await ApplyStorageAsync(deposit && gold > 0 ? player : null, reference, () => deposit
            ? _persistence.Economy.MoveAsync(WorldLedgerReasons.Storage, reference, player.CharacterId, owner, assets)
            : _persistence.Economy.MoveAsync(WorldLedgerReasons.Storage, reference, owner, player.CharacterId, assets)).ConfigureAwait(false);
        if (code != StorageResultCodes.Ok)
        {
            SendStorageResult(player, action, code);
            return;
        }

        var sign = deposit ? -1 : 1;
        lock (player)
        {
            player.WalletGold += sign * (long)gold;
            if (player.Items is { } bag)
            {
                foreach (var (item, count) in items)
                {
                    bag[item.ResolvedCode] = bag.GetValueOrDefault(item.ResolvedCode) + sign * count;
                }
            }
        }

        if (deposit && player.Character is { } character && items.Count > 0)
        {
            // 낀 장비를 모두 넣었으면 뺀다 (거래와 같다)
            character.Update(c =>
            {
                foreach (var (slot, equipped) in c.Progress.Equipped.ToArray())
                {
                    if (items.Exists(i => i.Item.ResolvedCode == equipped) && Owned(player, equipped) <= 0)
                    {
                        c.Progress.Equipped.Remove(slot);
                    }
                }
            });
        }

        ApplyStats(player);
        SendInventory(player);
        RefreshCollectQuests(player);
        SendStorageResult(player, action, StorageResultCodes.Ok);
        await SendStorageAsync(player, npcId).ConfigureAwait(false);
        StorageChanged?.Invoke(player.UserId, action, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    /// <summary>원장 작업 (넣는 골드가 있으면 모아 둔 골드를 먼저 반영) — 응답을 못 받으면 같은 참조 ID 로 <see cref="WorldStorageOptions.LedgerAttempts"/> 번. 잔액 부족은 <see cref="StorageResultCodes.NotOwned"/>.</summary>
    private async Task<byte> ApplyStorageAsync(WorldPlayer? flush, string referenceId, Func<Task<Neo.Core.Results.Result<LedgerReceiptDto>>> operation)
    {
        if (flush is not null && !await _persistence!.Economy.FlushGoldAsync(flush.CharacterId).ConfigureAwait(false))
        {
            return StorageResultCodes.Busy;
        }

        for (var attempt = 1; attempt <= StorageOptions.LedgerAttempts; attempt++)
        {
            try
            {
                var result = await operation().ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    return StorageResultCodes.Ok;
                }

                if (result.Error.Code == EconomyErrorCodes.InsufficientBalance)
                {
                    return StorageResultCodes.NotOwned;
                }

                if (result.Error.Code != EconomyErrorCodes.Busy)
                {
                    _logger.LogWarning("창고 원장 작업 거절: {Reference} {Code}", referenceId, result.Error.Code);
                    return StorageResultCodes.Busy;
                }
            }
            catch (Exception ex) when (attempt < StorageOptions.LedgerAttempts)
            {
                _logger.LogWarning(ex, "창고 원장 작업 오류 ({Attempt}/{Max}): {Reference} — 같은 참조 ID 로 다시", attempt, StorageOptions.LedgerAttempts, referenceId);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt)).ConfigureAwait(false);
        }

        return StorageResultCodes.Busy;
    }

    /// <summary>창고 내용 (원장에서 읽는다).</summary>
    private async Task SendStorageAsync(WorldPlayer player, ushort npcId)
    {
        var wallet = await _persistence!.Economy.GetWalletAsync(WorldStorageOptions.Owner(player.UserId)).ConfigureAwait(false);
        var contents = new StorageContents
        {
            NpcId = npcId,
            Gold = (uint)Math.Clamp(wallet.Currencies.FirstOrDefault(c => c.Code == _persistence.Options.GoldCode)?.Amount ?? 0, 0, uint.MaxValue),
            Slots = (ushort)Math.Min(StorageOptions.Slots, ushort.MaxValue),
        };
        foreach (var balance in wallet.Items)
        {
            if (balance.Amount > 0 && Combat.FindItem(balance.Code) is { } item)
            {
                contents.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)Math.Min(balance.Amount, uint.MaxValue) });
            }
        }

        SendToPlayer(player, contents);
    }

    /// <summary>입장 · 재접속 뒤: 창고 NPC 들. 열어 둔 창고는 닫힌다 (다시 연다).</summary>
    private void SendStorageCatalog(WorldPlayer player)
    {
        player.StorageNpc = null;
        if (!StorageEnabled)
        {
            return;
        }

        if (_storageCatalog is null)
        {
            var catalog = new StorageCatalog { Slots = (ushort)Math.Min(StorageOptions.Slots, ushort.MaxValue) };
            foreach (var npc in StorageOptions.Npcs)
            {
                catalog.Npcs.Add(new QuestNpcInfo { Id = npc.Id, Name = npc.Name, MapId = npc.MapId, X = (ushort)Math.Clamp(npc.X, 0, ushort.MaxValue), Z = (ushort)Math.Clamp(npc.Z, 0, ushort.MaxValue) });
            }

            _storageCatalog = catalog;
        }

        SendToPlayer(player, _storageCatalog);
    }

    private async Task<bool> NearStorageAsync(WorldPlayer player, StorageNpcDefinition npc)
    {
        if (await PositionOrNullAsync(player.Session.Id).ConfigureAwait(false) is not { } at || at.Zone.MapId != npc.MapId)
        {
            return false;
        }

        var (dx, dz) = (at.X - npc.X, at.Z - npc.Z);
        return dx * dx + dz * dz <= StorageOptions.Range * StorageOptions.Range;
    }

    private void SendStorageResult(WorldPlayer player, byte action, byte code, ushort itemId = 0)
        => SendToPlayer(player, new StorageResult { Action = action, Code = code, ItemId = itemId });
}
