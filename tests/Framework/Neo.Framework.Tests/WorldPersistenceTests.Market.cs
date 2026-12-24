using Microsoft.Extensions.DependencyInjection;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.World;
using Neo.World.Auction;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Mail;
using Neo.World.Protocol;
using Neo.World.Storage;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 우편 · 경매장 (M10) — 실제 존 서버 두 대 · SQLite. 첨부 · 물건 · 입찰 골드는 언제나 원장에 있고(가방 · 우편 보관 · 경매 보관),
/// 서버를 넘는 알림 · 응답 유실 · 동시 입찰 · 정산에도 합이 그대로다.
/// </summary>
partial class WorldPersistenceTests
{
    private const ushort Mailbox = 60;

    private void MarketWorld(Action<WorldOptions>? more = null) => StorageWorld(o =>
    {
        o.Mail.SweepInterval = TimeSpan.FromMilliseconds(100);
        o.Auction.SweepInterval = TimeSpan.FromMilliseconds(100);
        o.Auction.ListingFee = 2;
        o.Auction.SaleFeePercent = 10;
        more?.Invoke(o);
    });

    private static MailSend Letter(string to, uint gold, params (ushort Item, uint Count)[] items)
    {
        var send = new MailSend { To = to, Subject = "선물", Body = "잘 써", Gold = gold };
        send.Items.AddRange(items.Select(i => new ItemStack { ItemId = i.Item, Count = i.Count }));
        return send;
    }

    private static async Task<MailResult> MailAsync(EntryClient client, IWorldMessage request, byte action)
    {
        await client.SendAsync(request);
        return await client.WaitForAsync<MailResult>(r => r.Action == action);
    }

    private static async Task<byte> SendCodeAsync(EntryClient client, MailSend send) => (await MailAsync(client, send, MailActions.Send)).Code;

    private static async Task<MailList> MailboxAsync(EntryClient client)
    {
        await client.SendAsync(new MailListRequest());
        return await client.WaitForAsync<MailList>();
    }

    private static async Task<AuctionResult> AuctionAsync(EntryClient client, IWorldMessage request, byte action)
    {
        await client.SendAsync(request);
        return await client.WaitForAsync<AuctionResult>(r => r.Action == action);
    }

    private static async Task<AuctionPage> SearchAsync(EntryClient client, AuctionSearch? search = null)
    {
        await client.SendAsync(search ?? new AuctionSearch());
        return await client.WaitForAsync<AuctionPage>();
    }

