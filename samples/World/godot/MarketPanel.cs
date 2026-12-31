using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// 우편 · 경매장 패널 (M10) — M 또는 N 을 누르면 보이고, 다시 누르면 숨는다.
/// <list type="bullet">
/// <item>우편 (M, 우편함 — 하늘색 네모): 목록에서 고르면 본문, "첨부 받기" · "지우기". 받는 사람 · 제목 · 내용에 골드와 가방에서 고른 아이템을 붙여 보낸다 (접속하지 않은 캐릭터에게도)</item>
/// <item>경매장 (N, 경매인 — 금색 네모): 이름으로 찾기 · 내 경매 · 내 입찰, 고른 경매에 입찰 · 즉시 구매 · 거두기. 가방에서 고른 아이템을 시작가 · 즉시 구매가 · 기간을 정해 올린다. 물건 · 대금 · 환불은 우편으로 온다</item>
/// </list>
/// </summary>
public partial class MarketPanel : VBoxContainer
{
    private WorldConnection? _c;
    private Func<int?>? _selectedBagItem;
    private Action<string>? _log;
    private byte _scope = WorldAuctionScopes.All;

    private readonly VBoxContainer _mailBox;
    private readonly Label _mailTitle;
    private readonly ItemList _mails;
    private readonly Label _mailBody;
    private readonly LineEdit _to;
    private readonly LineEdit _subject;
    private readonly LineEdit _body;
    private readonly SpinBox _mailGold;
    private readonly CheckBox _mailItem;
    private readonly VBoxContainer _auctionBox;
    private readonly Label _auctionTitle;
    private readonly LineEdit _search;
    private readonly ItemList _auctions;
    private readonly SpinBox _bid;
    private readonly SpinBox _count;
    private readonly SpinBox _start;
    private readonly SpinBox _buyout;
    private readonly OptionButton _duration;

    public MarketPanel()
    {
        CustomMinimumSize = new Vector2(280, 0);
        Visible = false;

        _mailBox = new VBoxContainer { Visible = false };
        AddChild(_mailBox);
        _mailTitle = Text(_mailBox, Texts.Get("market.mail_title"));
        _mails = new ItemList { CustomMinimumSize = new Vector2(0, 150) };
        _mails.ItemSelected += _ => { if (SelectedMail() is { } id) _c?.OpenMail(id); };
        _mailBox.AddChild(_mails);
        _mailBody = Text(_mailBox, "");
        var mailActions = Row(_mailBox);
        mailActions.AddChild(Button(Texts.Get("market.take_attachment"), () => { if (SelectedMail() is { } id) _c?.ClaimMail(id); }));
        mailActions.AddChild(Button(Texts.Get("market.delete"), () => { if (SelectedMail() is { } id) _c?.DeleteMail(id); }));
        mailActions.AddChild(Button(Texts.Get("market.refresh"), () => _c?.RequestMail()));
        _mailBox.AddChild(new HSeparator());
        _to = Edit(_mailBox, Texts.Get("market.to"));
        _subject = Edit(_mailBox, Texts.Get("market.subject"));
        _body = Edit(_mailBox, Texts.Get("market.body"));
        _mailGold = Spin(Texts.Get("common.gold"), 0);
        _mailBox.AddChild(_mailGold);
        _mailItem = new CheckBox { Text = Texts.Get("market.attach_picked"), FocusMode = FocusModeEnum.None };
        _mailBox.AddChild(_mailItem);
        _mailBox.AddChild(Button(Texts.Get("market.send"), Send));

        _auctionBox = new VBoxContainer { Visible = false };
        AddChild(_auctionBox);
        _auctionTitle = Text(_auctionBox, Texts.Get("market.auction_title"));
        _search = Edit(_auctionBox, Texts.Get("market.item_filter"));
        _search.TextSubmitted += _ => Search(WorldAuctionScopes.All);
        var scopes = Row(_auctionBox);
        scopes.AddChild(Button(Texts.Get("market.search"), () => Search(WorldAuctionScopes.All)));
        scopes.AddChild(Button(Texts.Get("market.my_auctions"), () => Search(WorldAuctionScopes.Mine)));
        scopes.AddChild(Button(Texts.Get("market.my_bids"), () => Search(WorldAuctionScopes.Bids)));
        scopes.AddChild(Button("◀", () => Turn(-1)));
        scopes.AddChild(Button("▶", () => Turn(1)));
        _auctions = new ItemList { CustomMinimumSize = new Vector2(0, 170) };
        _auctions.ItemSelected += _ => { if (SelectedAuction() is { } a) _bid!.Value = a.MinBid; };
        _auctionBox.AddChild(_auctions);
        var bids = Row(_auctionBox);
        _bid = Spin(Texts.Get("market.bid"), 1);
        bids.AddChild(_bid);
        bids.AddChild(Button(Texts.Get("market.bid"), () => OnAuction(a => _c!.BidAuction(a.Id, (uint)_bid.Value))));
        bids.AddChild(Button(Texts.Get("market.buyout"), () => OnAuction(a => _c!.BuyoutAuction(a.Id))));
        bids.AddChild(Button(Texts.Get("market.cancel"), () => OnAuction(a => _c!.CancelAuction(a.Id))));
        _auctionBox.AddChild(new HSeparator());
        Text(_auctionBox, Texts.Get("market.list_title"));
        _count = Spin(Texts.Get("market.count"), 1);
        _auctionBox.AddChild(_count);
        _start = Spin(Texts.Get("market.start_price"), 1);
        _auctionBox.AddChild(_start);
        _buyout = Spin(Texts.Get("market.buyout_price"), 0);
        _auctionBox.AddChild(_buyout);
        var list = Row(_auctionBox);
        _duration = new OptionButton { FocusMode = FocusModeEnum.None, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddChild(_duration);
        list.AddChild(Button(Texts.Get("market.list"), Create));
    }

    private static Label Text(Container parent, string text)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        parent.AddChild(label);
        return label;
    }

