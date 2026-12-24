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
        _mailTitle = Text(_mailBox, "우편");
        _mails = new ItemList { CustomMinimumSize = new Vector2(0, 150) };
        _mails.ItemSelected += _ => { if (SelectedMail() is { } id) _c?.OpenMail(id); };
        _mailBox.AddChild(_mails);
        _mailBody = Text(_mailBox, "");
        var mailActions = Row(_mailBox);
        mailActions.AddChild(Button("첨부 받기", () => { if (SelectedMail() is { } id) _c?.ClaimMail(id); }));
        mailActions.AddChild(Button("지우기", () => { if (SelectedMail() is { } id) _c?.DeleteMail(id); }));
        mailActions.AddChild(Button("새로 고침", () => _c?.RequestMail()));
        _mailBox.AddChild(new HSeparator());
        _to = Edit(_mailBox, "받는 사람");
        _subject = Edit(_mailBox, "제목");
        _body = Edit(_mailBox, "내용");
        _mailGold = Spin("골드", 0);
        _mailBox.AddChild(_mailGold);
        _mailItem = new CheckBox { Text = "가방에서 고른 아이템을 모두 붙인다", FocusMode = FocusModeEnum.None };
        _mailBox.AddChild(_mailItem);
        _mailBox.AddChild(Button("보내기", Send));

        _auctionBox = new VBoxContainer { Visible = false };
        AddChild(_auctionBox);
        _auctionTitle = Text(_auctionBox, "경매장");
        _search = Edit(_auctionBox, "아이템 이름 (비우면 모두)");
        _search.TextSubmitted += _ => Search(WorldAuctionScopes.All);
        var scopes = Row(_auctionBox);
        scopes.AddChild(Button("찾기", () => Search(WorldAuctionScopes.All)));
        scopes.AddChild(Button("내 경매", () => Search(WorldAuctionScopes.Mine)));
        scopes.AddChild(Button("내 입찰", () => Search(WorldAuctionScopes.Bids)));
        scopes.AddChild(Button("◀", () => Turn(-1)));
        scopes.AddChild(Button("▶", () => Turn(1)));
        _auctions = new ItemList { CustomMinimumSize = new Vector2(0, 170) };
        _auctions.ItemSelected += _ => { if (SelectedAuction() is { } a) _bid!.Value = a.MinBid; };
        _auctionBox.AddChild(_auctions);
        var bids = Row(_auctionBox);
        _bid = Spin("입찰", 1);
        bids.AddChild(_bid);
        bids.AddChild(Button("입찰", () => OnAuction(a => _c!.BidAuction(a.Id, (uint)_bid.Value))));
        bids.AddChild(Button("즉시 구매", () => OnAuction(a => _c!.BuyoutAuction(a.Id))));
        bids.AddChild(Button("거두기", () => OnAuction(a => _c!.CancelAuction(a.Id))));
        _auctionBox.AddChild(new HSeparator());
        Text(_auctionBox, "올리기 — 가방(I)에서 고른 아이템");
        _count = Spin("개수", 1);
        _auctionBox.AddChild(_count);
        _start = Spin("시작가", 1);
        _auctionBox.AddChild(_start);
        _buyout = Spin("즉시 구매가 (0 = 없음)", 0);
        _auctionBox.AddChild(_buyout);
        var list = Row(_auctionBox);
        _duration = new OptionButton { FocusMode = FocusModeEnum.None, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddChild(_duration);
        list.AddChild(Button("올리기", Create));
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
            if (c.Mail.Unread > 0) log($"(읽지 않은 우편 {c.Mail.Unread}통 — 우편함에서 M)");
            Refresh();
        };
        c.Mail.Arrived += unread =>
        {
            log($"(새 우편이 왔습니다 — 읽지 않은 우편 {unread}통)");
            if (Visible && _mailBox.Visible) c.RequestMail();
            Refresh();
        };
        c.Mail.Changed += Refresh;
        c.Mail.Opened += m => _mailBody.Text = m.Body;
        c.Mail.Result += r =>
        {
            if (r.Code != WorldMailResultCodes.Ok) log($"(우편: {(r.ItemId != 0 ? WanderItems.Name(r.ItemId) + " — " : "")}{MailReason(r.Code)})");
            else if (r.Action == WorldMailActions.Send) log("(우편을 보냈습니다)");
            else if (r.Action == WorldMailActions.Claim) log("(첨부를 받았습니다)");
        };
        c.Auction.CatalogChanged += () =>
        {
            FillDurations(c);
            Refresh();
        };
        c.Auction.Changed += Refresh;
        c.Auction.Result += r =>
        {
            if (r.Code != WorldAuctionResultCodes.Ok) log($"(경매: {AuctionReason(r)})");
            else
            {
                log($"(경매: {r.Action switch { WorldAuctionActions.Create => "올렸습니다", WorldAuctionActions.Bid => $"{r.Price} 골드로 입찰했습니다", WorldAuctionActions.Buyout => "샀습니다 — 물건은 우편으로", _ => "거뒀습니다 — 물건은 우편으로" }})");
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
        _mailTitle.Text = !mail.Available ? "우편을 쓸 수 없는 서버" : $"우편 {mail.Total}통 (읽지 않음 {mail.Unread}) · 한 통 {mail.Postage} 골드{Near(c, mail.Npcs)}";
        var selected = SelectedMail();
        _mails.Clear();
        foreach (var m in mail.Mails)
        {
            var attached = string.Join(" · ", mail.ItemsOf(m.Id).Select(i => $"{WanderItems.Name(i.ItemId)} ×{i.Count}").Concat(m.Gold > 0 ? new[] { $"골드 {m.Gold}" } : Array.Empty<string>()));
            var index = _mails.AddItem($"{(m.Opened ? "" : "● ")}{Title(m)}{(attached.Length > 0 ? $" [{attached}{(m.Claimable ? "" : " — 받음")}]" : "")}");
            _mails.SetItemMetadata(index, m.Id);
            if (m.Id == selected) _mails.Select(index);
        }

        var auction = c.Auction;
        _auctionTitle.Text = !auction.Available ? "경매장을 쓸 수 없는 서버" : $"경매장 — {auction.Page + 1}쪽{(auction.More ? " (더 있음)" : "")} · 올리기 {auction.ListingFee} 골드 · 수수료 {auction.SaleFeePercent}%{Near(c, auction.Npcs)}";
        var picked = SelectedAuction()?.Id;
        _auctions.Clear();
        foreach (var a in auction.Auctions)
        {
            var mark = (a.Flags & WorldAuctionFlags.Mine) != 0 ? "[내 것] " : (a.Flags & WorldAuctionFlags.HighestBidder) != 0 ? "[최고 입찰] " : "";
            var index = _auctions.AddItem($"{mark}{WanderItems.Name(a.ItemId)} ×{a.Count} — {a.Price}{(a.Buyout > 0 ? $" / 즉시 {a.Buyout}" : "")} · 입찰 {a.Bids} · {Span(TimeSpan.FromSeconds(a.EndsInSeconds))} · {a.SellerName}");
            _auctions.SetItemMetadata(index, a.Id);
            if (a.Id == picked) _auctions.Select(index);
        }
    }

    private static string Near(WorldConnection c, IReadOnlyList<QuestNpcInfo> npcs)
        => npcs.Count > 0 && npcs.Where(n => WanderSession.IsHere(c, n.MapId)).OrderBy(n => Math.Abs(n.X - c.Movement.X)).Select(n => n.Name).FirstOrDefault() is { } name ? $" · {name} 옆에서" : "";

    private static string Title(MailInfo m)
    {
        var about = m.AboutItemId != 0 ? $"{WanderItems.Name(m.AboutItemId)} ×{m.AboutCount}" : "";
        return m.Kind switch
        {
            WorldMailKinds.Player => $"{m.FromName}: {m.Subject}",
            WorldMailKinds.AuctionWon => $"경매 — {about} 을(를) 샀습니다",
            WorldMailKinds.AuctionSold => $"경매 — {about} 이(가) 팔렸습니다",
            WorldMailKinds.AuctionOutbid => $"경매 — {about} 입찰이 밀렸습니다",
            WorldMailKinds.AuctionExpired => $"경매 — {about} 이(가) 팔리지 않았습니다",
            WorldMailKinds.AuctionCancelled => $"경매 — {about} 을(를) 거뒀습니다",
            WorldMailKinds.Returned => $"돌아온 우편: {m.Subject}",
            _ => m.Subject,
        };
    }

    private static string Span(TimeSpan t) => t.TotalDays >= 1 ? $"{t.TotalDays:0}일" : t.TotalHours >= 1 ? $"{t.TotalHours:0}시간" : t.TotalMinutes >= 1 ? $"{t.TotalMinutes:0}분" : $"{t.TotalSeconds:0}초";

    private static string? Selected(ItemList list)
        => list.GetSelectedItems() is { Length: > 0 } picked && list.GetItemMetadata(picked[0]).VariantType == Variant.Type.String ? list.GetItemMetadata(picked[0]).AsString() : null;

    private string? SelectedMail() => Selected(_mails);

    private AuctionInfo? SelectedAuction()
        => Selected(_auctions) is { } id && _c?.Auction.Auctions.Where(a => a.Id == id).Select(a => (AuctionInfo?)a).FirstOrDefault() is { } found ? found : null;

    private void OnAuction(Action<AuctionInfo> act)
    {
        if (_c is null) return;
        if (SelectedAuction() is { } auction) act(auction);
        else _log?.Invoke("(경매를 먼저 고르세요)");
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
        else _log?.Invoke("(가방에서 올릴 아이템을 먼저 고르세요)");
    }

    private static string MailReason(byte code) => code switch
    {
        WorldMailResultCodes.Unavailable => "우편을 쓸 수 없는 서버",
        WorldMailResultCodes.NotFound => "없는 우편",
        WorldMailResultCodes.TooFar => "우편함에서 너무 멂",
        WorldMailResultCodes.InvalidText => "제목이 비었거나 너무 김",
        WorldMailResultCodes.InvalidAmount => "첨부가 맞지 않음",
        WorldMailResultCodes.NotOwned => "골드(우편값 포함) · 아이템이 모자람",
        WorldMailResultCodes.NotSendable => "보낼 수 없는 아이템",
        WorldMailResultCodes.MailboxFull => "받는 사람의 우편함이 가득 참",
        WorldMailResultCodes.BagFull => "가방이 다 참",
        WorldMailResultCodes.Busy => "앞 요청을 처리 중 — 잠시 뒤에",
        WorldMailResultCodes.Loading => "아직 불러오는 중",
        WorldMailResultCodes.InTrade => "거래 중에는 쓸 수 없음",
        WorldMailResultCodes.Self => "자기에게는 보낼 수 없음",
        WorldMailResultCodes.NothingToClaim => "받을 첨부가 없음",
        WorldMailResultCodes.HasAttachments => "첨부를 먼저 받아야 지울 수 있음",
        WorldMailResultCodes.Blocked => "보낼 수 없는 내용",
        WorldMailResultCodes.RateLimited => "우편을 너무 자주 보냄",
        WorldMailResultCodes.RecipientNotFound => "받는 사람이 없음",
        _ => $"코드 {code}",
    };

    private static string AuctionReason(AuctionResult r) => r.Code switch
    {
        WorldAuctionResultCodes.Unavailable => "경매장을 쓸 수 없는 서버",
        WorldAuctionResultCodes.NotFound => "이미 끝난 경매",
        WorldAuctionResultCodes.TooFar => "경매인에게서 너무 멂",
        WorldAuctionResultCodes.InvalidAmount => "개수 · 가격이 맞지 않음",
        WorldAuctionResultCodes.NotOwned => "가진 것보다 많음",
        WorldAuctionResultCodes.NotTradable => "거래할 수 없는 아이템",
        WorldAuctionResultCodes.NotEnoughGold => "골드가 모자람",
        WorldAuctionResultCodes.TooManyListings => "더 올릴 수 없음",
        WorldAuctionResultCodes.BidTooLow => $"입찰이 낮음 — {r.Price} 골드부터",
        WorldAuctionResultCodes.Self => "내 경매에는 입찰할 수 없음",
        WorldAuctionResultCodes.NoBuyout => "즉시 구매가 없는 경매",
        WorldAuctionResultCodes.HasBids => "입찰이 있어 거둘 수 없음",
        WorldAuctionResultCodes.NotSeller => "내가 올린 경매가 아님",
        WorldAuctionResultCodes.Busy => "앞 요청을 처리 중 — 잠시 뒤에",
        WorldAuctionResultCodes.Loading => "아직 불러오는 중",
        WorldAuctionResultCodes.InTrade => "거래 중에는 쓸 수 없음",
        _ => $"코드 {r.Code}",
    };
}
