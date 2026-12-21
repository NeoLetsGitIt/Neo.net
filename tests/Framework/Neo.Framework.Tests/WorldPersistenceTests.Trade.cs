using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Tests;
using Neo.World.Trade;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 플레이어 간 거래 (M8) — 실제 존 서버 · SQLite 원장. 주고받기는 원장 작업 하나(소유자 = 캐릭터, 참조 = 거래 ID)라 모두 되거나 하나도 안 된다.
/// </summary>
public sealed partial class WorldPersistenceTests
{
    private const ushort Stone = 7;
    private const ushort Sword = 1001;
    private const ushort Token = 9;

    private void TradeWorld(Action<WorldOptions>? more = null) => _world = o =>
    {
        o.Combat.Items.Add(new ItemDefinition { Id = Sword, Name = "검", Slot = EquipSlots.Weapon, Attack = 10 });
        o.Combat.Items.Add(new ItemDefinition { Id = Stone, Name = "돌" });
        o.Combat.Items.Add(new ItemDefinition { Id = Token, Name = "증표", Tradable = false });
        o.Trade.CheckInterval = TimeSpan.FromMilliseconds(100);
        more?.Invoke(o);
    };

    private static async Task SeedAsync(ServiceProvider gateway, string characterId, long gold, params (ushort Item, long Count)[] items)
    {
        var changes = new List<AssetChange>();
        if (gold > 0)
        {
            changes.Add(AssetChange.Currency("gold", gold));
        }

        changes.AddRange(items.Select(i => AssetChange.Item($"item.{i.Item}", i.Count)));
        var result = await Ledger(gateway).ApplyAsync(new LedgerOperation(characterId, "test.seed", $"seed:{characterId}", changes));
        Assert.True(result.IsSuccess, result.Error?.Code);
    }

    /// <summary>입장해 가방을 읽을 때까지 (거래는 가방을 읽은 뒤에).</summary>
    private async Task<EntryClient> TraderAsync(ServiceProvider gateway, string userId, CharacterRecord hero)
    {
        var client = await EnterWorldAsync(gateway, userId, hero.CharacterId);
        await client.WaitForAsync<Inventory>(i => i.Items.Count > 0 || i.Gold > 0);
        return client;
    }

    private static TradeOffer Offer(uint gold, params (ushort Item, uint Count)[] items)
    {
        var offer = new TradeOffer { Gold = gold };
        foreach (var (item, count) in items)
        {
            offer.Items.Add(new ItemStack { ItemId = item, Count = count });
        }

        return offer;
    }

    /// <summary>그 동작의 다음 결과 (받은 것은 한 번만 돌려준다).</summary>
    private static async Task<byte> ResultAsync(EntryClient client, byte action)
        => (await client.WaitForAsync<TradeResult>(r => r.Action == action)).Code;

