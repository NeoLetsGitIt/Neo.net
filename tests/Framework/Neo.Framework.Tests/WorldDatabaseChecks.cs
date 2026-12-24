// 월드 캐릭터 · 원장 DB 점검 (M4) — SQLite 파일 DB(Neo.Framework.Tests)와 DB 엔진 4종(Neo.Integration.Tests, 링크한 같은 파일)에서 같이 돈다.
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.Core.Results;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World.Characters;
using Neo.World.Guild;
using Neo.World.Auction;
using Neo.World.Mail;
using Neo.World.Protocol;
using Microsoft.Extensions.Options;

namespace Neo.World.Tests;

/// <summary>캐릭터 테이블 + 원장을 한 DB 에 (서비스의 DbContext 와 같은 모양).</summary>
public sealed class WorldDbTestContext(DbContextOptions<WorldDbTestContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.AddNeoWorldCharacters();
        modelBuilder.AddNeoWorldGuilds();
        modelBuilder.AddNeoWorldMail();
        modelBuilder.AddNeoWorldAuctions();
        modelBuilder.AddNeoEconomy();
    }
}

public static class WorldDatabaseChecks
{
    /// <summary>캐릭터 저장소(이름 고유 · 상한 · 낙관적 동시성 저장)와 원장(거래 한 작업 · 골드 반영 재시도)을 확인한다.</summary>
    public static async Task RunAsync(IServiceProvider services)
    {
        var store = new EfCharacterStore<WorldDbTestContext>(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);

        // ── 캐릭터: 만들기 · 이름 고유(대소문자 무시) · 계정 상한 · 목록 · 지우기
        var hero = (await store.CreateAsync("u1", "Hero_한글", 1, -1, -1, 2)).Value!;
        Assert.Equal(1, hero.Version);
        Assert.Equal(WorldCharacterErrors.NameTaken, (await store.CreateAsync("u2", "HERO_한글", 1, -1, -1, 2)).Error.Code);
        var second = (await store.CreateAsync("u1", "Second", 2, 3, 4, 2)).Value!;
        Assert.Equal(WorldCharacterErrors.Limit, (await store.CreateAsync("u1", "Third", 1, -1, -1, 2)).Error.Code);
        Assert.Equal(["Hero_한글", "Second"], (await store.ListAsync("u1")).Select(c => c.Name).Order(StringComparer.Ordinal));
        Assert.False(await store.DeleteAsync("u2", second.Id)); // 남의 캐릭터
        Assert.True(await store.DeleteAsync("u1", second.Id));
        Assert.Null(await store.GetAsync(second.Id));

        // 같은 이름을 동시에 — 하나만 (고유 인덱스 · 엔진마다 다른 키 충돌 오류 번호)
        var racing = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => store.CreateAsync("racer" + i, "Racer", 1, -1, -1, 4))));
        Assert.Single(racing, r => r.IsSuccess);
        Assert.All(racing.Where(r => !r.IsSuccess), r => Assert.Equal(WorldCharacterErrors.NameTaken, r.Error.Code));

        // ── 저장: 읽은 버전일 때만, 다르면 충돌(덮어쓰지 않음)
        var progress = new CharacterProgress { Quests = { ["q1"] = 2 }, Skills = { ["slash"] = 3 }, Equipped = { ["weapon"] = "sword.iron" }, Bound = { ["potion.small"] = 5 } };
        var saved = await store.SaveAsync(new CharacterSnapshot(hero.Id, 1, 7, 10.5f, 20.25f, 3, 1234, progress.ToJson()));
        Assert.Equal(new CharacterSaveResult(CharacterSaveStatus.Saved, 2), saved);
        Assert.Equal(new CharacterSaveResult(CharacterSaveStatus.Conflict, 2), await store.SaveAsync(new CharacterSnapshot(hero.Id, 1, 9, 0, 0, 99, 0, "{}")));
        Assert.Equal(CharacterSaveStatus.NotFound, (await store.SaveAsync(new CharacterSnapshot(second.Id, 1, 1, 0, 0, 1, 0, "{}"))).Status);
        var loaded = (await store.GetAsync(hero.Id))!;
        Assert.Equal((7, 10.5f, 20.25f, 3, 1234L, 2L), (loaded.MapId, loaded.X, loaded.Z, loaded.Level, loaded.Exp, loaded.Version));
        var back = CharacterProgress.FromJson(loaded.Progress);
        Assert.Equal(2, back.Quests["q1"]);
        Assert.Equal("sword.iron", back.Equipped["weapon"]);
        Assert.Equal(5, back.Bound["potion.small"]);

        // 같은 버전으로 동시에 저장 — 하나만 쓴다
        var writes = await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Task.Run(() => store.SaveAsync(new CharacterSnapshot(hero.Id, 2, 7, i, i, 4, 0, "{}")))));
        Assert.Single(writes, w => w.Status == CharacterSaveStatus.Saved);
        Assert.Equal(3, (await store.GetAsync(hero.Id))!.Version);

        // ── 원장: 거래는 한 작업 (양쪽 모두 반영되거나 하나도 안 된다)
        var ledger = services.GetRequiredService<ILedgerService>();
        var economy = new LedgerWorldEconomy(ledger, new WorldPersistenceOptions(), NullLogger<LedgerWorldEconomy>.Instance) { ServerId = "z1" };
        Assert.True((await economy.ChangeAsync("a", "test.grant", "seed-a", [AssetChange.Currency("gold", 100), AssetChange.Item("sword", 1)])).IsSuccess);
        Assert.True((await economy.ChangeAsync("b", "test.grant", "seed-b", [AssetChange.Currency("gold", 30), AssetChange.Item("gem", 2)])).IsSuccess);

        var trade = new WorldTrade("trade-1", new WorldTradeOffer("a", 40, new Dictionary<string, long> { ["sword"] = 1 }), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["gem"] = 2 }));
        var receipt = await economy.TradeAsync(trade);
        Assert.True(receipt.IsSuccess, receipt.Error.Code);
        Assert.Equal(6, receipt.Value!.Entries.Count); // a · b 각각 gold · sword · gem — 한 작업의 원장 줄
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 70, sword: 1, gem: 0);

        // 같은 거래를 다시 — 한 번만 (Replayed)
        var again = await economy.TradeAsync(trade);
        Assert.True(again.Value!.Replayed);
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);

        // 상대가 모자라면 아무것도 바뀌지 않는다
        var broke = await economy.TradeAsync(new WorldTrade("trade-2", new WorldTradeOffer("a", 10), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["gem"] = 1 })));
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, broke.Error.Code);
        Assert.Equal("b", broke.Error.Extensions![EconomyProblemFields.Owner]);
        await AssertBalancesAsync(ledger, "a", gold: 60, sword: 0, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 70, sword: 1, gem: 0);

        // 같은 자원을 노리는 거래가 동시에 — 잔액만큼만 (b 의 sword 1개를 3번 팔려고)
        var races = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => Task.Run(() => economy.TradeAsync(
            new WorldTrade("race-" + i, new WorldTradeOffer("a", 10), new WorldTradeOffer("b", 0, new Dictionary<string, long> { ["sword"] = 1 }))))));
        Assert.Single(races, r => r.IsSuccess);
        await AssertBalancesAsync(ledger, "a", gold: 50, sword: 1, gem: 2);
        await AssertBalancesAsync(ledger, "b", gold: 80, sword: 0, gem: 0);

        // ── 골드 드롭: 모아서 한 작업으로, 응답을 잃은 재시도는 한 번만
        var flaky = new LoseFirstResponse(ledger);
        var drops = new LedgerWorldEconomy(flaky, new WorldPersistenceOptions(), NullLogger<LedgerWorldEconomy>.Instance) { ServerId = "z1" };
        drops.AddGold("c", 5);
        drops.AddGold("c", 7);
        Assert.False(await drops.FlushGoldAsync("c"));      // 원장은 반영했지만 응답을 잃었다
        Assert.Equal(12, drops.PendingGold("c"));
        drops.AddGold("c", 1);                               // 그 사이 드롭은 다음 번에
        Assert.True(await drops.FlushGoldAsync("c"));       // 같은 참조 ID 로 다시 → Replayed
        Assert.Equal(12, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        Assert.True(await drops.ReleaseAsync("c"));
        Assert.Equal(13, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        Assert.Equal(0, drops.PendingGold("c"));
        // 같은 캐릭터가 이 서버에 다시 들어와 또 줍는다 (퇴장 때 계정이 내려간 뒤) — 참조 ID 가 겹치지 않아 모두 반영된다
        for (var visit = 0; visit < 2; visit++)
        {
            drops.AddGold("c", 2);
            Assert.True(await drops.ReleaseAsync("c"));
        }

        Assert.Equal(17, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        var loot = (await ledger.GetLedgerAsync("c")).Entries;
        Assert.Equal(4, loot.Count);
        Assert.All(loot, e => Assert.Matches("^z1:c:[0-9a-f]{8}\\.[0-9]+$", e.ReferenceId));

        await GuildChecksAsync(services, ledger, drops);
        await MarketChecksAsync(services, ledger, store);
    }

    /// <summary>움직일 수 있는 시계 (만료 · 경매 끝).</summary>
    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>우편 · 경매장 (M10): 첨부 · 입찰 골드가 원장과 한 트랜잭션, 동시 받기 · 입찰 · 정산에도 한 번만, 만료 반송, 자산 합 보존.</summary>
    private static async Task MarketChecksAsync(IServiceProvider services, ILedgerService ledger, ICharacterStore store)
    {
        var time = new ManualTime();
        var options = new WorldOptions();
        options.Mail.MailboxSize = 3;
        options.Auction.MaxListings = 2;
        options.Auction.ListingFee = 2;
        options.Auction.SaleFeePercent = 10;
        var scopes = services.GetRequiredService<IServiceScopeFactory>();

        // 같은 DB 를 보는 서버 두 대
        var mails = Enumerable.Range(0, 2).Select(_ => new EfMailService<WorldDbTestContext>(scopes, ledger, Options.Create(options), time, NullLogger<EfMailService<WorldDbTestContext>>.Instance, store)).ToArray();
        var houses = Enumerable.Range(0, 2).Select(_ => new EfAuctionService<WorldDbTestContext>(scopes, ledger, Options.Create(options), time, NullLogger<EfAuctionService<WorldDbTestContext>>.Instance)).ToArray();
        var (mail, house) = (mails[0], houses[0]);

        async Task<string> HeroAsync(string name, long gold, long gems = 0)
        {
            var hero = (await store.CreateAsync("mk-" + name, name, 1, -1, -1, 4)).Value!;
            var changes = new List<AssetChange> { AssetChange.Currency("gold", gold) };
            if (gems > 0)
            {
                changes.Add(AssetChange.Item("gem", gems));
            }

            Assert.True((await ledger.ApplyAsync(new LedgerOperation(hero.CharacterId, "test.grant", "seed-" + hero.CharacterId, changes))).IsSuccess);
            return hero.CharacterId;
        }

        Task<long> GoldAsync(string owner) => ledger.GetBalanceAsync(owner, AssetKinds.Currency, "gold");
        Task<long> GemsAsync(string owner) => ledger.GetBalanceAsync(owner, AssetKinds.Item, "gem");
        WorldBidder Bidder(string id, string name) => new(id, "mk-" + name, name);

        var ann = await HeroAsync("Mk_Ann", 1000, gems: 10);
        var ben = await HeroAsync("Mk_Ben", 1000);
        var cat = await HeroAsync("Mk_Cat", 1000);
        Assert.Equal(ann, (await store.FindByNameAsync("mk_ANN"))!.CharacterId);
        Assert.Null(await store.FindByNameAsync("Mk_None"));

        // ── 우편: 첨부는 우편 보관으로, 우편값 1 은 없어진다. 같은 ID 로 다시 보내도 한 통
        var gift = new WorldAssets(100, new Dictionary<string, long> { ["gem"] = 3 });
        var draft = new WorldMailDraft(ann, "Mk_Ann", ben, "Mk_Ben", "선물 🎁", "본문\n둘째 줄", gift);
        var id = Guid.NewGuid();
        Assert.Equal(MailResultCodes.Ok, await mail.SendAsync(draft, id));
        Assert.Equal(MailResultCodes.Ok, await mail.SendAsync(draft, id));
        Assert.Equal((899L, 7L, 100L, 3L), (await GoldAsync(ann), await GemsAsync(ann), await GoldAsync(WorldMailOptions.Owner(ben)), await GemsAsync(WorldMailOptions.Owner(ben))));
        var box = await mail.ListAsync(ben, 50);
        Assert.Equal((1, 1), (box.Total, box.Unread));
        var got = Assert.Single(box.Mails);
        Assert.Equal((MailKinds.Player, "Mk_Ann", "선물 🎁", "본문\n둘째 줄", 100L, 3L, true, false), (got.Kind, got.FromName, got.Subject, got.Body, got.Assets.Gold, got.Assets.Items["gem"], got.Claimable, got.Read));

        // 모자라면 우편도 안 생긴다
        Assert.Equal(MailResultCodes.NotOwned, await mail.SendAsync(draft with { Assets = new WorldAssets(899, WorldAssets.None.Items) }, Guid.NewGuid()));
        Assert.Equal(1, (await mail.ListAsync(ben, 50)).Total);

        // 남의 우편은 못 본다 · 첨부가 남으면 못 지운다 · 여러 서버에서 동시에 받아도 한 번만
        Assert.Equal(MailResultCodes.NotFound, (await mail.ClaimAsync(cat, got.MailId)).Code);
        Assert.Null(await mail.GetAsync(cat, got.MailId));
        Assert.Equal(MailResultCodes.HasAttachments, await mail.DeleteAsync(ben, got.MailId));
        Assert.True(await mail.HasAttachmentsAsync(ben));
        var claims = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => mails[i % 2].ClaimAsync(ben, got.MailId))));
        Assert.Single(claims, c => c.Code == MailResultCodes.Ok);
        Assert.All(claims.Where(c => c.Code != MailResultCodes.Ok), c => Assert.Equal(MailResultCodes.NothingToClaim, c.Code));
        Assert.Equal((1100L, 3L, 0L), (await GoldAsync(ben), await GemsAsync(ben), await GoldAsync(WorldMailOptions.Owner(ben))));
        Assert.False(await mail.HasAttachmentsAsync(ben));
        Assert.Equal(0, await mail.CountUnreadAsync(ben));
        Assert.Equal(MailResultCodes.Ok, await mail.DeleteAsync(ben, got.MailId));
        Assert.Equal(MailResultCodes.NotFound, await mail.DeleteAsync(ben, got.MailId));

        // 우편함 3통까지 (플레이어 우편만 — 시스템 우편은 언제나)
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(MailResultCodes.Ok, await mail.SendAsync(draft with { Assets = i == 0 ? new WorldAssets(10, WorldAssets.None.Items) : WorldAssets.None }, Guid.NewGuid()));
        }

        Assert.Equal(MailResultCodes.MailboxFull, await mail.SendAsync(draft, Guid.NewGuid()));
        Assert.Equal(MailResultCodes.Ok, await mail.SendSystemAsync(ben, "Mk_Ben", "보상", "", new WorldAssets(50, WorldAssets.None.Items), Guid.NewGuid()));
        Assert.Equal(4, (await mail.ListAsync(ben, 2)).Total);
        Assert.Equal(2, (await mail.ListAsync(ben, 2)).Mails.Count);

        // 만료: 첨부 없는 것은 지우고, 안 받은 플레이어 우편은 보낸 사람에게 (서버 둘이 동시에 해도 한 번), 시스템 우편은 남는다
        time.Advance(options.Mail.Lifetime + TimeSpan.FromSeconds(1));
        var swept = await Task.WhenAll(mails.Select(m => Task.Run(() => m.SweepAsync())));
        Assert.Equal([ann], swept.SelectMany(s => s));
        Assert.Equal(MailKinds.System, Assert.Single((await mail.ListAsync(ben, 50)).Mails).Kind);
        var returned = Assert.Single((await mail.ListAsync(ann, 50)).Mails);
        Assert.Equal((MailKinds.Returned, "Mk_Ben", 10L, true, (DateTime?)null), (returned.Kind, returned.FromName, returned.Assets.Gold, returned.Claimable, returned.ExpiresAtUtc));
        time.Advance(options.Mail.Lifetime * 2);
        Assert.Empty(await mail.SweepAsync()); // 반송 · 시스템 우편은 받을 때까지
        Assert.Equal(MailResultCodes.Ok, (await mail.ClaimAsync(ann, returned.MailId)).Code);
        Assert.Equal(MailResultCodes.Ok, (await mail.ClaimAsync(ben, (await mail.ListAsync(ben, 50)).Mails[0].MailId)).Code);
        Assert.Equal((896L, 1150L), (await GoldAsync(ann), await GoldAsync(ben))); // 우편값 4통

        // ── 경매: 물건은 보관으로, 올리는 값 2
        var auctionId = Guid.NewGuid();
        var listing = new WorldAuctionDraft(ann, "mk-Mk_Ann", "Mk_Ann", "gem", 2, 100, 500, TimeSpan.FromHours(2));
        Assert.Equal(AuctionResultCodes.NotOwned, await house.CreateAsync(listing with { ItemCount = 99 }, Guid.NewGuid()));
        Assert.Equal(AuctionResultCodes.Ok, await house.CreateAsync(listing, auctionId));
        Assert.Equal((894L, 5L, 2L), (await GoldAsync(ann), await GemsAsync(ann), await GemsAsync(WorldAuctionOptions.Owner(ann))));
        var key = auctionId.ToString("N");

        // 거절: 자기 · 낮은 입찰 · 모자란 골드 · 없는 경매
        Assert.Equal(AuctionResultCodes.Self, (await house.BidAsync(key, Bidder(ann, "Mk_Ann"), 100)).Code);
        Assert.Equal(new WorldAuctionOutcome(AuctionResultCodes.BidTooLow, 100), await house.BidAsync(key, Bidder(ben, "Mk_Ben"), 99));
        Assert.Equal(AuctionResultCodes.NotFound, (await house.BidAsync(Guid.NewGuid().ToString("N"), Bidder(ben, "Mk_Ben"), 100)).Code);
        Assert.Equal(AuctionResultCodes.NotFound, (await house.BidAsync("nope", Bidder(ben, "Mk_Ben"), 100)).Code);

        // 입찰 → 자기 입찰 올리기(차액만) → 밀려나면 우편으로 환불
        Assert.Equal((AuctionResultCodes.Ok, 100L, 100L), Shape(await house.BidAsync(key, Bidder(ben, "Mk_Ben"), 100)));
        Assert.Equal((AuctionResultCodes.BidTooLow, 105L, 0L), Shape(await houses[1].BidAsync(key, Bidder(cat, "Mk_Cat"), 104)));
        Assert.Equal((AuctionResultCodes.Ok, 150L, 50L), Shape(await house.BidAsync(key, Bidder(ben, "Mk_Ben"), 150)));
        Assert.Equal((1000L, 150L), (await GoldAsync(ben), await GoldAsync(WorldAuctionOptions.Owner(ann))));
        var outbid = await houses[1].BidAsync(key, Bidder(cat, "Mk_Cat"), 200);
        Assert.Equal([ben], outbid.Mailed!);
        Assert.Equal((800L, 200L, 150L), (await GoldAsync(cat), await GoldAsync(WorldAuctionOptions.Owner(ann)), await GoldAsync(WorldMailOptions.Owner(ben))));
        var refund = Assert.Single((await mail.ListAsync(ben, 50)).Mails, m => m.Claimable);
        Assert.Equal((MailKinds.AuctionOutbid, 150L, "gem", 2L), (refund.Kind, refund.Assets.Gold, refund.AboutCode, refund.AboutCount));
        Assert.Equal(AuctionResultCodes.HasBids, (await house.CancelAsync(key, ann)).Code);
        Assert.Equal(AuctionResultCodes.NotSeller, (await house.CancelAsync(key, ben)).Code);
        Assert.True(await house.IsInvolvedAsync(ann) && await house.IsInvolvedAsync(cat) && !await house.IsInvolvedAsync(ben));
        Assert.Equal(AuctionResultCodes.NotEnoughGold, (await house.BidAsync(key, Bidder(await HeroAsync("Mk_Poor", 1), "Mk_Poor"), 300)).Code);

        // 끝남 → 서버 여럿이 동시에 정산해도 한 번. 수수료 10%
        Assert.Empty(await house.SettleAsync());
        time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(AuctionResultCodes.NotFound, (await house.BidAsync(key, Bidder(ben, "Mk_Ben"), 400)).Code);
        var settled = (await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() => houses[i % 2].SettleAsync())))).SelectMany(s => s).ToList();
        Assert.Equal(200, Assert.Single(settled).Price);
        Assert.Equal([cat, ann], settled[0].Mailed!);
        Assert.Equal((0L, 0L, 180L, 2L), (await GoldAsync(WorldAuctionOptions.Owner(ann)), await GemsAsync(WorldAuctionOptions.Owner(ann)), await GoldAsync(WorldMailOptions.Owner(ann)), await GemsAsync(WorldMailOptions.Owner(cat))));
        Assert.Equal(MailKinds.AuctionSold, Assert.Single((await mail.ListAsync(ann, 50)).Mails, m => m.Claimable).Kind);
        Assert.Equal(MailKinds.AuctionWon, Assert.Single((await mail.ListAsync(cat, 50)).Mails).Kind);

        // 상한 2 · 거두기 · 즉시 구매(입찰로도) · 유찰
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        Assert.Equal(AuctionResultCodes.Ok, await house.CreateAsync(listing with { ItemCount = 1 }, ids[0]));
        Assert.Equal(AuctionResultCodes.Ok, await house.CreateAsync(listing with { ItemCount = 1, StartPrice = 50, Buyout = 0 }, ids[1]));
        Assert.Equal(AuctionResultCodes.TooManyListings, await house.CreateAsync(listing with { ItemCount = 1 }, ids[2]));
        Assert.Equal(AuctionResultCodes.NoBuyout, (await house.BuyoutAsync(ids[1].ToString("N"), Bidder(ben, "Mk_Ben"))).Code);

        // 찾기: 가격순 · 내 것 · 아이템 · 쪽
        options.Auction.PageSize = 1;
        var (first, more) = await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.All, ben, null, AuctionSorts.PriceLow, 0));
        Assert.Equal((50L, true), (Assert.Single(first).Price, more));
        (first, more) = await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.All, ben, ["gem", "sword"], AuctionSorts.PriceLow, 1));
        Assert.Equal((100L, false), (Assert.Single(first).Price, more));
        options.Auction.PageSize = 20;
        foreach (var sort in new[] { AuctionSorts.EndingSoon, AuctionSorts.PriceHigh, AuctionSorts.Newest })
        {
            Assert.Equal(2, (await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.Mine, ann, ["gem"], sort, 0))).Auctions.Count);
        }

        Assert.Empty((await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.All, ben, ["sword"], AuctionSorts.Newest, 0))).Auctions);
        Assert.Empty((await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.Bids, ben, null, AuctionSorts.Newest, 0))).Auctions);

        // 즉시 구매가 동시에 여럿 — 하나만 산다. 진 쪽의 골드는 그대로
        var before = (Ben: await GoldAsync(ben), Cat: await GoldAsync(cat));
        var buys = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() => houses[i % 2].BuyoutAsync(ids[0].ToString("N"), i % 2 == 0 ? Bidder(ben, "Mk_Ben") : Bidder(cat, "Mk_Cat")))));
        Assert.Equal((AuctionResultCodes.Ok, 500L, 500L), Shape(Assert.Single(buys, b => b.Code == AuctionResultCodes.Ok)));
        Assert.All(buys.Where(b => b.Code != AuctionResultCodes.Ok), b => Assert.Equal(AuctionResultCodes.NotFound, b.Code));
        Assert.Equal(before.Ben + before.Cat - 500, await GoldAsync(ben) + await GoldAsync(cat));

        Assert.Equal((AuctionResultCodes.Ok, 0L, 0L), Shape(await house.CancelAsync(ids[1].ToString("N"), ann)));
        Assert.Equal(AuctionResultCodes.Ok, await house.CreateAsync(listing with { ItemCount = 1 }, ids[2]));
        time.Advance(TimeSpan.FromHours(3));
        Assert.Equal((0L, true), (Assert.Single(await house.SettleAsync())).Let(o => (o.Price, o.Closed))); // 유찰

        // 동시 입찰 — 들어간 입찰 수 = 행의 입찰 수, 맡긴 골드 = 가격, 합은 그대로
        var crowd = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            crowd.Add(await HeroAsync("Mk_Crowd" + i, 1000));
        }

        var race = Guid.NewGuid();
        Assert.Equal(AuctionResultCodes.Ok, await house.CreateAsync(listing with { ItemCount = 1, Buyout = 0 }, race));
        var bids = await Task.WhenAll(crowd.Select((c, i) => Task.Run(async () =>
        {
            var ok = 0;
            for (var n = 0; n < 4; n++)
            {
                var outcome = await houses[i % 2].BidAsync(race.ToString("N"), Bidder(c, "Mk_Crowd" + i), 100 + 20 * n + 3 * i);
                Assert.Contains(outcome.Code, new[] { AuctionResultCodes.Ok, AuctionResultCodes.BidTooLow, AuctionResultCodes.Busy });
                ok += outcome.Code == AuctionResultCodes.Ok ? 1 : 0;
            }

            return ok;
        })));
        var top = Assert.Single((await house.SearchAsync(new WorldAuctionQuery(AuctionScopes.Mine, ann, null, 0, 0))).Auctions);
        Assert.Equal(bids.Sum(), top.Bids);
        Assert.Equal(top.Price, await GoldAsync(WorldAuctionOptions.Owner(ann)));
        var total = top.Price;
        foreach (var c in crowd)
        {
            total += await GoldAsync(c) + await GoldAsync(WorldMailOptions.Owner(c));
        }

        Assert.Equal(6000, total);
        time.Advance(TimeSpan.FromDays(1));
        Assert.Single(await house.SettleAsync());

        // 보석은 처음 10개 그대로 (가방 + 우편 보관 + 경매 보관)
        var gems = await GemsAsync(WorldAuctionOptions.Owner(ann));
        foreach (var owner in new[] { ann, ben, cat }.Concat(crowd))
        {
            gems += await GemsAsync(owner) + await GemsAsync(WorldMailOptions.Owner(owner));
        }

        Assert.Equal(10, gems);

        // 끝난 경매 행은 KeepClosed 뒤에 지운다
        time.Advance(options.Auction.KeepClosed + TimeSpan.FromHours(1));
        await house.SettleAsync();
        await using var scope = scopes.CreateAsyncScope();
        Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<WorldDbTestContext>().Set<NeoWorldAuction>().CountAsync());

        static (byte Code, long Price, long Spent) Shape(WorldAuctionOutcome outcome) => (outcome.Code, outcome.Price, outcome.Spent);
    }

    /// <summary>길드 (M9): 이름 고유(대소문자 무시) · 한 캐릭터 한 길드 · 버전 위에서만 쓰기 · 동시 쓰기는 하나만 · 해산, 금고(여러 소유자 한 작업 · 재시도 한 번만).</summary>
    private static async Task GuildChecksAsync(IServiceProvider services, ILedgerService ledger, LedgerWorldEconomy economy)
    {
        var guilds = new EfGuildStore<WorldDbTestContext>(services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        static WorldGuild New(string name, string master) => new()
        {
            GuildId = Guid.NewGuid().ToString("N"), Name = name, Version = 1,
            Members = [new WorldGuildMember(master, "u-" + master, master, GuildRanks.Master)],
        };

        var red = New("Red 길드", "m1");
        Assert.Equal(GuildCreateResult.Created, await guilds.CreateAsync(red));
        Assert.Equal(GuildCreateResult.NameTaken, await guilds.CreateAsync(New("RED 길드", "m2")));
        Assert.Equal(GuildCreateResult.AlreadyInGuild, await guilds.CreateAsync(New("Blue", "m1")));
        var blue = New("Blue", "m2");
        Assert.Equal(GuildCreateResult.Created, await guilds.CreateAsync(blue));
        Assert.Equal(red.GuildId, await guilds.FindAsync("m1"));
        Assert.Null(await guilds.FindAsync("nobody"));

        // 들이기 · 등급 — 버전 위에서만
        var next = (await guilds.GetAsync(red.GuildId))!;
        Assert.Equal("Red 길드", next.Name);
        next.Version = 2;
        next.Members.Add(new WorldGuildMember("a1", "u-a1", "a1", GuildRanks.Member));
        next.Members.Add(new WorldGuildMember("a2", "u-a2", "a2", GuildRanks.Member));
        Assert.Equal(GuildWriteResult.Ok, await guilds.WriteAsync(next, 1));
        Assert.Equal(GuildWriteResult.Conflict, await guilds.WriteAsync(next, 1)); // 이미 2
        var stored = (await guilds.GetAsync(red.GuildId))!;
        Assert.Equal(["m1", "a1", "a2"], stored.Members.Select(m => m.CharacterId));
        Assert.Equal(red.GuildId, await guilds.FindAsync("a2"));

        // 다른 길드에 있는 캐릭터는 못 들인다
        var steal = (await guilds.GetAsync(blue.GuildId))!;
        steal.Version = 2;
        steal.Members.Add(new WorldGuildMember("a1", "u-a1", "a1", GuildRanks.Member));
        Assert.Equal(GuildWriteResult.Taken, await guilds.WriteAsync(steal, 1));
        Assert.Equal(["m2"], (await guilds.GetAsync(blue.GuildId))!.Members.Select(m => m.CharacterId));

        // 같은 버전에서 동시에 쓰면 하나만 (한쪽은 충돌 — 다시 읽고 다시)
        var writers = Enumerable.Range(0, 4).Select(async i =>
        {
            var copy = stored.Copy();
            copy.Version = 3;
            copy.Members.Add(new WorldGuildMember($"c{i}", $"u-c{i}", $"c{i}", GuildRanks.Member));
            return await guilds.WriteAsync(copy, 2);
        }).ToArray();
        var results = await Task.WhenAll(writers);
        Assert.Equal(1, results.Count(r => r == GuildWriteResult.Ok));
        var after = (await guilds.GetAsync(red.GuildId))!;
        Assert.Equal(3, after.Version);
        Assert.Equal(4, after.Members.Count);

        // 빼기 · 등급 바꾸기
        var trimmed = after.Copy();
        trimmed.Version = 4;
        trimmed.Members.RemoveAll(m => m.CharacterId == "a1");
        trimmed.Members[trimmed.Members.FindIndex(m => m.CharacterId == "a2")] = new WorldGuildMember("a2", "u-a2", "a2", GuildRanks.Officer);
        Assert.Equal(GuildWriteResult.Ok, await guilds.WriteAsync(trimmed, 3));
        Assert.Null(await guilds.FindAsync("a1"));
        Assert.Equal(GuildRanks.Officer, (await guilds.GetAsync(red.GuildId))!.Member("a2")!.Rank);

        // 금고: 캐릭터 → 길드 한 작업, 모자라면 아무것도, 응답을 잃은 재시도는 한 번만
        var bank = WorldGuild.BankOwner(red.GuildId);
        var gold = new[] { AssetChange.Currency("gold", 10) };
        Assert.True((await economy.MoveAsync(WorldLedgerReasons.Guild, "c:guild-deposit:1", "c", bank, gold)).IsSuccess);
        Assert.True((await economy.MoveAsync(WorldLedgerReasons.Guild, "c:guild-deposit:1", "c", bank, gold)).IsSuccess); // 같은 참조 — 한 번만
        Assert.Equal(7, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));
        Assert.Equal(10, await ledger.GetBalanceAsync(bank, AssetKinds.Currency, "gold"));
        var overdraw = await economy.MoveAsync(WorldLedgerReasons.Guild, "c:guild-withdraw:2", bank, "c", [AssetChange.Currency("gold", 11)]);
        Assert.Equal(EconomyErrorCodes.InsufficientBalance, overdraw.Error.Code);
        Assert.Equal(10, await ledger.GetBalanceAsync(bank, AssetKinds.Currency, "gold"));
        Assert.True((await economy.MoveAsync(WorldLedgerReasons.Guild, "c:guild-withdraw:3", bank, "c", gold)).IsSuccess);
        Assert.Equal(0, await ledger.GetBalanceAsync(bank, AssetKinds.Currency, "gold"));
        Assert.Equal(17, await ledger.GetBalanceAsync("c", AssetKinds.Currency, "gold"));

        // 해산 — 버전이 같을 때만, 길드원도
        Assert.False(await guilds.DeleteAsync(red.GuildId, 3));
        Assert.True(await guilds.DeleteAsync(red.GuildId, 4));
        Assert.Null(await guilds.GetAsync(red.GuildId));
        Assert.Null(await guilds.FindAsync("m1"));
        Assert.Null(await guilds.FindAsync("a2"));
        Assert.Equal(GuildCreateResult.Created, await guilds.CreateAsync(New("red 길드", "m1"))); // 이름 · 캐릭터가 풀렸다
    }

    private static async Task AssertBalancesAsync(ILedgerService ledger, string owner, long gold, long sword, long gem)
    {
        Assert.Equal(gold, await ledger.GetBalanceAsync(owner, AssetKinds.Currency, "gold"));
        Assert.Equal(sword, await ledger.GetBalanceAsync(owner, AssetKinds.Item, "sword"));
        Assert.Equal(gem, await ledger.GetBalanceAsync(owner, AssetKinds.Item, "gem"));
    }

    /// <summary>첫 작업은 원장에 반영한 뒤 응답을 잃는다 (네트워크 끊김 · 시간 초과를 흉내).</summary>
    private sealed class LoseFirstResponse(ILedgerService inner) : ILedgerService
    {
        private int _calls;

        public async Task<Result<LedgerReceiptDto>> ApplyAsync(LedgerOperation operation, CancellationToken cancellationToken = default)
        {
            var result = await inner.ApplyAsync(operation, cancellationToken);
            if (Interlocked.Increment(ref _calls) == 1)
            {
                throw new TimeoutException("응답을 잃었다");
            }

            return result;
        }

        public Task<WalletDto> GetWalletAsync(string ownerId, CancellationToken cancellationToken = default) => inner.GetWalletAsync(ownerId, cancellationToken);

        public Task<long> GetBalanceAsync(string ownerId, string kind, string code, CancellationToken cancellationToken = default) => inner.GetBalanceAsync(ownerId, kind, code, cancellationToken);

        public Task<LedgerPageDto> GetLedgerAsync(string ownerId, long? before = null, int take = 50, CancellationToken cancellationToken = default) => inner.GetLedgerAsync(ownerId, before, take, cancellationToken);
    }
}
