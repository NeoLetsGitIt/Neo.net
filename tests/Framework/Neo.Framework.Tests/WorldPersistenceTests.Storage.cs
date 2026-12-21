using Microsoft.Extensions.DependencyInjection;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Storage;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 계정 창고 (M9) — 실제 존 서버 · SQLite 원장. 내용은 원장(소유자 account:{계정})에만, 넣기 · 꺼내기는 캐릭터 ↔ 계정 원장 작업 하나.
/// 같은 계정의 다른 캐릭터가 꺼내고, 캐릭터 귀속은 넣을 수 없고, 응답을 잃어도 · 서버가 바뀌는 순간에도 복사되지 않는다.
/// </summary>
public sealed partial class WorldPersistenceTests
{
    private const ushort Ring = 20;     // 계정 귀속
    private const ushort Badge = 21;    // 캐릭터 귀속
    private const ushort Banker = 50;   // 맵 1
    private const ushort Banker2 = 51;  // 맵 2

    private void StorageWorld(Action<WorldOptions>? more = null) => _world = o =>
    {
        o.Combat.Items.Add(new ItemDefinition { Id = Sword, Name = "검", Slot = EquipSlots.Weapon, Attack = 10 });
        o.Combat.Items.Add(new ItemDefinition { Id = Stone, Name = "돌" });
        o.Combat.Items.Add(new ItemDefinition { Id = Token, Name = "증표", Tradable = false });
        o.Combat.Items.Add(new ItemDefinition { Id = Ring, Name = "가문 반지", Bind = ItemBinds.Account });
        o.Combat.Items.Add(new ItemDefinition { Id = Badge, Name = "명예 휘장", Bind = ItemBinds.Character });
        foreach (var zone in o.Zones)
        {
            zone.SpawnX = 64;
            zone.SpawnZ = 64;
        }

        o.Storage.Range = 4;
        o.Storage.Npcs.Add(new StorageNpcDefinition { Id = Banker, Name = "창고지기", MapId = 1, X = 64, Z = 66 });
        o.Storage.Npcs.Add(new StorageNpcDefinition { Id = Banker2, Name = "숲 창고지기", MapId = 2, X = 64, Z = 66 });
        more?.Invoke(o);
    };

    private static StorageDeposit Deposit(uint gold, params (ushort Item, uint Count)[] items)
    {
        var deposit = new StorageDeposit { Gold = gold };
        deposit.Items.AddRange(items.Select(i => new ItemStack { ItemId = i.Item, Count = i.Count }));
        return deposit;
    }

    private static StorageWithdraw Withdraw(uint gold, params (ushort Item, uint Count)[] items)
    {
        var withdraw = new StorageWithdraw { Gold = gold };
        withdraw.Items.AddRange(items.Select(i => new ItemStack { ItemId = i.Item, Count = i.Count }));
        return withdraw;
    }

    private static async Task<StorageResult> StorageResultAsync(EntryClient client, byte action)
        => await client.WaitForAsync<StorageResult>(r => r.Action == action);

    private static async Task<byte> StorageCodeAsync(EntryClient client, byte action) => (await StorageResultAsync(client, action)).Code;

    private static async Task<StorageContents> OpenStorageAsync(EntryClient client, ushort npc)
    {
        await client.SendAsync(new StorageOpen { NpcId = npc });
        return await client.WaitForAsync<StorageContents>(c => c.NpcId == npc);
    }

    private static long Count(StorageContents contents, ushort item) => contents.Items.Where(i => i.ItemId == item).Sum(i => (long)i.Count);