    private static LineEdit Edit(Container parent, string placeholder)
    {
        var edit = new LineEdit { PlaceholderText = placeholder, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        parent.AddChild(edit);
        return edit;
    }

    private static HBoxContainer Row(Container parent)
    {
        var row = new HBoxContainer();
        parent.AddChild(row);
        return row;
    }

    private static SpinBox Spin(string prefix, double min)
        => new() { MinValue = min, MaxValue = 1_000_000, Step = 1, Value = min, Prefix = prefix, SizeFlagsHorizontal = SizeFlags.ExpandFill };

    private static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
        button.Pressed += pressed;
        return button;
    }

    /// <summary>글자 칸에 쓰는 중이다 (단축키를 막는다).</summary>
    public bool IsTyping => new[] { _to, _subject, _body, _search }.Any(e => e.HasFocus()) || new[] { _mailGold, _bid, _count, _start, _buyout }.Any(s => s.GetLineEdit().HasFocus());

    /// <param name="selectedBagItem">가방(Main)에서 고른 아이템 ID.</param>
    /// <param name="log">채팅 창에 한 줄.</param>
    public void Attach(WorldConnection c, Func<int?> selectedBagItem, Action<string> log)
    {
        _c = c;
        _selectedBagItem = selectedBagItem;
        _log = log;
        c.Mail.CatalogChanged += () =>
        {
            if (c.Mail.Unread > 0) log(Texts.Get("market.unread_hint", c.Mail.Unread));
            Refresh();
        };
        c.Mail.Arrived += unread =>
        {
            log(Texts.Get("market.new_mail", unread));
            if (Visible && _mailBox.Visible) c.RequestMail();
            Refresh();
        };
        c.Mail.Changed += Refresh;
        c.Mail.Opened += m => _mailBody.Text = m.Body;
        c.Mail.Result += r =>
        {
            if (r.Code != WorldMailResultCodes.Ok) log(Texts.Get("market.mail_log", r.ItemId != 0 ? WanderItems.Name(r.ItemId) + " — " : "", MailReason(r.Code)));
            else if (r.Action == WorldMailActions.Send) log(Texts.Get("market.mail_sent"));
            else if (r.Action == WorldMailActions.Claim) log(Texts.Get("market.attachment_taken"));
        };
        c.Auction.CatalogChanged += () =>
        {
            FillDurations(c);
            Refresh();
        };
        c.Auction.Changed += Refresh;
        c.Auction.Result += r =>
        {
            if (r.Code != WorldAuctionResultCodes.Ok) log(Texts.Get("market.auction_log", AuctionReason(r)));
            else
            {
                log(Texts.Get("market.auction_log", r.Action switch { WorldAuctionActions.Create => Texts.Get("market.listed"), WorldAuctionActions.Bid => Texts.Get("market.bid_done", r.Price), WorldAuctionActions.Buyout => Texts.Get("market.bought"), _ => Texts.Get("market.canceled") }));
                Search(_scope);
            }
        };
        FillDurations(c); // 정의는 입장하면서 이미 왔을 수 있다
        Refresh();
    }

    private void FillDurations(WorldConnection c)
    {
        _duration.Clear();
        foreach (var d in c.Auction.Durations) _duration.AddItem(Span(d));
    }

    /// <summary>M: 우편을 보이거나 숨긴다.</summary>
    public void ToggleMail()
    {
        if (Show(_mailBox)) _c?.RequestMail();
    }

    /// <summary>N: 경매장을 보이거나 숨긴다.</summary>
    public void ToggleAuction()
    {
        if (Show(_auctionBox)) Search(_scope);
    }