    private static Task<long> GoldOf(ServiceProvider gateway, string owner) => Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Currency, "gold");

    private static Task<long> ItemsOf(ServiceProvider gateway, string owner, ushort item) => Ledger(gateway).GetBalanceAsync(owner, AssetKinds.Item, $"item.{item}");

    [Fact]
    public async Task Mail_reaches_online_players_on_other_servers_and_offline_characters_and_validates_every_attachment()
    {
        MarketWorld(o => o.Combat.BagSlots = 4);
        await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");              // zone-a
        var alt = await CreateAsync(gateway, "pia", "PiaAlt");           // 같은 계정, 접속 안 함
        var bo = await CreateOnMapAsync(gateway, "bo", "Bo", 2);         // zone-b
        await SeedAsync(gateway, pia.CharacterId, 200, (Sword, 1), (Stone, 5), (Token, 1), (Ring, 1));
        await SeedAsync(gateway, bo.CharacterId, 10, (Badge, 1), (Token, 1), (Ring, 1));
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);
        var catalog = await a.WaitForAsync<MailCatalog>();
        Assert.Equal((1u, 5, 0, 0), (catalog.Postage, catalog.MaxItems, catalog.Unread, catalog.Npcs.Count));

        // 거절: 글 · 받는 사람 · 자기 · 아이템 · 개수 · 모자람 · 귀속
        Assert.Equal(MailResultCodes.InvalidText, await SendCodeAsync(a, new MailSend { To = "Bo", Subject = "  " }));
        Assert.Equal(MailResultCodes.InvalidText, await SendCodeAsync(a, new MailSend { To = "Bo", Subject = "x", Body = new string('x', 501) }));
        Assert.Equal(MailResultCodes.RecipientNotFound, await SendCodeAsync(a, Letter("Nobody", 0)));
        Assert.Equal(MailResultCodes.Self, await SendCodeAsync(a, Letter("pia", 0)));
        Assert.Equal(MailResultCodes.NotFound, await SendCodeAsync(a, Letter("Bo", 0, (999, 1))));
        Assert.Equal(MailResultCodes.InvalidAmount, await SendCodeAsync(a, Letter("Bo", 0, (Stone, 1), (Stone, 1))));
        Assert.Equal(MailResultCodes.InvalidAmount, await SendCodeAsync(a, Letter("Bo", 0, (Stone, 0))));
        Assert.Equal(MailResultCodes.NotOwned, await SendCodeAsync(a, Letter("Bo", 0, (Stone, 6))));
        Assert.Equal(MailResultCodes.NotOwned, await SendCodeAsync(a, Letter("Bo", 200)));   // 우편값 1 이 모자란다
        Assert.Equal((MailResultCodes.NotSendable, Token), (await MailAsync(a, Letter("Bo", 0, (Token, 1)), MailActions.Send)).Let(r => (r.Code, r.ItemId)));
        Assert.Equal(MailResultCodes.NotSendable, await SendCodeAsync(a, Letter("Bo", 0, (Ring, 1))));

        // 계정 귀속은 같은 계정의 캐릭터에게는 (접속하지 않아도)
        Assert.Equal(MailResultCodes.Ok, await SendCodeAsync(a, Letter("PIAALT", 0, (Ring, 1))));
        Assert.Equal(1, await ItemsOf(gateway, WorldMailOptions.Owner(alt.CharacterId), Ring));

        // 낀 검 · 골드 · 돌을 다른 서버의 Bo 에게 — 검은 빠지고, Bo 에게 바로 알린다
        await a.SendAsync(new Equip { ItemId = Sword });
        await a.WaitForAsync<Stats>(s => s.Attack == 10);
        var sent = await MailAsync(a, Letter("bo", 100, (Sword, 1), (Stone, 3)), MailActions.Send);
        Assert.Equal(MailResultCodes.Ok, sent.Code);
        var bag = await a.WaitForAsync<Inventory>(i => i.Gold == 98);
        Assert.DoesNotContain(bag.Items, i => i.ItemId == Sword);
        Assert.Empty(bag.Equipped);
        Assert.Equal(1, (await b.WaitForAsync<MailArrived>()).Unread);
        var box = await MailboxAsync(b);
        var mail = Assert.Single(box.Mails);
        Assert.Equal((sent.MailId, MailKinds.Player, "Pia", "선물", 100u, true, false), (mail.Id, mail.Kind, mail.FromName, mail.Subject, mail.Gold, mail.Claimable, mail.Opened));
        Assert.Equal([(Sword, 1u), (Stone, 3u)], box.Items.Select(i => (i.ItemId, i.Count)).OrderByDescending(i => i.ItemId));

        // 읽기 → 가방이 가득이면 못 받는다 (4칸 중 3칸 + 2종) → 자리를 비우고 한 번만
        await b.SendAsync(new MailOpen { MailId = mail.Id });
        Assert.Equal("잘 써", (await b.WaitForAsync<MailContent>()).Body);
        Assert.Equal((0, true), (await MailboxAsync(b)).Let(l => ((int)l.Unread, l.Mails[0].Opened)));
        Assert.Equal(MailResultCodes.BagFull, (await MailAsync(b, new MailClaim { MailId = mail.Id }, MailActions.Claim)).Code);
        Assert.Equal(MailResultCodes.HasAttachments, (await MailAsync(b, new MailDelete { MailId = mail.Id }, MailActions.Delete)).Code);
        await OpenStorageAsync(b, Banker2);
        await b.SendAsync(Deposit(0, (Ring, 1)));
        Assert.Equal(StorageResultCodes.Ok, await StorageCodeAsync(b, StorageActions.Deposit));
        await b.SendAsync(new MailClaim { MailId = mail.Id });
        await b.SendAsync(new MailClaim { MailId = mail.Id });
        Assert.Equal(MailResultCodes.Ok, (await b.WaitForAsync<MailResult>(r => r.Action == MailActions.Claim)).Code);
        Assert.Equal(MailResultCodes.NothingToClaim, (await b.WaitForAsync<MailResult>(r => r.Action == MailActions.Claim)).Code);
        Assert.Contains((await b.WaitForAsync<Inventory>(i => i.Gold == 110)).Items, i => i is { ItemId: Stone, Count: 3 });
        Assert.Equal((110L, 1L, 0L), (await GoldOf(gateway, bo.CharacterId), await ItemsOf(gateway, bo.CharacterId, Sword), await GoldOf(gateway, WorldMailOptions.Owner(bo.CharacterId))));
        Assert.Equal(MailResultCodes.Ok, (await MailAsync(b, new MailDelete { MailId = mail.Id }, MailActions.Delete)).Code);
        Assert.Empty((await MailboxAsync(b)).Mails);
        Assert.Equal(MailResultCodes.NotFound, (await MailAsync(b, new MailClaim { MailId = "x" }, MailActions.Claim)).Code);

        // 안 받은 첨부가 있는 캐릭터는 지울 수 없다
        var characters = gateway.GetRequiredService<WorldCharacterService>();
        Assert.Equal(WorldCharacterErrors.HasMail, (await characters.DeleteAsync("pia", alt.CharacterId)).Error.Code);
        Assert.Equal(WorldCharacterErrors.NotFound, (await characters.DeleteAsync("bo", alt.CharacterId)).Error.Code); // 남의 캐릭터 사정은 알려 주지 않는다
    }

    [Fact]
    public async Task Mail_survives_a_lost_ledger_reply_limits_sends_and_returns_unclaimed_mail_to_the_sender()
    {
        MarketWorld(o =>
        {
            o.Mail.SendsPerMinute = 2;
            o.Mail.Lifetime = TimeSpan.FromSeconds(3);
            o.Mail.Npcs.Add(new StorageNpcDefinition { Id = Mailbox, Name = "우편함", MapId = 1, X = 64, Z = 66 });
        });
        var hook = _ledgerHook = new LedgerHook { Reason = WorldLedgerReasons.Mail };
        var server = await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        var bo = await CreateOnMapAsync(gateway, "bo", "Bo", 2);
        await SeedAsync(gateway, pia.CharacterId, 100, (Stone, 4));
        await SeedAsync(gateway, bo.CharacterId, 10);
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);

        // Bo 의 맵에는 우편함이 없다
        Assert.Equal(MailResultCodes.TooFar, (await MailAsync(b, new MailListRequest(), MailActions.List)).Code);

        // 응답을 잃어도 한 통 · 한 번만 빠진다
        hook.LoseNextReply = true;
        Assert.Equal(MailResultCodes.Ok, await SendCodeAsync(a, Letter("Bo", 30, (Stone, 4))));
        Assert.True(hook.Calls >= 2);
        Assert.Equal((69L, 0L, 30L), (await GoldOf(gateway, pia.CharacterId), await ItemsOf(gateway, pia.CharacterId, Stone), await GoldOf(gateway, WorldMailOptions.Owner(bo.CharacterId))));
        Assert.Equal(MailResultCodes.Ok, await SendCodeAsync(a, Letter("Bo", 0)));
        Assert.Equal(MailResultCodes.RateLimited, await SendCodeAsync(a, Letter("Bo", 0)));

        // Bo 가 받지 않는다 → 만료되면 Pia 에게 돌아온다 (서버 두 대가 함께 쓸어도 한 번)
        Assert.Equal(1, (await a.WaitForAsync<MailArrived>()).Unread);
        var back = Assert.Single((await MailboxAsync(a)).Mails);
        Assert.Equal((MailKinds.Returned, "Bo", 30u, true, 0u), (back.Kind, back.FromName, back.Gold, back.Claimable, back.ExpiresInSeconds));
        hook.LoseNextReply = true;
        Assert.Equal(MailResultCodes.Ok, (await MailAsync(a, new MailClaim { MailId = back.Id }, MailActions.Claim)).Code);
        Assert.Equal((98L, 4L, 0L), (await GoldOf(gateway, pia.CharacterId), await ItemsOf(gateway, pia.CharacterId, Stone), await GoldOf(gateway, WorldMailOptions.Owner(bo.CharacterId))));
        Assert.Equal(98u, (await a.WaitForAsync<Inventory>(i => i.Gold == 98)).Gold);

        // 시스템 우편 (게임 코드) — 다른 서버에 있어도 알리고, 같은 ID 로는 한 통
        var id = Guid.NewGuid();
        Assert.Equal(MailResultCodes.Ok, await Host(server).SendSystemMailAsync(bo.CharacterId, "Bo", "점검 보상", "고맙습니다", new WorldAssets(500, WorldAssets.None.Items), id));
        Assert.Equal(MailResultCodes.Ok, await Host(server).SendSystemMailAsync(bo.CharacterId, "Bo", "점검 보상", "고맙습니다", new WorldAssets(500, WorldAssets.None.Items), id));
        await b.WaitForAsync<MailArrived>(m => m.Unread >= 1);
        Assert.Equal(500, await GoldOf(gateway, WorldMailOptions.Owner(bo.CharacterId)));
    }

    [Fact]
    public async Task Auction_house_is_shared_by_two_servers_and_pays_everyone_by_mail()
    {
        MarketWorld(o => o.Auction.Durations = [TimeSpan.FromHours(1), TimeSpan.FromSeconds(10)]);
        await StartServerAsync("zone-a", [1]);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");               // zone-a — 파는 사람
        var bo = await CreateOnMapAsync(gateway, "bo", "Bo", 2);          // zone-b
        var cy = await CreateAsync(gateway, "cy", "Cy");                  // zone-a
        await SeedAsync(gateway, pia.CharacterId, 50, (Sword, 1), (Stone, 5), (Token, 1));
        await SeedAsync(gateway, bo.CharacterId, 500);
        await SeedAsync(gateway, cy.CharacterId, 500);
        var a = await TraderAsync(gateway, "pia", pia);
        var b = await TraderAsync(gateway, "bo", bo);
        var c = await TraderAsync(gateway, "cy", cy);
        var catalog = await a.WaitForAsync<AuctionCatalog>();
        Assert.Equal((2u, 10, 10), (catalog.ListingFee, catalog.SaleFeePercent, catalog.MaxListings));
        Assert.Equal([3600u, 10u], catalog.Durations);

        // 올리기 거절
        async Task<byte> CreateCodeAsync(ushort item, uint count, uint start, uint buyout, byte duration)
            => (await AuctionAsync(a, new AuctionCreate { ItemId = item, Count = count, StartPrice = start, Buyout = buyout, Duration = duration }, AuctionActions.Create)).Code;
        Assert.Equal(AuctionResultCodes.NotFound, await CreateCodeAsync(999, 1, 1, 0, 0));
        Assert.Equal(AuctionResultCodes.InvalidAmount, await CreateCodeAsync(Stone, 0, 1, 0, 0));
        Assert.Equal(AuctionResultCodes.InvalidAmount, await CreateCodeAsync(Stone, 1, 10, 9, 0));
        Assert.Equal(AuctionResultCodes.InvalidAmount, await CreateCodeAsync(Stone, 1, 10, 0, 2));
        Assert.Equal(AuctionResultCodes.NotTradable, await CreateCodeAsync(Token, 1, 10, 0, 0));
        Assert.Equal(AuctionResultCodes.NotOwned, await CreateCodeAsync(Stone, 6, 10, 0, 0));

        // 돌(1시간 · 즉시 구매 40), 검(10초 — 느린 기계에서도 아래 입찰이 끝나기 전에 마감되지 않게)
        var stone = await AuctionAsync(a, new AuctionCreate { ItemId = Stone, Count = 5, StartPrice = 20, Buyout = 40 }, AuctionActions.Create);
        Assert.Equal((AuctionResultCodes.Ok, 20u), (stone.Code, stone.Price));
        var sword = await AuctionAsync(a, new AuctionCreate { ItemId = Sword, Count = 1, StartPrice = 100, Duration = 1 }, AuctionActions.Create);
        Assert.Equal(AuctionResultCodes.Ok, sword.Code);
        Assert.DoesNotContain((await a.WaitForAsync<Inventory>(i => i.Gold == 46)).Items, i => i.ItemId is Sword or Stone);

        // 다른 서버에서 찾는다: 이름 · 아이템 · 내 것 · 모르는 조건
        var found = Assert.Single((await SearchAsync(b, new AuctionSearch { Text = "검" })).Auctions);
        Assert.Equal((sword.AuctionId, "Pia", Sword, 1u, 100u, 100u, 0u, 0, 0), (found.Id, found.SellerName, found.ItemId, found.Count, found.Price, found.MinBid, found.Buyout, (int)found.Bids, (int)found.Flags));
        Assert.InRange(found.EndsInSeconds, 1u, 10u);
        Assert.Equal(2, (await SearchAsync(b)).Auctions.Count);
        Assert.Empty((await SearchAsync(b, new AuctionSearch { Text = "없는 이름" })).Auctions);
        Assert.All((await SearchAsync(a, new AuctionSearch { Scope = AuctionScopes.Mine })).Auctions, i => Assert.Equal(AuctionFlags.Mine, i.Flags));
        Assert.Equal(AuctionResultCodes.InvalidAmount, (await AuctionAsync(b, new AuctionSearch { Scope = 9 }, AuctionActions.Search)).Code);
        Assert.Equal(AuctionResultCodes.NotSeller, (await AuctionAsync(b, new AuctionCancel { AuctionId = stone.AuctionId }, AuctionActions.Cancel)).Code);

        // 입찰: 자기 · 낮음 · 성공 → 다른 서버의 Cy 가 더 높게 → Bo 에게 환불 우편
        Assert.Equal(AuctionResultCodes.Self, (await AuctionAsync(a, new AuctionBid { AuctionId = sword.AuctionId, Amount = 100 }, AuctionActions.Bid)).Code);
        Assert.Equal((AuctionResultCodes.BidTooLow, 100u), (await AuctionAsync(b, new AuctionBid { AuctionId = sword.AuctionId, Amount = 99 }, AuctionActions.Bid)).Let(r => (r.Code, r.Price)));
        Assert.Equal((AuctionResultCodes.Ok, 200u), (await AuctionAsync(b, new AuctionBid { AuctionId = sword.AuctionId, Amount = 200 }, AuctionActions.Bid)).Let(r => (r.Code, r.Price)));
        Assert.Equal(300u, (await b.WaitForAsync<Inventory>(i => i.Gold == 300)).Gold);
        Assert.Equal(AuctionFlags.HighestBidder, Assert.Single((await SearchAsync(b, new AuctionSearch { Scope = AuctionScopes.Bids })).Auctions).Flags);
        Assert.Equal(AuctionResultCodes.HasBids, (await AuctionAsync(a, new AuctionCancel { AuctionId = sword.AuctionId }, AuctionActions.Cancel)).Code);
        Assert.Equal(AuctionResultCodes.NotEnoughGold, (await AuctionAsync(c, new AuctionBid { AuctionId = sword.AuctionId, Amount = 501 }, AuctionActions.Bid)).Code);
        Assert.Equal(AuctionResultCodes.Ok, (await AuctionAsync(c, new AuctionBid { AuctionId = sword.AuctionId, Amount = 300 }, AuctionActions.Bid)).Code);
        await b.WaitForAsync<MailArrived>();
        var refund = Assert.Single((await MailboxAsync(b)).Mails);
        Assert.Equal((MailKinds.AuctionOutbid, 200u, Sword, 1u), (refund.Kind, refund.Gold, refund.AboutItemId, refund.AboutCount));

        // 즉시 구매: 물건은 산 사람에게, 대금 40 - 10% 는 판 사람에게
        Assert.Equal((AuctionResultCodes.Ok, 40u), (await AuctionAsync(b, new AuctionBuyout { AuctionId = stone.AuctionId }, AuctionActions.Buyout)).Let(r => (r.Code, r.Price)));
        Assert.Equal(AuctionResultCodes.NotFound, (await AuctionAsync(c, new AuctionBuyout { AuctionId = stone.AuctionId }, AuctionActions.Buyout)).Code);
        await a.WaitForAsync<MailArrived>();
        Assert.Equal(36u, Assert.Single((await MailboxAsync(a)).Mails, m => m.Kind == MailKinds.AuctionSold).Gold);

        // 검은 시간이 지나 Cy 에게 — 서버 두 대가 함께 정산해도 한 번
        await c.WaitForAsync<MailArrived>(within: TimeSpan.FromSeconds(20));
        var won = await MailboxAsync(c);
        Assert.Equal(MailKinds.AuctionWon, Assert.Single(won.Mails).Kind);
        Assert.Equal((Sword, 1u), won.Items.Single().Let(i => (i.ItemId, i.Count)));
        Assert.Equal(MailResultCodes.Ok, (await MailAsync(c, new MailClaim { MailId = won.Mails[0].Id }, MailActions.Claim)).Code);
        Assert.Contains((await c.WaitForAsync<Inventory>(i => i.Items.Count > 0)).Items, i => i.ItemId == Sword);
        await a.WaitForAsync<MailArrived>(m => m.Unread == 2);

        // 모두 받으면: Pia 46 + 36 + 270, Bo 500 - 40, Cy 500 - 300 — 없어진 것은 올리는 값 4 와 수수료 34 뿐
        foreach (var client in new[] { a, b })
        {
            foreach (var mail in (await MailboxAsync(client)).Mails.Where(m => m.Claimable))
            {
                Assert.Equal(MailResultCodes.Ok, (await MailAsync(client, new MailClaim { MailId = mail.Id }, MailActions.Claim)).Code);
            }
        }

        Assert.Equal((352L, 460L, 200L), (await GoldOf(gateway, pia.CharacterId), await GoldOf(gateway, bo.CharacterId), await GoldOf(gateway, cy.CharacterId)));
        Assert.Equal((5L, 1L), (await ItemsOf(gateway, bo.CharacterId, Stone), await ItemsOf(gateway, cy.CharacterId, Sword)));
        Assert.Equal(0, await GoldOf(gateway, WorldAuctionOptions.Owner(pia.CharacterId)));
    }

    [Fact]
    public async Task Auction_bids_race_across_servers_and_lost_replies_never_create_or_destroy_assets()
    {
        MarketWorld();
        var hook = _ledgerHook = new LedgerHook { Reason = WorldLedgerReasons.Auction };
        await StartServerAsync("zone-a", [1], o => o.ReconnectGrace = TimeSpan.Zero);
        await StartServerAsync("zone-b", [2]);
        var gateway = Gateway();
        var pia = await CreateAsync(gateway, "pia", "Pia");
        await SeedAsync(gateway, pia.CharacterId, 10, (Stone, 1));
        var a = await TraderAsync(gateway, "pia", pia);
        hook.LoseNextReply = true;
        var listed = await AuctionAsync(a, new AuctionCreate { ItemId = Stone, Count = 1, StartPrice = 10, Buyout = 400 }, AuctionActions.Create);
        Assert.Equal(AuctionResultCodes.Ok, listed.Code);
        Assert.Single((await SearchAsync(a)).Auctions);
        Assert.Equal((8L, 1L), (await GoldOf(gateway, pia.CharacterId), await ItemsOf(gateway, WorldAuctionOptions.Owner(pia.CharacterId), Stone)));

        var bidders = new List<(CharacterRecord Hero, EntryClient Client)>();
        for (var i = 0; i < 4; i++)
        {
            var hero = await CreateOnMapAsync(gateway, "u" + i, "User" + i, 1 + i % 2);
            await SeedAsync(gateway, hero.CharacterId, 1000);
            bidders.Add((hero, await TraderAsync(gateway, "u" + i, hero)));
        }

        // 네 명이 두 서버에서 동시에 — 하나씩 들어가고 나머지는 새 가격으로 판단된다
        hook.LoseNextReply = true;
        await Task.WhenAll(bidders.Select((b, i) => Task.Run(async () =>
        {
            for (var n = 1; n <= 5; n++)
            {
                await AuctionAsync(b.Client, new AuctionBid { AuctionId = listed.AuctionId, Amount = (uint)(30 * n + 7 * i) }, AuctionActions.Bid);
            }
        })));
        var top = Assert.Single((await SearchAsync(a)).Auctions);
        Assert.Equal(top.Price, await GoldOf(gateway, WorldAuctionOptions.Owner(pia.CharacterId)));
        long total = top.Price;
        foreach (var (hero, _) in bidders)
        {
            total += await GoldOf(gateway, hero.CharacterId) + await GoldOf(gateway, WorldMailOptions.Owner(hero.CharacterId));
        }

        Assert.Equal(4000, total);

        // 동시에 즉시 구매 — 하나만. 화면의 골드도 원장과 같다
        hook.LoseNextReply = true;
        var buys = await Task.WhenAll(bidders.Select(b => AuctionAsync(b.Client, new AuctionBuyout { AuctionId = listed.AuctionId }, AuctionActions.Buyout)));
        Assert.Single(buys, r => r.Code == AuctionResultCodes.Ok);
        Assert.All(buys.Where(r => r.Code != AuctionResultCodes.Ok), r => Assert.Equal(AuctionResultCodes.NotFound, r.Code));
        Assert.Equal(360, await GoldOf(gateway, WorldMailOptions.Owner(pia.CharacterId))); // 400 - 10%
        long stones = 0;
        foreach (var (hero, client) in bidders)
        {
            var gold = await GoldOf(gateway, hero.CharacterId);
            Assert.Equal(gold, client.Received<Inventory>().Last().Gold);
            stones += await ItemsOf(gateway, WorldMailOptions.Owner(hero.CharacterId), Stone);
        }

        Assert.Equal(1, stones);

        // 열린 경매가 있으면 · 대금을 안 받았으면 캐릭터를 지울 수 없다
        await SeedMoreAsync(gateway, pia.CharacterId, Stone);
        var characters = gateway.GetRequiredService<WorldCharacterService>();
        a.Dispose();
        await WaitUntilAsync(async () => await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("pia") is null);
        Assert.Equal(WorldCharacterErrors.HasMail, (await characters.DeleteAsync("pia", pia.CharacterId)).Error.Code);
        var again = await TraderAsync(gateway, "pia", pia);
        Assert.Equal(1, (await again.WaitForAsync<MailCatalog>()).Unread); // 놓친 알림은 입장 때
        Assert.Equal(AuctionResultCodes.Ok, (await AuctionAsync(again, new AuctionCreate { ItemId = Stone, Count = 1, StartPrice = 10 }, AuctionActions.Create)).Code);
        again.Dispose();
        await WaitUntilAsync(async () => await gateway.GetRequiredService<IWorldSessionStore>().GetAsync("pia") is null);
        Assert.Equal(WorldCharacterErrors.InAuction, (await characters.DeleteAsync("pia", pia.CharacterId)).Error.Code);
    }

    private static async Task SeedMoreAsync(ServiceProvider gateway, string characterId, ushort item)
        => Assert.True((await Ledger(gateway).ApplyAsync(new LedgerOperation(characterId, "test.seed", Guid.NewGuid().ToString("N"), [AssetChange.Item($"item.{item}", 1)]))).IsSuccess);
}
