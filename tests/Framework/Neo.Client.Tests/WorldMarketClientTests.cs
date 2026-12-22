using System.Reflection;
using Neo.Client.World;
using Neo.World.Protocol;
using ServerAuction = Neo.World.Auction;
using ServerCharacters = Neo.World.Characters;
using ServerMail = Neo.World.Mail;

namespace Neo.Client.Tests;

/// <summary>
/// 월드 SDK 의 우편 · 경매장 상태 (<see cref="WorldMailbox"/> · <see cref="WorldAuction"/>, M10) — 서버 메시지를 차례로 넣어 본다.
/// 실제 서버와 붙인 흐름은 Neo Wander 샘플 테스트.
/// </summary>
public sealed class WorldMarketClientTests
{
    [Fact]
    public void Mailbox_follows_catalog_arrivals_list_reading_claiming_and_deleting()
    {
        var mailbox = new WorldMailbox();
        var events = new List<string>();
        mailbox.CatalogChanged += () => events.Add("catalog");
        mailbox.Changed += () => events.Add($"changed:{mailbox.Mails.Count}:{mailbox.Unread}");
        mailbox.Arrived += unread => events.Add($"arrived:{unread}");
        mailbox.Opened += c => events.Add($"opened:{c.Body}");
        mailbox.Result += r => events.Add($"result:{r.Action}:{r.Code}");
        Assert.False(mailbox.Available);

        mailbox.Handle(new MailCatalog { Postage = 1, MaxItems = 5, Unread = 1 });
        mailbox.Handle(new MailArrived { Unread = 2 });
        Assert.Equal((true, 1u, 5, 2), (mailbox.Available, mailbox.Postage, mailbox.MaxItems, mailbox.Unread));

        var list = new MailList { Total = 2, Unread = 2 };
        list.Mails.Add(new MailInfo { Id = "m-1", Kind = WorldMailKinds.Player, FromName = "Pia", Gold = 10, Claimable = true });
        list.Mails.Add(new MailInfo { Id = "m-2", Kind = WorldMailKinds.System });
        list.Items.Add(new MailItem { Mail = 0, ItemId = 7, Count = 3 });
        list.Items.Add(new MailItem { Mail = 9, ItemId = 8, Count = 1 }); // 없는 순번은 버린다
        mailbox.Handle(list);
        Assert.Equal((7, 3u), mailbox.ItemsOf("m-1").Select(i => ((int)i.ItemId, i.Count)).Single());
        Assert.Empty(mailbox.ItemsOf("m-2"));
        Assert.Empty(mailbox.ItemsOf("none"));

        mailbox.Handle(new MailContent { MailId = "m-2", Body = "안녕" });
        mailbox.Handle(new MailContent { MailId = "m-2", Body = "안녕" }); // 두 번 읽어도 수는 한 번만 준다
        Assert.Equal(1, mailbox.Unread);
        mailbox.Handle(new MailResult { Action = WorldMailActions.Claim, Code = WorldMailResultCodes.BagFull, MailId = "m-1" });
        Assert.True(mailbox.TryGet("m-1", out var mail) && mail.Claimable);
        mailbox.Handle(new MailResult { Action = WorldMailActions.Claim, Code = WorldMailResultCodes.Ok, MailId = "m-1" });
        Assert.True(mailbox.TryGet("m-1", out mail) && mail is { Claimable: false, Opened: true });
        mailbox.Handle(new MailResult { Action = WorldMailActions.Delete, Code = WorldMailResultCodes.Ok, MailId = "m-1" });
        Assert.Equal((1, 0, "m-2"), (mailbox.Total, mailbox.Unread, mailbox.Mails.Single().Id));
        Assert.Equal(
            ["catalog", "arrived:2", "changed:2:2", "changed:2:1", "opened:안녕", "opened:안녕", "result:4:9", "changed:2:0", "result:4:0", "changed:1:0", "result:5:0"],
            events);
    }

    [Fact]
    public void Auction_keeps_the_catalog_and_the_last_page()
    {
        var auction = new WorldAuction();
        var results = new List<AuctionResult>();
        auction.Result += results.Add;
        var catalog = new AuctionCatalog { ListingFee = 1, SaleFeePercent = 5, MaxListings = 10 };
        catalog.Durations.AddRange([7200u, 43200u]);
        auction.Handle(catalog);
        Assert.Equal([TimeSpan.FromHours(2), TimeSpan.FromHours(12)], auction.Durations);
        Assert.Equal((105u, 4080218931u), (auction.Proceeds(110), auction.Proceeds(uint.MaxValue)));

        var page = new AuctionPage { Scope = WorldAuctionScopes.Mine, Page = 2, More = true };
        page.Auctions.Add(new AuctionInfo { Id = "a-1", Price = 100, Flags = WorldAuctionFlags.Mine });
        auction.Handle(page);
        Assert.Equal((WorldAuctionScopes.Mine, 2, true, "a-1"), (auction.Scope, auction.Page, auction.More, auction.Auctions.Single().Id));
        auction.Handle(new AuctionPage());
        Assert.Empty(auction.Auctions);
        auction.Handle(new AuctionResult { Action = WorldAuctionActions.Bid, Code = WorldAuctionResultCodes.BidTooLow, Price = 105 });
        Assert.Equal(105u, Assert.Single(results).Price);
    }

    [Fact]
    public void Codes_match_the_server()
    {
        AssertSameConstants(typeof(ServerMail.MailKinds), typeof(WorldMailKinds));
        AssertSameConstants(typeof(ServerMail.MailActions), typeof(WorldMailActions));
        AssertSameConstants(typeof(ServerMail.MailResultCodes), typeof(WorldMailResultCodes));
        AssertSameConstants(typeof(ServerAuction.AuctionScopes), typeof(WorldAuctionScopes));
        AssertSameConstants(typeof(ServerAuction.AuctionSorts), typeof(WorldAuctionSorts));
        AssertSameConstants(typeof(ServerAuction.AuctionFlags), typeof(WorldAuctionFlags));
        AssertSameConstants(typeof(ServerAuction.AuctionActions), typeof(WorldAuctionActions));
        AssertSameConstants(typeof(ServerAuction.AuctionResultCodes), typeof(WorldAuctionResultCodes));
        Assert.Equal(ServerCharacters.WorldCharacterErrors.HasMail, WorldErrorCodes.CharacterHasMail);
        Assert.Equal(ServerCharacters.WorldCharacterErrors.InAuction, WorldErrorCodes.CharacterInAuction);
    }

    private static void AssertSameConstants(Type server, Type client)
    {
        static Dictionary<string, object?> Read(Type type) => type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral)
            .ToDictionary(f => f.Name, f => f.GetRawConstantValue());
        Assert.Equal(Read(server), Read(client));
    }
}