    private bool Show(VBoxContainer box)
    {
        var show = !Visible || !box.Visible;
        _mailBox.Visible = show && box == _mailBox;
        _auctionBox.Visible = show && box == _auctionBox;
        Visible = show;
        return show;
    }

    public void Refresh()
    {
        var c = _c;
        if (c is null) return;
        var mail = c.Mail;
        _mailTitle.Text = !mail.Available ? Texts.Get("market.no_mail_server") : Texts.Get("market.mail_line", mail.Total, mail.Unread, mail.Postage, Near(c, mail.Npcs));
        var selected = SelectedMail();
        _mails.Clear();
        foreach (var m in mail.Mails)
        {
            var attached = string.Join(" · ", mail.ItemsOf(m.Id).Select(i => $"{WanderItems.Name(i.ItemId)} ×{i.Count}").Concat(m.Gold > 0 ? new[] { Texts.Get("market.gold_amount", m.Gold) } : Array.Empty<string>()));
            var index = _mails.AddItem($"{(m.Opened ? "" : "● ")}{Title(m)}{(attached.Length > 0 ? $" [{attached}{(m.Claimable ? "" : Texts.Get("market.taken_tag"))}]" : "")}");
            _mails.SetItemMetadata(index, m.Id);
            if (m.Id == selected) _mails.Select(index);
        }

        var auction = c.Auction;
        _auctionTitle.Text = !auction.Available ? Texts.Get("market.no_auction_server") : Texts.Get("market.auction_line", auction.Page + 1, auction.More ? Texts.Get("market.more_tag") : "", auction.ListingFee, auction.SaleFeePercent, Near(c, auction.Npcs));
        var picked = SelectedAuction()?.Id;
        _auctions.Clear();
        foreach (var a in auction.Auctions)
        {
            var mark = (a.Flags & WorldAuctionFlags.Mine) != 0 ? Texts.Get("market.mine_mark") : (a.Flags & WorldAuctionFlags.HighestBidder) != 0 ? Texts.Get("market.top_mark") : "";
            var index = _auctions.AddItem(Texts.Get("market.auction_row", mark, WanderItems.Name(a.ItemId), a.Count, a.Price, a.Buyout > 0 ? Texts.Get("market.buyout_tag", a.Buyout) : "", a.Bids, Span(TimeSpan.FromSeconds(a.EndsInSeconds)), a.SellerName));
            _auctions.SetItemMetadata(index, a.Id);
            if (a.Id == picked) _auctions.Select(index);
        }
    }

    private static string Near(WorldConnection c, IReadOnlyList<QuestNpcInfo> npcs)
        => npcs.Count > 0 && npcs.Where(n => WanderSession.IsHere(c, n.MapId)).OrderBy(n => Math.Abs(n.X - c.Movement.X)).Select(n => n.Name).FirstOrDefault() is { } name ? Texts.Get("market.near_tag", name) : "";

    private static string Title(MailInfo m)
    {
        var about = m.AboutItemId != 0 ? $"{WanderItems.Name(m.AboutItemId)} ×{m.AboutCount}" : "";
        return m.Kind switch
        {
            WorldMailKinds.Player => $"{m.FromName}: {m.Subject}",
            WorldMailKinds.AuctionWon => Texts.Get("market.mail_bought", about),
            WorldMailKinds.AuctionSold => Texts.Get("market.mail_sold", about),
            WorldMailKinds.AuctionOutbid => Texts.Get("market.mail_outbid", about),
            WorldMailKinds.AuctionExpired => Texts.Get("market.mail_unsold", about),
            WorldMailKinds.AuctionCancelled => Texts.Get("market.mail_canceled", about),
            WorldMailKinds.Returned => Texts.Get("market.mail_returned", m.Subject),
            _ => m.Subject,
        };
    }

    private static string Span(TimeSpan t) => t.TotalDays >= 1 ? Texts.Get("market.days", t.TotalDays) : t.TotalHours >= 1 ? Texts.Get("market.hours", t.TotalHours) : t.TotalMinutes >= 1 ? Texts.Get("market.minutes", t.TotalMinutes) : Texts.Get("market.seconds", t.TotalSeconds);

    private static string? Selected(ItemList list)
        => list.GetSelectedItems() is { Length: > 0 } picked && list.GetItemMetadata(picked[0]).VariantType == Variant.Type.String ? list.GetItemMetadata(picked[0]).AsString() : null;

    private string? SelectedMail() => Selected(_mails);

    private AuctionInfo? SelectedAuction()
        => Selected(_auctions) is { } id && _c?.Auction.Auctions.Where(a => a.Id == id).Select(a => (AuctionInfo?)a).FirstOrDefault() is { } found ? found : null;