    [Fact]
    public async Task Account_storage_is_shared_by_the_characters_of_one_account_and_refuses_character_bound_items()
    {
        StorageWorld(o => o.Storage.Slots = 3);
        await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.Zero);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "acct", "Pia");
        var pib = await CreateAsync(gateway, "acct", "Pib");
        await SeedAsync(gateway, pia.CharacterId, 100, (Sword, 1), (Stone, 5), (Token, 1), (Ring, 1), (Badge, 1));
        var a = await TraderAsync(gateway, "acct", pia);
        var catalog = await a.WaitForAsync<StorageCatalog>();
        Assert.Equal((3, 2), ((int)catalog.Slots, catalog.Npcs.Count));
        Assert.Equal(("창고지기", 1, 64, 66), catalog.Npcs[0].Let(n => (n.Name, (int)n.MapId, (int)n.X, (int)n.Z)));
        Assert.False(new ItemDefinition { Bind = ItemBinds.Account }.CanTrade); // 계정 귀속은 거래 불가, 창고는 된다
        Assert.True(new ItemDefinition { Bind = ItemBinds.Account }.CanStore);

        // 열지 않음 · 모르는 NPC · 다른 맵의 NPC
        await a.SendAsync(Deposit(1));
        Assert.Equal(StorageResultCodes.NotOpen, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(new StorageOpen { NpcId = 99 });
        Assert.Equal(StorageResultCodes.NotFound, await StorageCodeAsync(a, StorageActions.Open));
        await a.SendAsync(new StorageOpen { NpcId = Banker2 });
        Assert.Equal(StorageResultCodes.TooFar, await StorageCodeAsync(a, StorageActions.Open));
        var empty = await OpenStorageAsync(a, Banker);
        Assert.Equal((0u, 0, 3), (empty.Gold, empty.Items.Count, (int)empty.Slots));

        // 검증: 캐릭터 귀속 · 갖고 있지 않음 · 0 · 겹침 · 모르는 아이템
        await a.SendAsync(Deposit(0, (Badge, 1)));
        Assert.Equal((StorageResultCodes.CharacterBound, Badge), (await StorageResultAsync(a, StorageActions.Deposit)).Let(r => (r.Code, r.ItemId)));
        await a.SendAsync(Deposit(0, (Stone, 6)));
        Assert.Equal(StorageResultCodes.NotOwned, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(Deposit(101));
        Assert.Equal(StorageResultCodes.NotOwned, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(Deposit(0));
        Assert.Equal(StorageResultCodes.InvalidAmount, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(Deposit(0, (Stone, 1), (Stone, 1)));
        Assert.Equal(StorageResultCodes.InvalidAmount, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(Deposit(0, (999, 1)));
        Assert.Equal(StorageResultCodes.NotFound, await StorageCodeAsync(a, StorageActions.Deposit));

        // 낀 검 · 골드 · 돌 · 계정 반지를 한 번에 — 원장 작업 하나, 검은 빠진다
        await a.SendAsync(new Equip { ItemId = Sword });
        await a.WaitForAsync<Stats>(s => s.Attack == 10);
        await a.SendAsync(Deposit(40, (Sword, 1), (Stone, 3), (Ring, 1)));
        Assert.Equal(StorageResultCodes.Ok, await StorageCodeAsync(a, StorageActions.Deposit));
        var stored = await a.WaitForAsync<StorageContents>(c => c.Gold == 40);
        Assert.Equal((1L, 3L, 1L), (Count(stored, Sword), Count(stored, Stone), Count(stored, Ring)));
        var bag = await a.WaitForAsync<Inventory>(i => i.Gold == 60);
        Assert.DoesNotContain(bag.Items, i => i.ItemId is Sword or Ring);
        Assert.Empty(bag.Equipped);
        Assert.True((await a.WaitForAsync<Stats>(s => s.Attack < 10)).Attack < 10);
        var owner = WorldStorageOptions.Owner("acct");
        Assert.Equal(40, await Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Currency, "gold"));
        Assert.Equal(3, await Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Item, $"item.{Stone}"));
        var entries = (await Ledger(gateway).GetLedgerAsync(owner)).Entries;
        Assert.Equal(4, entries.Count);                                   // 골드 · 검 · 돌 · 반지 — 작업 하나
        Assert.Single(entries.Select(e => e.OperationId).Distinct());
        Assert.All(entries, e => Assert.Equal(WorldLedgerReasons.Storage, e.Reason));
        Assert.Matches($"^{pia.CharacterId}:storage-deposit:[0-9a-f]{{32}}$", entries[0].ReferenceId);

        // 칸 3 (종류) — 거래 불가지만 귀속 없는 증표는 넣을 수 있지만 네 번째 칸이라 가득
        await a.SendAsync(Deposit(0, (Token, 1)));
        Assert.Equal(StorageResultCodes.StorageFull, await StorageCodeAsync(a, StorageActions.Deposit));
        await a.SendAsync(Deposit(0, (Stone, 2))); // 이미 있는 종류는 칸을 더 쓰지 않는다
        Assert.Equal(StorageResultCodes.Ok, await StorageCodeAsync(a, StorageActions.Deposit));

        // 같은 계정의 다른 캐릭터가 꺼낸다 (나가고 들어오면 창고는 닫힌다)
        a.Dispose();
        await WaitUntilAsync(async () => await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("acct") is null);
        var b = await EnterWorldAsync(gateway, "acct", pib.CharacterId);
        await b.WaitForAsync<StorageCatalog>();
        await b.SendAsync(Withdraw(1));
        Assert.Equal(StorageResultCodes.NotOpen, await StorageCodeAsync(b, StorageActions.Withdraw));
        var shared = await OpenStorageAsync(b, Banker);
        Assert.Equal((40u, 5L), (shared.Gold, Count(shared, Stone)));
        await b.SendAsync(Withdraw(0, (Stone, 6)));
        Assert.Equal(StorageResultCodes.NotOwned, await StorageCodeAsync(b, StorageActions.Withdraw));
        await b.SendAsync(Withdraw(40, (Ring, 1), (Sword, 1)));
        Assert.Equal(StorageResultCodes.Ok, await StorageCodeAsync(b, StorageActions.Withdraw));
        var got = await b.WaitForAsync<Inventory>(i => i.Gold == 40);
        Assert.Contains(got.Items, i => i.ItemId == Ring);
        Assert.Contains(got.Items, i => i.ItemId == Sword);
        Assert.Equal((0u, 1), (await b.WaitForAsync<StorageContents>(c => c.Gold == 0)).Let(c => (c.Gold, c.Items.Count)));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(pib.CharacterId, AssetKinds.Item, $"item.{Ring}"));
        Assert.Equal(0, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, $"item.{Ring}"));
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, $"item.{Badge}")); // 귀속은 그대로
    }

    [Fact]
    public async Task Account_storage_never_duplicates_on_a_lost_ledger_reply_concurrent_requests_or_a_login_moving_to_another_server()
    {
        StorageWorld();
        var hook = _ledgerHook = new LedgerHook { Reason = WorldLedgerReasons.Storage };
        var serverA = await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "acct", "Pia");                // zone-a
        var pib = await CreateOnMapAsync(gateway, "acct", "Pib", 2);       // zone-b
        await SeedAsync(gateway, pia.CharacterId, 100, (Stone, 4));
        var a = await TraderAsync(gateway, "acct", pia);
        await OpenStorageAsync(a, Banker);

        // 응답을 잃은 넣기: 원장은 반영했다 → 같은 참조 ID 로 다시 → 한 번만
        hook.LoseNextReply = true;
        await a.SendAsync(Deposit(30, (Stone, 4)));
        Assert.Equal(StorageResultCodes.Ok, await StorageCodeAsync(a, StorageActions.Deposit));
        Assert.Equal(2, hook.Calls);
        var owner = WorldStorageOptions.Owner("acct");
        Assert.Equal((30L, 4L), (await Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Currency, "gold"), await Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Item, $"item.{Stone}")));
        Assert.Equal(70, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Equal(70u, (await a.WaitForAsync<Inventory>(i => i.Gold == 70)).Gold);

        // 같은 계정의 요청은 하나씩 — 꺼내기를 붙잡은 동안 다음 요청은 Busy
        hook.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = hook.Calls;
        await a.SendAsync(Withdraw(30, (Stone, 4)));
        await WaitUntilAsync(() => Task.FromResult(Volatile.Read(ref hook.Calls) > entered));
        await a.SendAsync(Withdraw(30));
        Assert.Equal(StorageResultCodes.Busy, await StorageCodeAsync(a, StorageActions.Withdraw));

        // 붙잡힌 채 같은 계정이 다른 캐릭터로 다른 서버에 들어온다 → 앞 세션은 쫓겨난다. 놓아주면 앞 꺼내기는 반영된다
        var b = await EnterWorldAsync(gateway, "acct", pib.CharacterId);
        Assert.Equal(WorldKickReasons.Duplicate, (await a.WaitForAsync<Kicked>()).Reason);
        var hold = hook.Hold;
        hook.Hold = null;
        hold.SetResult();
        await WaitUntilAsync(async () => await Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Currency, "gold") == 0);

        // 새 캐릭터는 빈 창고를 본다 — 같은 것을 다시 꺼낼 수 없다 (원장이 정본)
        var seen = await OpenStorageAsync(b, Banker2);
        Assert.Equal((0u, 0), (seen.Gold, seen.Items.Count));
        await b.SendAsync(Withdraw(30, (Stone, 4)));
        Assert.Equal(StorageResultCodes.NotOwned, await StorageCodeAsync(b, StorageActions.Withdraw));
        Assert.Equal((100L, 4L), (await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"), await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, $"item.{Stone}")));
        Assert.Equal(0, await Ledger(gateway).GetBalanceAsync(pib.CharacterId, AssetKinds.Currency, "gold"));
        GC.KeepAlive(serverA);
    }
}