    /// <summary>신청 → 수락 → 창이 열린다 (두 결과를 받아 둔다). 거래 ID.</summary>
    private static async Task<string> OpenTradeAsync(EntryClient from, EntryClient to, string toName)
    {
        await from.SendAsync(new TradeRequest { Target = toName });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(from, TradeActions.Request));
        var requested = await to.WaitForAsync<TradeRequested>();
        await to.SendAsync(new TradeRespond { TradeId = requested.TradeId, Accept = true });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(to, TradeActions.Respond));
        await from.WaitForAsync<TradeState>(s => s.TradeId == requested.TradeId);
        await to.WaitForAsync<TradeState>(s => s.TradeId == requested.TradeId);
        return requested.TradeId;
    }

    private static async Task MoveAsync(EntryClient client, ushort seq, float x, float z)
        => await client.SendAsync(new MoveInput { Seq = seq, X = Q16.Encode(x, 0, 128), Z = Q16.Encode(z, 0, 128) });

    [Fact]
    public async Task Trade_swaps_gold_and_items_in_one_ledger_operation_and_double_confirm_settles_once()
    {
        TradeWorld();
        var server = await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 100, (Sword, 1), (Stone, 5), (Token, 1));
        await SeedAsync(gateway, bo.CharacterId, 0, (Stone, 1));
        var outcomes = new ConcurrentQueue<WorldTradeOutcome>();
        Host(server).TradeClosed += outcomes.Enqueue;

        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);

        // 검을 껴 둔다 — 거래로 넘기면 빠진다
        await a.SendAsync(new Equip { ItemId = Sword });
        Assert.Equal(10, (await a.WaitForAsync<Stats>(s => s.Attack == 10)).Attack);

        // 창이 열리기 전에는 제안할 수 없다
        await a.SendAsync(Offer(1));
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(a, TradeActions.Offer));

        // 신청 (이름은 대소문자 무시) → 받은 쪽에 TradeRequested → 수락하면 둘 다 TradeState
        await a.SendAsync(new TradeRequest { Target = "BO" });
        var requested = await b.WaitForAsync<TradeRequested>();
        Assert.Equal((pia.CharacterId, "Pia"), (requested.FromId, requested.FromName));
        Assert.Equal((TradeResultCodes.Ok, "Bo"), (await a.WaitForAsync<TradeResult>(r => r.Action == TradeActions.Request)).Let(r => (r.Code, r.Name)));

        // 신청한 쪽은 답할 수 없다 · 다른 거래 ID
        await a.SendAsync(new TradeRespond { TradeId = requested.TradeId, Accept = true });
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(a, TradeActions.Respond));
        await b.SendAsync(new TradeRespond { TradeId = "nope", Accept = true });
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(b, TradeActions.Respond));

        await b.SendAsync(new TradeRespond { TradeId = requested.TradeId, Accept = true });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Respond));
        var opened = await a.WaitForAsync<TradeState>();
        Assert.Equal((requested.TradeId, bo.CharacterId, "Bo"), (opened.TradeId, opened.PartnerId, opened.PartnerName));
        Assert.Equal(pia.CharacterId, (await b.WaitForAsync<TradeState>()).PartnerId);

        // 갖고 있지 않은 골드 · 아이템, 거래할 수 없는 아이템 · 모르는 아이템 · 0개 · 같은 아이템 두 번
        await a.SendAsync(Offer(101));
        Assert.Equal(TradeResultCodes.NotOwned, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(Offer(0, (Stone, 6)));
        Assert.Equal(TradeResultCodes.NotOwned, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(Offer(0, (Token, 1)));
        Assert.Equal(TradeResultCodes.NotTradable, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(Offer(0, (999, 1)));
        Assert.Equal(TradeResultCodes.UnknownItem, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(Offer(0, (Stone, 0)));
        Assert.Equal(TradeResultCodes.InvalidOffer, await ResultAsync(a, TradeActions.Offer));
        await a.SendAsync(Offer(0, (Stone, 1), (Stone, 1)));
        Assert.Equal(TradeResultCodes.InvalidOffer, await ResultAsync(a, TradeActions.Offer));

        // 제안: pia 골드 30 · 검 · 돌 2, bo 돌 1
        await a.SendAsync(Offer(30, (Sword, 1), (Stone, 2)));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Offer));
        var seen = await b.WaitForAsync<TradeState>(s => s.TheirGold == 30);
        Assert.Equal([(Sword, 1u), (Stone, 2u)], seen.TheirItems.Select(i => (i.ItemId, i.Count)));
        await b.SendAsync(Offer(0, (Stone, 1)));
        await a.WaitForAsync<TradeState>(s => s.TheirItems.Count == 1);

        // bo 가 잠갔다 — pia 가 아직이라 확정할 수 없다
        await b.SendAsync(new TradeLock());
        await a.WaitForAsync<TradeState>(s => s.TheirLocked);
        await a.SendAsync(new TradeConfirm());
        Assert.Equal(TradeResultCodes.NotLocked, await ResultAsync(a, TradeActions.Confirm));

        // pia 가 제안을 바꾸면 bo 의 잠금이 풀린다
        await a.SendAsync(Offer(40, (Sword, 1), (Stone, 2)));
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Offer));
        var changed = await b.WaitForAsync<TradeState>(s => s.TheirGold == 40);
        Assert.False(changed.MyLocked);

        // 잠그면 더 바꿀 수 없다
        await a.SendAsync(new TradeLock());
        await b.WaitForAsync<TradeState>(s => s.TheirLocked && s.TheirGold == 40);
        await a.SendAsync(Offer(1));
        Assert.Equal(TradeResultCodes.Locked, await ResultAsync(a, TradeActions.Offer));
        await b.SendAsync(new TradeLock());
        await a.WaitForAsync<TradeState>(s => s.MyLocked && s.TheirLocked);

        // 둘 다 확정 — 한쪽은 두 번 (동시에). 주고받기는 한 번만
        await Task.WhenAll(a.SendAsync(new TradeConfirm()), b.SendAsync(new TradeConfirm()), a.SendAsync(new TradeConfirm()));
        var closedA = await a.WaitForAsync<TradeClosed>();
        var closedB = await b.WaitForAsync<TradeClosed>();
        Assert.Equal((requested.TradeId, TradeCloseReasons.Completed), (closedA.TradeId, closedA.Reason));
        Assert.Equal(TradeCloseReasons.Completed, closedB.Reason);

        var ledger = Ledger(gateway);
        Assert.Equal(60, await ledger.GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Equal(40, await ledger.GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold"));
        Assert.Equal((0L, 4L), (await ledger.GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.1001"), await ledger.GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7")));
        Assert.Equal((1L, 2L), (await ledger.GetBalanceAsync(bo.CharacterId, AssetKinds.Item, "item.1001"), await ledger.GetBalanceAsync(bo.CharacterId, AssetKinds.Item, "item.7")));
        Assert.Equal(1L, await ledger.GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.9"));
        await WaitUntilAsync(() => Task.FromResult(!outcomes.IsEmpty));
        var outcome = Assert.Single(outcomes);
        Assert.Equal((requested.TradeId, TradeCloseReasons.Completed), (outcome.TradeId, outcome.Reason));
        Assert.True(outcome.SettleMilliseconds > 0);
        Assert.Equal(0, Host(server).ActiveTrades);

        // 같은 거래 ID 를 다시 보내면 원장은 이미 한 것을 돌려준다 (멱등)
        var replay = await Host(server).Persistence!.Economy.TradeAsync(new WorldTrade(requested.TradeId,
            new WorldTradeOffer(pia.CharacterId, 40, new Dictionary<string, long> { ["item.1001"] = 1, ["item.7"] = 2 }),
            new WorldTradeOffer(bo.CharacterId, 0, new Dictionary<string, long> { ["item.7"] = 1 })));
        Assert.True(replay.IsSuccess);
        Assert.True(replay.Value!.Replayed);
        Assert.Equal(60, await ledger.GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"));

        // 가방 · 장비: pia 는 검을 넘겨 장비 칸이 비고 공격력이 돌아온다
        var bagA = await a.WaitForAsync<Inventory>(i => i.Gold == 60);
        Assert.Empty(bagA.Equipped);
        Assert.DoesNotContain(bagA.Items, i => i.ItemId == Sword);
        Assert.Equal(0, (await a.WaitForAsync<Stats>(s => s.Attack == 0)).Attack);
        var bagB = await b.WaitForAsync<Inventory>(i => i.Gold == 40);
        Assert.Equal([(Stone, 2u), (Sword, 1u)], bagB.Items.Select(i => (i.ItemId, i.Count)).OrderBy(i => i.ItemId));

        // 끝난 뒤의 요청은 거래가 없다 (앞의 확정 두 번은 성공 · 이미 확정 또는 주고받는 중)
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Confirm));
        Assert.Contains(await ResultAsync(a, TradeActions.Confirm), new[] { TradeResultCodes.Ok, TradeResultCodes.Settling });
        await a.SendAsync(new TradeConfirm());
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(a, TradeActions.Confirm));
    }

    [Fact]
    public async Task Trade_closes_on_decline_timeout_cancel_moving_away_zone_transfer_and_disconnect()
    {
        TradeWorld(o =>
        {
            o.Trade.Range = 3;
            o.Trade.KeepRange = 3;
            o.Trade.RequestLifetime = TimeSpan.FromMilliseconds(600);
        });
        var server = await StartServerAsync("zone-a", [1, 2], o => o.ReconnectGrace = TimeSpan.FromSeconds(10),
            exits: [(1, new ZoneExit { X = 61.5f, Z = 60, Width = 1, Height = 8, TargetMapId = 2, TargetX = 64, TargetZ = 64 })]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        var cy = await CreateAsync(gateway, "cy", "Cy");
        await SeedAsync(gateway, pia.CharacterId, 10);
        await SeedAsync(gateway, bo.CharacterId, 10);
        await SeedAsync(gateway, cy.CharacterId, 10);
        var outcomes = new ConcurrentQueue<WorldTradeOutcome>();
        Host(server).TradeClosed += outcomes.Enqueue;
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);
        var c = await TraderAsync(gateway, "cy", cy);

        // 자기 자신 · 없는 이름
        await a.SendAsync(new TradeRequest { Target = "pia" });
        Assert.Equal(TradeResultCodes.Self, await ResultAsync(a, TradeActions.Request));
        await a.SendAsync(new TradeRequest { Target = "nobody" });
        Assert.Equal(TradeResultCodes.NotFound, await ResultAsync(a, TradeActions.Request));

        // 거절 → 둘 다 TradeClosed(거절), 거절한 쪽이 byMe
        await a.SendAsync(new TradeRequest { Target = "bo" });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Request));
        var declined = await b.WaitForAsync<TradeRequested>();
        await b.SendAsync(new TradeRespond { TradeId = declined.TradeId, Accept = false });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Respond));
        Assert.Equal((TradeCloseReasons.Declined, false), (await a.WaitForAsync<TradeClosed>(t => t.TradeId == declined.TradeId)).Let(t => (t.Reason, t.ByMe)));
        Assert.Equal((TradeCloseReasons.Declined, true), (await b.WaitForAsync<TradeClosed>(t => t.TradeId == declined.TradeId)).Let(t => (t.Reason, t.ByMe)));

        // 답이 없으면 끝난다
        await a.SendAsync(new TradeRequest { Target = "bo" });
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Request));
        var ignored = await b.WaitForAsync<TradeRequested>();
        Assert.Equal(TradeCloseReasons.Expired, (await a.WaitForAsync<TradeClosed>(t => t.TradeId == ignored.TradeId)).Reason);
        await b.SendAsync(new TradeRespond { TradeId = ignored.TradeId, Accept = true });
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(b, TradeActions.Respond));

        // 거래 중인 사람에게는 신청할 수 없고, 거래 중에는 신청할 수 없다 · 취소
        var cancelled = await OpenTradeAsync(a, b, "bo");
        await c.SendAsync(new TradeRequest { Target = "bo" });
        Assert.Equal(TradeResultCodes.PartnerBusy, await ResultAsync(c, TradeActions.Request));
        await a.SendAsync(new TradeRequest { Target = "cy" });
        Assert.Equal(TradeResultCodes.AlreadyTrading, await ResultAsync(a, TradeActions.Request));

        // 둘 다 아무것도 올리지 않았다 — 잠글 수는 있지만 확정은 InvalidOffer
        await a.SendAsync(new TradeLock());
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(a, TradeActions.Lock));
        await b.SendAsync(new TradeLock());
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Lock));
        await a.SendAsync(new TradeConfirm());
        Assert.Equal(TradeResultCodes.InvalidOffer, await ResultAsync(a, TradeActions.Confirm));
        await b.SendAsync(new TradeCancel());
        Assert.Equal(TradeResultCodes.Ok, await ResultAsync(b, TradeActions.Cancel));
        Assert.Equal((TradeCloseReasons.Cancelled, false), (await a.WaitForAsync<TradeClosed>(t => t.TradeId == cancelled)).Let(t => (t.Reason, t.ByMe)));
        await b.SendAsync(new TradeCancel());
        Assert.Equal(TradeResultCodes.NoTrade, await ResultAsync(b, TradeActions.Cancel));

        // 창이 열린 채 멀어지면 (3m 넘게) 닫힌다 — 멀리서는 신청도 안 된다
        var walked = await OpenTradeAsync(a, b, "bo");
        await MoveAsync(a, 1, 67.5f, 64);
        Assert.Equal(TradeCloseReasons.TooFar, (await b.WaitForAsync<TradeClosed>(t => t.TradeId == walked)).Reason);
        await a.WaitForAsync<TradeClosed>(t => t.TradeId == walked);
        await a.SendAsync(new TradeRequest { Target = "bo" });
        Assert.Equal(TradeResultCodes.TooFar, await ResultAsync(a, TradeActions.Request));
        await Task.Delay(700); // 이동 예산이 다시 찬다
        await MoveAsync(a, 2, 64, 64);
        await a.WaitForAsync<MoveAck>(m => m.Seq == 2);

        // 존 이동(출구)으로 떠나면 닫힌다
        var moved = await OpenTradeAsync(a, b, "bo");
        await MoveAsync(b, 1, 61.8f, 64); // 출구 — 거리(2.2m)로는 닫히지 않는다
        Assert.Equal((TradeCloseReasons.Left, false), (await a.WaitForAsync<TradeClosed>(t => t.TradeId == moved)).Let(t => (t.Reason, t.ByMe)));
        Assert.True((await b.WaitForAsync<TradeClosed>(t => t.TradeId == moved)).ByMe);
        await b.WaitForAsync<ZoneInfo>(i => i.MapId == 2);
        await c.SendAsync(new TradeRequest { Target = "bo" });
        Assert.Equal(TradeResultCodes.TooFar, await ResultAsync(c, TradeActions.Request)); // 다른 존

        // 끊기면 (재접속 유예 안이어도) 닫힌다
        var dropped = await OpenTradeAsync(c, a, "pia");
        await c.SendAsync(Offer(5));
        await a.WaitForAsync<TradeState>(s => s.TheirGold == 5);
        a.Dispose();
        Assert.Equal((TradeCloseReasons.Left, false), (await c.WaitForAsync<TradeClosed>(t => t.TradeId == dropped)).Let(t => (t.Reason, t.ByMe)));
        await WaitUntilAsync(() => Task.FromResult(Host(server).ActiveTrades == 0));

        // 아무것도 오가지 않았다
        foreach (var hero in new[] { pia, bo, cy })
        {
            Assert.Equal(10, await Ledger(gateway).GetBalanceAsync(hero.CharacterId, AssetKinds.Currency, "gold"));
        }

        Assert.DoesNotContain(outcomes, o => o.Reason == TradeCloseReasons.Completed);
    }

    [Fact]
    public async Task Trade_settlement_fails_whole_when_an_offer_was_spent_elsewhere_or_the_bag_is_full()
    {
        TradeWorld(o => o.Combat.BagSlots = 2);
        await StartServerAsync("zone-a", [1]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 50, (Stone, 3), (Sword, 1));
        await SeedAsync(gateway, bo.CharacterId, 20, (Token, 1), (12, 1));
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);

        async Task<TradeClosed> SettleAsync(string tradeId)
        {
            await a.SendAsync(new TradeLock());
            await b.SendAsync(new TradeLock());
            await a.WaitForAsync<TradeState>(s => s.TradeId == tradeId && s.MyLocked && s.TheirLocked);
            await a.SendAsync(new TradeConfirm());
            await b.SendAsync(new TradeConfirm());
            await b.WaitForAsync<TradeClosed>(t => t.TradeId == tradeId);
            return await a.WaitForAsync<TradeClosed>(t => t.TradeId == tradeId);
        }

        // 잠근 뒤 다른 곳(다른 서버 · 상점 등)에서 돌을 써 버렸다 — 원장이 잔액 부족으로 거절, 아무것도 바뀌지 않는다
        var spent = await OpenTradeAsync(a, b, "bo");
        await a.SendAsync(Offer(10, (Stone, 3)));
        await b.SendAsync(Offer(5));
        await b.WaitForAsync<TradeState>(s => s.TheirItems.Count == 1);
        await a.WaitForAsync<TradeState>(s => s.TheirGold == 5);
        Assert.True((await Ledger(gateway).ApplyAsync(new LedgerOperation(pia.CharacterId, "test.shop", "shop-1", [AssetChange.Item("item.7", -1)]))).IsSuccess);
        Assert.Equal(TradeCloseReasons.NotOwned, (await SettleAsync(spent)).Reason);
        Assert.Equal((50L, 2L, 20L), (
            await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold"),
            await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7"),
            await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold")));

        // bo 의 가방은 두 칸 — 증표 하나 (12번은 정의가 없어 칸을 차지하지 않는다). 돌 · 검을 받으면 셋이라 넘친다
        var full = await OpenTradeAsync(a, b, "bo");
        await a.SendAsync(Offer(0, (Stone, 1), (Sword, 1)));
        await b.WaitForAsync<TradeState>(s => s.TradeId == full && s.TheirItems.Count == 2);
        var closed = await SettleAsync(full);
        Assert.Equal(TradeCloseReasons.BagFull, closed.Reason);
        Assert.False(closed.ByMe);
        Assert.True(b.Received<TradeClosed>().Single(t => t.TradeId == full).ByMe);
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.1001"));

        // 한 종류면 들어간다
        var fits = await OpenTradeAsync(a, b, "bo");
        await a.SendAsync(Offer(0, (Sword, 1)));
        await b.WaitForAsync<TradeState>(s => s.TradeId == fits && s.TheirItems.Count == 1);
        Assert.Equal(TradeCloseReasons.Completed, (await SettleAsync(fits)).Reason);
        Assert.Equal(1, await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Item, "item.1001"));
    }

    [Fact]
    public async Task Trade_settles_once_when_the_ledger_reply_is_lost_and_finishes_when_a_side_drops_mid_settlement()
    {
        TradeWorld();
        var hook = new LedgerHook();
        _ledgerHook = hook;
        var server = await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.Zero);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateAsync(gateway, "bo", "Bo");
        await SeedAsync(gateway, pia.CharacterId, 0, (Stone, 4));
        await SeedAsync(gateway, bo.CharacterId, 25);
        var outcomes = new ConcurrentQueue<WorldTradeOutcome>();
        Host(server).TradeClosed += outcomes.Enqueue;
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);

        var tradeId = await OpenTradeAsync(a, b, "bo");
        await a.SendAsync(Offer(0, (Stone, 4)));
        await b.SendAsync(Offer(25));
        await a.WaitForAsync<TradeState>(s => s.TheirGold == 25 && s.MyItems.Count == 1);
        await a.SendAsync(new TradeLock());
        await b.SendAsync(new TradeLock());
        await b.WaitForAsync<TradeState>(s => s.MyLocked && s.TheirLocked);

        // 원장 작업을 붙잡아 둔다 — 그 사이 pia 가 끊긴다 (유예 0 — 바로 퇴장 · 저장). 주고받는 중이라 취소할 수 없다
        hook.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hook.LoseNextReply = true;
        await a.SendAsync(new TradeConfirm());
        await b.SendAsync(new TradeConfirm());
        await hook.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await b.SendAsync(new TradeCancel());
        Assert.Equal(TradeResultCodes.Settling, await ResultAsync(b, TradeActions.Cancel));
        a.Dispose();
        await WaitUntilAsync(() => Task.FromResult(!Host(server).TryGetPlayer("pia", out _)));

        // 놓아준다: 첫 번째는 반영되고 응답을 잃는다 → 같은 거래 ID 로 다시 → 원장은 이미 한 것을 돌려준다 → 완료
        hook.Hold.SetResult();
        Assert.Equal(TradeCloseReasons.Completed, (await b.WaitForAsync<TradeClosed>(t => t.TradeId == tradeId)).Reason);
        Assert.Equal(2, hook.Calls);
        Assert.Equal((0L, 25L), (await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Item, "item.7"), await Ledger(gateway).GetBalanceAsync(pia.CharacterId, AssetKinds.Currency, "gold")));
        Assert.Equal((4L, 0L), (await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Item, "item.7"), await Ledger(gateway).GetBalanceAsync(bo.CharacterId, AssetKinds.Currency, "gold")));
        Assert.Equal(TradeCloseReasons.Completed, Assert.Single(outcomes).Reason);

        // 다시 들어온 pia 는 원장에서 읽은 가방을 받는다
        var again = await EnterWorldAsync(gateway, "pia", pia.CharacterId);
        Assert.Equal(25u, (await again.WaitForAsync<Inventory>(i => i.Gold > 0)).Gold);
    }

    /// <summary>존 서버의 원장 호출 가로채기: 거래 작업을 붙잡고(<see cref="Hold"/>) · 반영한 뒤 응답을 잃는다(<see cref="LoseNextReply"/>).</summary>
    internal sealed class LedgerHook
    {
        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public volatile bool LoseNextReply;

        public int Calls;

        /// <summary>가로챌 원장 작업 사유.</summary>
        public string Reason { get; set; } = WorldLedgerReasons.Trade;
    }

    private sealed class HookedLedger(ILedgerService inner, LedgerHook hook) : ILedgerService
    {
        public async Task<Neo.Core.Results.Result<LedgerReceiptDto>> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Reason != hook.Reason)
            {
                return await inner.ApplyAsync(operation, cancellationToken);
            }

            Interlocked.Increment(ref hook.Calls);
            hook.Entered.TrySetResult();
            if (hook.Hold is { } hold)
            {
                await hold.Task;
            }

            var result = await inner.ApplyAsync(operation, cancellationToken);
            if (hook.LoseNextReply)
            {
                hook.LoseNextReply = false;
                throw new TimeoutException("응답을 잃었다 (테스트)");
            }

            return result;
        }

        public Task<WalletDto> GetWalletAsync(string ownerId, CancellationToken cancellationToken = default) => inner.GetWalletAsync(ownerId, cancellationToken);

        public Task<long> GetBalanceAsync(string ownerId, string kind, string code, CancellationToken cancellationToken = default) => inner.GetBalanceAsync(ownerId, kind, code, cancellationToken);

        public Task<LedgerPageDto> GetLedgerAsync(string ownerId, long? before = null, int take = 50, CancellationToken cancellationToken = default) => inner.GetLedgerAsync(ownerId, before, take, cancellationToken);
    }

    private LedgerHook? _ledgerHook;
}
