using Microsoft.Extensions.Logging;
using Neo.Economy.Contracts;
using Neo.World.Entry;
using Neo.World.Party;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Characters;

/// <summary>
/// 보상 (M6): 몬스터를 잡으면 경험치(레벨 업 · 캐릭터에 저장) · 골드(원장에 모아) · 아이템 드롭(원장에 바로, 참조 ID 로 한 번만). 저장을 켰을 때만 준다.
/// </summary>
public sealed class WorldRewards(WorldFeatureContext context, WorldInventory inventory, WorldPartyFeature party, ILogger<WorldRewards> logger) : WorldFeature(context, logger)
{
    private readonly WorldInventory _inventory = inventory;
    private readonly WorldPartyFeature _party = party;

    /// <summary>드롭은 다시 받을 길이 없어 다른 기능보다 오래 다시 보낸다 (모두 약 2초).</summary>
    private const int DropAttempts = 7;
    private readonly string _run = Convert.ToHexString(Guid.NewGuid().ToByteArray(), 0, 4).ToLowerInvariant();
    private long _dropSequence;

    /// <summary>
    /// 플레이어가 골드를 주웠다 (<see cref="ZoneDefinition.GoldPickups"/>): 사용자 ID, 양. <b>존 틱 스레드에서</b> 불린다 — 오래 걸리는 일은 하지 않는다.
    /// 저장을 켰으면 이 이벤트 전에 캐릭터의 골드로 모아 둔다.
    /// </summary>
    public event Action<string, int>? GoldPicked;

    /// <summary>플레이어가 몬스터를 잡았다: 사용자 ID, 몬스터 종류 ID. <b>존 틱 스레드에서</b> 불린다.</summary>
    public event Action<string, int>? MonsterKilled;

    /// <summary>몬스터를 잡아 나눈 사람들 (잡은 사람 먼저), 몬스터 종류 — 존 틱 스레드에서.</summary>
    internal event Action<IReadOnlyList<WorldPlayer>, int>? KillShared;

    protected internal override void Register(WorldFeatureRegistry registry)
    {
        Players.Zones.GoldPicked += OnGoldPicked;
        Players.Zones.MonsterKilled += OnMonsterKilled;
    }

    private void OnGoldPicked(Zone zone, long sessionId, int amount)
    {
        if (Players.TryGetBySession(sessionId, out var player))
        {
            _inventory.AddGold(player, amount);
            GoldPicked?.Invoke(player.UserId, amount);
        }
    }

    /// <summary>
    /// 잡았다 (존 틱 스레드): 근처 파티원(<paramref name="shares"/> — 잡은 사람 먼저, 존이 고른다)과 나눈다.
    /// 경험치 = 몬스터 경험치 × (1 + 보너스 × (n − 1)) / n 씩. 골드 · 아이템은 분배 규칙 — 자유면 잡은 사람, 순서대로면 골드는 나누고(나머지는 잡은 사람) 아이템은 차례로.
    /// </summary>
    private void OnMonsterKilled(Zone zone, long sessionId, MonsterDefinition monster, uint entityId, IReadOnlyList<long> shares)
    {
        if (!Players.TryGetBySession(sessionId, out var player))
        {
            return;
        }

        if (Persistence is not null && player.Character is not null)
        {
            var group = _party.SharingGroup(player, shares);
            var exp = group.Count == 1 ? monster.Exp : (int)Math.Floor(monster.Exp * (1 + Options.Party.ExpBonusPerMember * (group.Count - 1)) / group.Count);
            foreach (var member in group)
            {
                _inventory.GrantExp(member, monster.Exp > 0 ? Math.Max(1, exp) : 0);
            }

            KillShared?.Invoke(group, monster.Id);

            var gold = monster.GoldMax > 0 ? Random.Shared.Next(monster.GoldMin, monster.GoldMax + 1) : 0;
            List<(ItemDefinition Item, int Count)>? items = null;
            foreach (var drop in monster.Drops)
            {
                if (Random.Shared.NextDouble() < drop.Chance && Combat.FindItem(drop.Item) is { } item)
                {
                    (items ??= []).Add((item, Random.Shared.Next(drop.Min, drop.Max + 1)));
                }
            }

            var roundRobin = group.Count > 1 && _party.IsRoundRobin(player);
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
                    var turn = (int)(_party.NextLootTurn(player) % (uint)group.Count);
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
            _inventory.AddGold(player, gold);
        }

        if (items is null)
        {
            if (gold > 0)
            {
                SendLoot(player, entityId, gold, null);
                _inventory.SendInventory(player);
            }

            return;
        }

        var reference = $"{ServerId}:{character.CharacterId}:drop:{_run}.{Interlocked.Increment(ref _dropSequence)}";
        _ = GrantDropAsync(player, character.CharacterId, reference, entityId, gold, items);
    }

    /// <summary>아이템 드롭을 원장에 반영한다 — 실패하면 같은 참조 ID 로 다시 (원장이 한 번만 반영). 반영되면 가방을 고쳐 보낸다.</summary>
    private async Task GrantDropAsync(WorldPlayer player, string characterId, string reference, uint entityId, int gold, List<(ItemDefinition Item, int Count)> items)
    {
        var changes = items.GroupBy(i => i.Item.ResolvedCode).Select(g => AssetChange.Item(g.Key, g.Sum(i => i.Count))).ToList();
        try
        {
            var outcome = await WorldLedger.ApplyAsync(
                () => Persistence!.Economy.ChangeAsync(characterId, WorldLedgerReasons.Loot, reference, changes), WorldLedgerReasons.Loot, reference, DropAttempts, Logger).ConfigureAwait(false);
            if (outcome is not (WorldLedgerOutcome.Applied or WorldLedgerOutcome.Replayed))
            {
                Logger.LogError("드롭을 반영하지 못했다 — 버린다: {Character} {Reference} ({Outcome})", characterId, reference, outcome);
                return;
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "드롭을 반영하지 못했다 — 버린다: {Character} {Reference}", characterId, reference);
            return;
        }

        lock (player)
        {
            if (player.Bag.Items is { } bag)
            {
                foreach (var (item, count) in items)
                {
                    bag[item.ResolvedCode] = bag.GetValueOrDefault(item.ResolvedCode) + count;
                }
            }
        }

        SendLoot(player, entityId, gold, items);
        _inventory.SendChanges(player);
    }

    private void SendLoot(WorldPlayer player, uint entityId, int gold, List<(ItemDefinition Item, int Count)>? items)
    {
        var loot = new LootReceived { SourceId = entityId, Gold = (uint)gold };
        foreach (var (item, count) in items ?? [])
        {
            loot.Items.Add(new ItemStack { ItemId = item.Id, Count = (uint)count });
        }

        Players.Zones.Deliver(player.Session.Id, loot);
    }
}
