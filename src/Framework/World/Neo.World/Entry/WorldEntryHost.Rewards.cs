using Microsoft.Extensions.Logging;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Party;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 보상 · 가방 · 장비 (M6, 저장을 켰을 때 — <c>AddPersistence</c>):
/// 몬스터를 잡으면 경험치(레벨 업 · 캐릭터에 저장) · 골드(원장에 모아) · 아이템 드롭(원장에 바로, 참조 ID 로 한 번만).
/// 가방은 원장 잔액에서 아이템 정의가 있는 것, 장비는 캐릭터 진행 <c>Equipped</c> — 갖고 있는 것만 능력치에 더한다.
/// </summary>
public sealed partial class WorldEntryHost
{
    private const int DropAttempts = 5;
    private readonly string _run = Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 4).ToLowerInvariant();
    private long _dropSequence;

    private WorldCombatOptions Combat => _world.Combat;

    /// <summary>플레이어가 몬스터를 잡았다: 사용자 ID, 몬스터 종류 ID. <b>존 틱 스레드에서</b> 불린다.</summary>
    public event Action<string, int>? MonsterKilled;

    /// <summary>
    /// 잡았다 (존 틱 스레드): 근처 파티원(<paramref name="shares"/> — 잡은 사람 먼저, 존이 고른다)과 나눈다.
    /// 경험치 = 몬스터 경험치 × (1 + 보너스 × (n − 1)) / n 씩. 골드 · 아이템은 분배 규칙 — 자유면 잡은 사람, 순서대로면 골드는 나누고(나머지는 잡은 사람) 아이템은 차례로.
    /// </summary>
    private void OnMonsterKilled(Zone zone, long sessionId, MonsterDefinition monster, uint entityId, IReadOnlyList<long> shares)
    {
        if (!_bySession.TryGetValue(sessionId, out var player))
        {
            return;
        }

        if (_persistence is not null && player.Character is not null)
        {
            var group = SharingGroup(player, shares);
            var exp = group.Count == 1 ? monster.Exp : (int)Math.Floor(monster.Exp * (1 + Party.ExpBonusPerMember * (group.Count - 1)) / group.Count);
            foreach (var member in group)
            {
                GrantExp(member, member.Character!, monster.Exp > 0 ? Math.Max(1, exp) : 0);
            }

            CreditKill(group, monster.Id);

            var gold = monster.GoldMax > 0 ? Random.Shared.Next(monster.GoldMin, monster.GoldMax + 1) : 0;
            List<(ItemDefinition Item, int Count)>? items = null;
            foreach (var drop in monster.Drops)
            {
                if (Random.Shared.NextDouble() < drop.Chance && Combat.FindItem(drop.Item) is { } item)
                {
                    (items ??= []).Add((item, Random.Shared.Next(drop.Min, drop.Max + 1)));
                }
            }

            var roundRobin = group.Count > 1 && player.PartyId is { } partyId && _parties.TryGetValue(partyId, out var party) && party.LootRule == PartyLootRules.RoundRobin;
            if (!roundRobin)
            {
                GrantLoot(player, entityId, gold, items);
            }
            else
            {
                // 골드는 나누고 나머지는 잡은 사람, 아이템은 파티의 차례대로 (차례는 서버마다 — 같은 존의 파티원은 한 서버에 있다)
                var golds = new int[group.Count];
                for (var i = 0; i < group.Count; i++)
                {
                    golds[i] = gold / group.Count + (i == 0 ? gold % group.Count : 0);
                }

                var bags = new List<(ItemDefinition Item, int Count)>?[group.Count];
                foreach (var drop in items ?? [])
                {
                    var turn = (int)(NextLootTurn(player.PartyId!) % (uint)group.Count);
                    (bags[turn] ??= []).Add(drop);
                }

                for (var i = 0; i < group.Count; i++)
                {
                    GrantLoot(group[i], entityId, golds[i], bags[i]);
                }
            }
        }

        MonsterKilled?.Invoke(player.UserId, monster.Id);
    }

    /// <summary>골드(원장에 모아) · 아이템(원장에 바로, 참조 ID 로 한 번만) 을 준다.</summary>
    private void GrantLoot(WorldPlayer player, uint entityId, int gold, List<(ItemDefinition Item, int Count)>? items)
    {
        if (player.Character is not { } character)
        {
            return;
        }

        if (gold > 0)
        {
            _persistence!.Economy.AddGold(character.CharacterId, gold);
            Interlocked.Add(ref player.GoldEarned, gold);
        }

        if (items is null)
        {
            if (gold > 0)
            {
                SendLoot(player, entityId, gold, null);
                SendInventory(player);
            }

            return;
        }

        var reference = $"{ServerId}:{character.CharacterId}:drop:{_run}.{Interlocked.Increment(ref _dropSequence)}";
        _ = GrantDropAsync(player, character.CharacterId, reference, entityId, gold, items);
    }

    /// <summary>경험치를 더하고 넘치면 레벨을 올린다 (캐릭터 진행 — 주기 저장 · 퇴장 저장). 레벨이 오르면 능력치를 다시.</summary>
    private void GrantExp(WorldPlayer player, WorldCharacterState character, int amount)
    {
        if (amount <= 0)
        {
            return;
        }

        var leveled = false;
        character.Update(c =>
        {
            c.Exp += amount;
            for (var need = Combat.ExpToNext(c.Level); need > 0 && c.Exp >= need; need = Combat.ExpToNext(c.Level))
            {
                c.Exp -= need;
                c.Level++;
                leveled = true;
            }

            if (Combat.ExpToNext(c.Level) == 0)
            {
                c.Exp = 0; // 최고 레벨
            }
        });

        SendProgress(player, character, (uint)amount);
        if (leveled)
        {
            _logger.LogInformation("레벨 업: {UserId} → {Level}", player.UserId, character.Level);
            ApplyStats(player);
        }
    }

    /// <summary>아이템 드롭을 원장에 반영한다 — 실패하면 같은 참조 ID 로 다시 (원장이 한 번만 반영). 반영되면 가방을 고쳐 보낸다.</summary>
    private async Task GrantDropAsync(WorldPlayer player, string characterId, string reference, uint entityId, int gold, List<(ItemDefinition Item, int Count)> items)
    {
        var changes = items.GroupBy(i => i.Item.ResolvedCode).Select(g => AssetChange.Item(g.Key, g.Sum(i => i.Count))).ToList();
        for (var attempt = 1; attempt <= DropAttempts; attempt++)
        {
            try
            {
                var result = await _persistence!.Economy.ChangeAsync(characterId, WorldLedgerReasons.Loot, reference, changes).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    lock (player)
                    {
                        if (player.Items is { } bag)
                        {
                            foreach (var (item, count) in items)
                            {
                                bag[item.ResolvedCode] = bag.GetValueOrDefault(item.ResolvedCode) + count;
                            }
                        }
                    }

                    SendLoot(player, entityId, gold, items);
                    SendInventory(player);
                    RefreshCollectQuests(player);
                    return;
                }

                _logger.LogWarning("드롭 반영 실패 ({Attempt}/{Max}): {Character} {Reference} — {Error}", attempt, DropAttempts, characterId, reference, result.Error?.Code);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "드롭 반영 오류 ({Attempt}/{Max}): {Character} {Reference}", attempt, DropAttempts, characterId, reference);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt)).ConfigureAwait(false);
        }

        _logger.LogError("드롭을 반영하지 못했다 — 버린다: {Character} {Reference}", characterId, reference);
    }

    /// <summary>입장 뒤: 원장을 읽어 가방을 채우고 능력치 · 가방 · 레벨을 보낸다.</summary>
    private async Task LoadBagAsync(WorldPlayer player)
    {
        if (_persistence is null || player.Character is not { } character)
        {
            return;
        }

        SendProgress(player, character, 0);
        try
        {
            var wallet = await _persistence.Economy.GetWalletAsync(character.CharacterId).ConfigureAwait(false);
            var bag = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var balance in wallet.Items)
            {
                bag[balance.Code] = balance.Amount;
            }

            lock (player)
            {
                player.Items = bag;
                player.WalletGold = wallet.Currencies.FirstOrDefault(c => c.Code == _persistence.Options.GoldCode)?.Amount ?? 0;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "가방 읽기 실패: {Character} — 장비 능력치 없이", character.CharacterId);
            return;
        }

        ApplyStats(player);
        SendInventory(player);
        SendQuests(player); // 모으기 목표는 가방에서 센다 — 가방을 읽은 뒤에
        SendStorageCatalog(player);
        await SendMarketCatalogsAsync(player).ConfigureAwait(false);
    }

    /// <summary>레벨 + 낀 장비(갖고 있는 것만)로 능력치를 정해 존에 보낸다 (존 입력 큐 — 입장 명령 뒤에 처리된다).</summary>
    private void ApplyStats(WorldPlayer player)
    {
        if (player.Character is not { } character)
        {
            return;
        }

        var (level, equipped) = character.Read(c => (Math.Max(1, c.Level), c.Progress.Equipped.Values.ToArray()));
        var (hp, attack, defense) = (
            Combat.PlayerMaxHp + Combat.HpPerLevel * (level - 1),
            Combat.PlayerAttack + Combat.AttackPerLevel * (level - 1),
            Combat.PlayerDefense + Combat.DefensePerLevel * (level - 1));
        ushort weapon = 0, armor = 0;
        lock (player)
        {
            foreach (var code in equipped)
            {
                if (Combat.FindItem(code) is { } item && (player.Items is null || player.Items.GetValueOrDefault(code) > 0))
                {
                    (hp, attack, defense) = (hp + item.MaxHp, attack + item.Attack, defense + item.Defense);
                    weapon = item.Slot == EquipSlots.Weapon ? (ushort)item.Id : weapon;
                    armor = item.Slot == EquipSlots.Armor ? (ushort)item.Id : armor;
                }
            }
        }

        var stats = new ZonePlayerStats(hp, attack, defense, new ZonePlayerAppearance(player.ChatName, (ushort)Math.Min(level, ushort.MaxValue), weapon, armor));
        _zones.SetStats(player.Session.Id, stats);
        _zones.Deliver(player.Session.Id, new Stats { MaxHp = (uint)hp, Attack = (ushort)Math.Clamp(attack, 0, ushort.MaxValue), Defense = (ushort)Math.Clamp(defense, 0, ushort.MaxValue) });
    }

    /// <summary>I/O 스레드: 아이템을 낀다 (가방에 있어야 · 낄 수 있는 아이템이어야).</summary>
    internal void Equip(IWorldSession session, ushort itemId)
    {
        var item = Combat.FindItem(itemId);
        var slot = item?.Slot ?? EquipSlots.None;
        var code = !_bySession.TryGetValue(session.Id, out var player) || player.Character is null ? EquipResultCodes.Loading
            : item is null ? EquipResultCodes.UnknownItem
            : slot == EquipSlots.None ? EquipResultCodes.NotEquippable
            : EquipResultCodes.Ok;
        if (code == EquipResultCodes.Ok)
        {
            lock (player!)
            {
                code = player.Items is null ? EquipResultCodes.Loading
                    : player.Items.GetValueOrDefault(item!.ResolvedCode) <= 0 ? EquipResultCodes.NotOwned
                    : EquipResultCodes.Ok;
            }
        }

        if (code == EquipResultCodes.Ok)
        {
            player!.Character!.Update(c => c.Progress.Equipped[EquipSlots.Name(slot)!] = item!.ResolvedCode);
        }

        FinishEquip(session, player, code, slot, itemId);
    }

    /// <summary>I/O 스레드: 장비 칸을 비운다.</summary>
    internal void Unequip(IWorldSession session, byte slot)
    {
        var name = EquipSlots.Name(slot);
        ushort itemId = 0;
        var code = !_bySession.TryGetValue(session.Id, out var player) || player.Character is null ? EquipResultCodes.Loading
            : name is null ? EquipResultCodes.UnknownSlot
            : !player.Character.Read(c => c.Progress.Equipped.ContainsKey(name)) ? EquipResultCodes.EmptySlot
            : EquipResultCodes.Ok;
        if (code == EquipResultCodes.Ok)
        {
            player!.Character!.Update(c =>
            {
                if (c.Progress.Equipped.Remove(name!, out var removed))
                {
                    itemId = Combat.FindItem(removed)?.Id ?? 0;
                }
            });
        }

        FinishEquip(session, player, code, slot, itemId);
    }

    private void FinishEquip(IWorldSession session, WorldPlayer? player, byte code, byte slot, ushort itemId)
    {
        session.Send(new EquipResult { Code = code, Slot = slot, ItemId = itemId });
        if (code == EquipResultCodes.Ok && player is not null)
        {
            ApplyStats(player);
            SendInventory(player);
        }

        session.Flush();
    }

    private void SendProgress(WorldPlayer player, WorldCharacterState character, uint gained)
    {
        var (level, exp) = character.Read(c => (Math.Max(1, c.Level), c.Exp));
        _zones.Deliver(player.Session.Id, new Progress
        {
            Level = (ushort)Math.Min(level, ushort.MaxValue),
            Exp = (uint)Math.Clamp(exp, 0, uint.MaxValue),
            ExpToNext = (uint)Math.Min(Combat.ExpToNext(level), uint.MaxValue),
            Gained = gained,
        });
    }

    private void SendLoot(WorldPlayer player, uint entityId, int gold, List<(ItemDefinition Item, int Count)>? items)
    {
        var loot = new LootReceived { SourceId = entityId, Gold = (uint)gold };
        foreach (var (item, count) in items ?? [])
        {
            loot.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)count });
        }

        _zones.Deliver(player.Session.Id, loot);
    }

    /// <summary>가방 전체 (아이템 정의가 있는 것) · 골드(원장 + 아직 반영 안 된 것) · 낀 장비.</summary>
    private void SendInventory(WorldPlayer player)
    {
        if (player.Character is not { } character || _persistence is null)
        {
            return;
        }

        var inventory = new Inventory();
        lock (player)
        {
            if (player.Items is null)
            {
                return; // 아직 읽는 중 — 읽으면 보낸다
            }

            foreach (var (code, count) in player.Items)
            {
                if (count > 0 && Combat.FindItem(code) is { } item)
                {
                    inventory.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)Math.Min(count, uint.MaxValue) });
                }
            }

            var gold = player.WalletGold + Interlocked.Read(ref player.GoldEarned);
            inventory.Gold = (uint)Math.Clamp(gold, 0, uint.MaxValue);
        }

        foreach (var (slot, code) in character.Read(c => c.Progress.Equipped.ToArray()))
        {
            if (Combat.FindItem(code) is { } item)
            {
                inventory.Equipped.Add(new EquippedItem { Slot = EquipSlots.Of(slot), ItemId = item.Id });
            }
        }

        _zones.Deliver(player.Session.Id, inventory);
    }
}
