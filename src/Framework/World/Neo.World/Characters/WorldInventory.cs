using Microsoft.Extensions.Logging;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.World.Characters;

/// <summary>
/// 가방 · 장비 · 능력치 · 레벨 (저장을 켰을 때 — <c>AddPersistence</c>). 다른 기능(거래 · 우편 · 퀘스트 …)이 함께 쓴다.
/// 가방은 원장 잔액에서 아이템 정의가 있는 것, 장비는 캐릭터 진행 <c>Equipped</c> — 갖고 있는 것만 능력치에 더한다.
/// 여기 있는 것은 메모리의 사본이다: 원장에 먼저 반영하고(<see cref="IWorldEconomy"/>) 그 결과를 <see cref="ChangeBag"/> 로 적는다.
/// </summary>
public sealed class WorldInventory(WorldFeatureContext context, ILogger<WorldInventory> logger) : WorldFeature(context, logger)
{
    /// <summary>가방의 아이템이 바뀌어 다시 보냈다 (드롭 · 거래 · 반납 · 우편 · 창고).</summary>
    internal event Action<WorldPlayer>? BagChanged;

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        registry.OnSession<Equip>((session, message) => Equip(session, message.ItemId));
        registry.OnSession<Unequip>((session, message) => Unequip(session, message.Slot));
    }

    /// <summary>레벨 · 낀 장비로 먼저 (가방을 읽으면 갖고 있는 것만으로 다시).</summary>
    protected internal override void OnEntered(WorldPlayer player) => ApplyStats(player);

    protected internal override void OnReattached(WorldPlayer player)
    {
        if (player.Character is { } character)
        {
            SendProgress(player, character, 0); // 새 세션에 레벨 · 능력치 · 가방을 다시
            ApplyStats(player);
            SendInventory(player);
        }
    }

    protected internal override void OnZoneChanged(WorldPlayer player) => ApplyStats(player);

    /// <summary>입장 뒤: 원장을 읽어 가방을 채우고 능력치 · 가방 · 레벨을 보낸다. 읽었으면 true.</summary>
    internal async Task<bool> LoadAsync(WorldPlayer player)
    {
        if (Persistence is null || player.Character is not { } character)
        {
            return false;
        }

        SendProgress(player, character, 0);
        try
        {
            var wallet = await Persistence.Economy.GetWalletAsync(character.CharacterId).ConfigureAwait(false);
            var bag = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var balance in wallet.Items)
            {
                bag[balance.Code] = balance.Amount;
            }

            lock (player)
            {
                player.Bag.Items = bag;
                player.Bag.WalletGold = wallet.Currencies.FirstOrDefault(c => c.Code == Persistence.Options.GoldCode)?.Amount ?? 0;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "가방 읽기 실패: {Character} — 장비 능력치 없이", character.CharacterId);
            return false;
        }

        ApplyStats(player);
        SendInventory(player);
        return true;
    }

    /// <summary>레벨 + 낀 장비(갖고 있는 것만)로 능력치를 정해 존에 보낸다 (존 입력 큐 — 입장 명령 뒤에 처리된다).</summary>
    public void ApplyStats(WorldPlayer player)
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
            var bag = player.Bag.Items;
            foreach (var code in equipped)
            {
                if (Combat.FindItem(code) is { } item && (bag is null || bag.GetValueOrDefault(code) > 0))
                {
                    (hp, attack, defense) = (hp + item.MaxHp, attack + item.Attack, defense + item.Defense);
                    weapon = item.Slot == EquipSlots.Weapon ? (ushort)item.Id : weapon;
                    armor = item.Slot == EquipSlots.Armor ? (ushort)item.Id : armor;
                }
            }
        }

        var stats = new ZonePlayerStats(hp, attack, defense, new ZonePlayerAppearance(player.ChatName, (ushort)Math.Min(level, ushort.MaxValue), weapon, armor));
        Players.Zones.SetStats(player.Session.Id, stats);
        Players.Zones.Deliver(player.Session.Id, new Stats { MaxHp = (uint)hp, Attack = (ushort)Math.Clamp(attack, 0, ushort.MaxValue), Defense = (ushort)Math.Clamp(defense, 0, ushort.MaxValue) });
    }

    /// <summary>골드를 얻었다 (원장에는 모아서 — <see cref="IWorldEconomy.AddGold"/>). 존 틱에서 불러도 된다.</summary>
    public void AddGold(WorldPlayer player, int amount)
    {
        if (Persistence is not null && player.Character is { } character)
        {
            Persistence.Economy.AddGold(character.CharacterId, amount);
            Interlocked.Add(ref player.Bag.GoldEarned, amount);
        }
    }

    /// <summary>가방을 이미 고쳤다 — 능력치 · 가방을 다시 보내고 알린다.</summary>
    internal void SendChanges(WorldPlayer player, bool stats = false)
    {
        if (stats)
        {
            ApplyStats(player);
        }

        SendInventory(player);
        BagChanged?.Invoke(player);
    }

    /// <summary>경험치를 더하고 넘치면 레벨을 올린다 (캐릭터 진행 — 주기 저장 · 퇴장 저장). 레벨이 오르면 능력치를 다시.</summary>
    public void GrantExp(WorldPlayer player, int amount)
    {
        if (amount <= 0 || player.Character is not { } character)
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
            Logger.LogInformation("레벨 업: {UserId} → {Level}", player.UserId, character.Level);
            ApplyStats(player);
        }
    }

    /// <summary>I/O 스레드: 아이템을 낀다 (가방에 있어야 · 낄 수 있는 아이템이어야).</summary>
    private void Equip(IWorldSession session, ushort itemId)
    {
        var item = Combat.FindItem(itemId);
        var slot = item?.Slot ?? EquipSlots.None;
        var code = !Players.TryGetBySession(session.Id, out var player) || player.Character is null ? EquipResultCodes.Loading
            : item is null ? EquipResultCodes.UnknownItem
            : slot == EquipSlots.None ? EquipResultCodes.NotEquippable
            : EquipResultCodes.Ok;
        if (code == EquipResultCodes.Ok)
        {
            lock (player!)
            {
                var bag = player.Bag.Items;
                code = bag is null ? EquipResultCodes.Loading
                    : bag.GetValueOrDefault(item!.ResolvedCode) <= 0 ? EquipResultCodes.NotOwned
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
    private void Unequip(IWorldSession session, byte slot)
    {
        var name = EquipSlots.Name(slot);
        ushort itemId = 0;
        var code = !Players.TryGetBySession(session.Id, out var player) || player.Character is null ? EquipResultCodes.Loading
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
        Players.Zones.Deliver(player.Session.Id, new Progress
        {
            Level = (ushort)Math.Min(level, ushort.MaxValue),
            Exp = (uint)Math.Clamp(exp, 0, uint.MaxValue),
            ExpToNext = (uint)Math.Min(Combat.ExpToNext(level), uint.MaxValue),
            Gained = gained,
        });
    }

    // ── 갖고 있는 것 ──

    /// <summary>쓸 수 있는 골드 (원장 + 아직 반영 안 된 것). 가방을 아직 못 읽었으면 null.</summary>
    public long? AvailableGold(WorldPlayer player)
    {
        lock (player)
        {
            return player.Bag.Items is null ? null : player.Bag.WalletGold + Interlocked.Read(ref player.Bag.GoldEarned);
        }
    }

    /// <summary>가방을 읽었다 (입장 직후 잠깐은 false).</summary>
    public bool BagLoaded(WorldPlayer player)
    {
        if (player.Character is null)
        {
            return false;
        }

        lock (player)
        {
            return player.Bag.Items is not null;
        }
    }

    /// <summary>골드(원장 + 아직 반영 안 된 것)와 아이템을 그만큼 갖고 있다 (<see cref="TradeResultCodes"/> 의 Ok · Loading · NotOwned).</summary>
    internal byte Owns(WorldPlayer player, long gold, List<(ItemDefinition Item, long Count)> items)
    {
        lock (player)
        {
            if (player.Bag.Items is not { } bag)
            {
                return TradeResultCodes.Loading;
            }

            if (gold > player.Bag.WalletGold + Interlocked.Read(ref player.Bag.GoldEarned))
            {
                return TradeResultCodes.NotOwned;
            }

            foreach (var (item, count) in items)
            {
                if (bag.GetValueOrDefault(item.ResolvedCode) < count)
                {
                    return TradeResultCodes.NotOwned;
                }
            }
        }

        return TradeResultCodes.Ok;
    }

    /// <summary>이 아이템(원장 코드)을 가진 수.</summary>
    public long Owned(WorldPlayer player, string code)
    {
        lock (player)
        {
            return player.Bag.Items?.GetValueOrDefault(code) ?? 0;
        }
    }

    /// <summary>받을 것을 넣어도 가방 칸(<see cref="WorldCombatOptions.BagSlots"/>, 아이템 종류 수)을 넘지 않는다 — 내놓아 0 이 되는 종류는 칸이 빈다.</summary>
    internal bool HasRoom(WorldPlayer receiver, List<(ItemDefinition Item, long Count)> incoming, List<(ItemDefinition Item, long Count)> outgoing)
    {
        if (Combat.BagSlots <= 0 || incoming.Count == 0)
        {
            return true;
        }

        lock (receiver)
        {
            if (receiver.Bag.Items is not { } bag)
            {
                return false;
            }

            var after = new Dictionary<string, long>(bag.Where(b => b.Value > 0), StringComparer.Ordinal);
            foreach (var (item, count) in outgoing)
            {
                after[item.ResolvedCode] = after.GetValueOrDefault(item.ResolvedCode) - count;
            }

            foreach (var (item, count) in incoming)
            {
                after[item.ResolvedCode] = after.GetValueOrDefault(item.ResolvedCode) + count;
            }

            return after.Count(a => a.Value > 0 && Combat.FindItem(a.Key) is not null) <= Combat.BagSlots;
        }
    }

    /// <summary>
    /// 원장에 반영된 변화를 이 서버의 가방에도: 골드 <paramref name="gold"/>(음수면 나감), 아이템은 <paramref name="sign"/> × 개수.
    /// 나가서 없어진 장비는 빼고(거래와 같다), 능력치 · 가방 · 모으기 퀘스트를 다시 보낸다.
    /// </summary>
    public void ChangeBag(WorldPlayer player, long gold, IReadOnlyDictionary<string, long> items, int sign)
    {
        lock (player)
        {
            player.Bag.WalletGold += gold;
            if (player.Bag.Items is { } bag)
            {
                foreach (var (code, count) in items)
                {
                    bag[code] = bag.GetValueOrDefault(code) + sign * count;
                }
            }
        }

        if (sign < 0 && items.Count > 0)
        {
            player.Character?.Update(c =>
            {
                foreach (var (slot, equipped) in c.Progress.Equipped.ToArray())
                {
                    if (items.ContainsKey(equipped) && Owned(player, equipped) <= 0)
                    {
                        c.Progress.Equipped.Remove(slot);
                    }
                }
            });
        }

        if (items.Count > 0)
        {
            ApplyStats(player);
        }

        SendInventory(player);
        if (items.Count > 0)
        {
            BagChanged?.Invoke(player);
        }
    }

    /// <summary>가방 전체 (아이템 정의가 있는 것) · 골드(원장 + 아직 반영 안 된 것) · 낀 장비.</summary>
    public void SendInventory(WorldPlayer player)
    {
        if (player.Character is not { } character || Persistence is null)
        {
            return;
        }

        var inventory = new Inventory();
        lock (player)
        {
            if (player.Bag.Items is not { } bag)
            {
                return; // 아직 읽는 중 — 읽으면 보낸다
            }

            foreach (var (code, count) in bag)
            {
                if (count > 0 && Combat.FindItem(code) is { } item)
                {
                    inventory.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)Math.Min(count, uint.MaxValue) });
                }
            }

            var gold = player.Bag.WalletGold + Interlocked.Read(ref player.Bag.GoldEarned);
            inventory.Gold = (uint)Math.Clamp(gold, 0, uint.MaxValue);
        }

        foreach (var (slot, code) in character.Read(c => c.Progress.Equipped.ToArray()))
        {
            if (Combat.FindItem(code) is { } item)
            {
                inventory.Equipped.Add(new EquippedItem { Slot = EquipSlots.Of(slot), ItemId = item.Id });
            }
        }

        Players.Zones.Deliver(player.Session.Id, inventory);
    }
}

/// <summary>플레이어마다의 가방 사본. <c>lock (player)</c> 안에서.</summary>
internal sealed class WorldBag
{
    /// <summary>원장 아이템 코드 → 개수 (입장 뒤 원장을 읽으면). 읽기 전이면 null.</summary>
    public Dictionary<string, long>? Items { get; set; }

    /// <summary>입장 때 원장의 골드 (그 뒤 원장에 바로 반영한 것 포함).</summary>
    public long WalletGold { get; set; }

    /// <summary>그 뒤 이 서버에서 얻어 모으는 골드 (가방에 보이는 골드 = 둘의 합).</summary>
    public long GoldEarned;
}

internal static class WorldBagExtensions
{
    extension(WorldPlayer player)
    {
        internal WorldBag Bag => player.State<WorldBag>();
    }
}