    private void OnAuction(Action<AuctionInfo> act)
    {
        if (_c is null) return;
        if (SelectedAuction() is { } auction) act(auction);
        else _log?.Invoke(Texts.Get("market.pick_auction"));
    }

    private void Send()
    {
        if (_c is null) return;
        KeyValuePair<ushort, uint>[]? items = null;
        if (_mailItem.ButtonPressed && _selectedBagItem?.Invoke() is { } id && _c.Combat.Items.TryGetValue((ushort)id, out var count)) items = new[] { new KeyValuePair<ushort, uint>((ushort)id, count) };
        _c.SendMail(_to.Text.Trim(), _subject.Text.Trim(), _body.Text, (uint)_mailGold.Value, items);
        _mailGold.Value = 0;
        _mailItem.ButtonPressed = false;
    }

    private void Search(byte scope, ushort page = 0)
    {
        _scope = scope;
        _c?.SearchAuctions(scope, scope == WorldAuctionScopes.All ? _search.Text.Trim() : "", page: page);
    }

    private void Turn(int by)
    {
        if (_c is null || (by > 0 && !_c.Auction.More) || _c.Auction.Page + by < 0) return;
        Search(_scope, (ushort)(_c.Auction.Page + by));
    }

    private void Create()
    {
        if (_c is null) return;
        if (_selectedBagItem?.Invoke() is { } id) _c.CreateAuction((ushort)id, (uint)_count.Value, (uint)_start.Value, (uint)_buyout.Value, (byte)Math.Max(0, _duration.Selected));
        else _log?.Invoke(Texts.Get("market.pick_item"));
    }

    private static string MailReason(byte code) => code switch
    {
        WorldMailResultCodes.Unavailable => Texts.Get("market.no_mail_server"),
        WorldMailResultCodes.NotFound => Texts.Get("market.no_mail"),
        WorldMailResultCodes.TooFar => Texts.Get("market.mailbox_far"),
        WorldMailResultCodes.InvalidText => Texts.Get("market.bad_subject"),
        WorldMailResultCodes.InvalidAmount => Texts.Get("market.bad_attachment"),
        WorldMailResultCodes.NotOwned => Texts.Get("market.not_enough_all"),
        WorldMailResultCodes.NotSendable => Texts.Get("market.cannot_send_item"),
        WorldMailResultCodes.MailboxFull => Texts.Get("market.recipient_full"),
        WorldMailResultCodes.BagFull => Texts.Get("common.bag_full"),
        WorldMailResultCodes.Busy => Texts.Get("market.busy"),
        WorldMailResultCodes.Loading => Texts.Get("common.loading"),
        WorldMailResultCodes.InTrade => Texts.Get("common.in_trade"),
        WorldMailResultCodes.Self => Texts.Get("market.self_mail"),
        WorldMailResultCodes.NothingToClaim => Texts.Get("market.nothing_to_take"),
        WorldMailResultCodes.HasAttachments => Texts.Get("market.take_first"),
        WorldMailResultCodes.Blocked => Texts.Get("market.blocked_text"),
        WorldMailResultCodes.RateLimited => Texts.Get("market.too_many_mails"),
        WorldMailResultCodes.RecipientNotFound => Texts.Get("market.no_recipient"),
        _ => Texts.Get("common.code", code),
    };

    private static string AuctionReason(AuctionResult r) => r.Code switch
    {
        WorldAuctionResultCodes.Unavailable => Texts.Get("market.no_auction_server"),
        WorldAuctionResultCodes.NotFound => Texts.Get("market.auction_over"),
        WorldAuctionResultCodes.TooFar => Texts.Get("market.auctioneer_far"),
        WorldAuctionResultCodes.InvalidAmount => Texts.Get("market.bad_price"),
        WorldAuctionResultCodes.NotOwned => Texts.Get("common.not_owned"),
        WorldAuctionResultCodes.NotTradable => Texts.Get("common.not_tradable"),
        WorldAuctionResultCodes.NotEnoughGold => Texts.Get("common.not_enough_gold"),
        WorldAuctionResultCodes.TooManyListings => Texts.Get("market.too_many_listings"),
        WorldAuctionResultCodes.BidTooLow => Texts.Get("market.bid_low", r.Price),
        WorldAuctionResultCodes.Self => Texts.Get("market.own_auction"),
        WorldAuctionResultCodes.NoBuyout => Texts.Get("market.no_buyout"),
        WorldAuctionResultCodes.HasBids => Texts.Get("market.has_bids"),
        WorldAuctionResultCodes.NotSeller => Texts.Get("market.not_yours"),
        WorldAuctionResultCodes.Busy => Texts.Get("market.busy"),
        WorldAuctionResultCodes.Loading => Texts.Get("common.loading"),
        WorldAuctionResultCodes.InTrade => Texts.Get("common.in_trade"),
        _ => Texts.Get("common.code", r.Code),
    };
}
