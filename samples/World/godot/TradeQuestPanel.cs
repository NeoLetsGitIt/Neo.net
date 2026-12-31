using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// 오른쪽 끝 패널 (M8): 퀘스트 추적기 · NPC 대화 · 거래 창.
/// <list type="bullet">
/// <item>퀘스트: 진행 중인 퀘스트와 목표별 진행(예: 슬라임 3/5), 반납할 수 있으면 ✔. T 로 가까운 NPC 에게 말하면 대화 — 받기 · 반납 줄을 두 번 누른다. 진행 중 줄을 Shift + 두 번 누르면 버린다</item>
/// <item>거래: 이름으로 신청 · 받은 신청 수락/거절, 내 제안(골드 + 가방에서 고른 아이템) · 상대 제안, 잠금 → 확정. 제안을 바꾸면 상대의 잠금이 풀린다</item>
/// </list>
/// </summary>
public partial class TradeQuestPanel : VBoxContainer
{
    private WorldConnection? _c;
    private Func<int?>? _selectedBagItem;
    private Action<string>? _log;
    private readonly Dictionary<ushort, uint> _offerItems = new();

    private Label _questTitle = null!;
    private ItemList _quests = null!;
    private Label _dialogTitle = null!;
    private ItemList _dialog = null!;
    private Label _tradeTitle = null!;
    private LineEdit _tradeName = null!;
    private HBoxContainer _tradePrompt = null!;
    private Label _tradePromptText = null!;
    private VBoxContainer _tradeWindow = null!;
    private ItemList _mine = null!;
    private ItemList _theirs = null!;
    private SpinBox _gold = null!;
    private Button _lock = null!;
    private Button _confirm = null!;

    public TradeQuestPanel()
    {
        CustomMinimumSize = new Vector2(240, 0);

        _questTitle = new Label { Text = Texts.Get("trade.quests_title") };
        AddChild(_questTitle);
        _quests = new ItemList { CustomMinimumSize = new Vector2(0, 150) };
        _quests.ItemActivated += index => Abandon(_quests.GetItemMetadata((int)index).AsInt32());
        AddChild(_quests);
        _dialogTitle = new Label { Visible = false, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_dialogTitle);
        _dialog = new ItemList { CustomMinimumSize = new Vector2(0, 80), Visible = false };
        _dialog.ItemActivated += index => DialogPick(_dialog.GetItemMetadata((int)index).AsInt32());
        AddChild(_dialog);

        AddChild(new HSeparator());
        _tradeTitle = new Label { Text = Texts.Get("trade.no_trade") };
        AddChild(_tradeTitle);
        var request = new HBoxContainer();
        AddChild(request);
        _tradeName = new LineEdit { PlaceholderText = Texts.Get("trade.name_hint"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _tradeName.TextSubmitted += _ => Request();
        request.AddChild(_tradeName);
        var requestButton = new Button { Text = Texts.Get("trade.request"), FocusMode = FocusModeEnum.None };
        requestButton.Pressed += Request;
        request.AddChild(requestButton);

        _tradePrompt = new HBoxContainer { Visible = false };
        AddChild(_tradePrompt);
        _tradePromptText = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _tradePrompt.AddChild(_tradePromptText);
        var accept = new Button { Text = Texts.Get("common.accept"), FocusMode = FocusModeEnum.None };
        accept.Pressed += () => Answer(true);
        _tradePrompt.AddChild(accept);
        var decline = new Button { Text = Texts.Get("common.decline"), FocusMode = FocusModeEnum.None };
        decline.Pressed += () => Answer(false);
        _tradePrompt.AddChild(decline);

        _tradeWindow = new VBoxContainer { Visible = false };
        AddChild(_tradeWindow);
        _tradeWindow.AddChild(new Label { Text = Texts.Get("trade.my_offer") });
        _mine = new ItemList { CustomMinimumSize = new Vector2(0, 70) };
        _mine.ItemActivated += index => RemoveOffer(_mine.GetItemMetadata((int)index).AsInt32());
        _tradeWindow.AddChild(_mine);
        var add = new HBoxContainer();
        _tradeWindow.AddChild(add);
        _gold = new SpinBox { MinValue = 0, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = Texts.Get("common.gold") };
        _gold.ValueChanged += _ => SendOffer();
        add.AddChild(_gold);
        var addItem = new Button { Text = Texts.Get("trade.add_picked"), FocusMode = FocusModeEnum.None };
        addItem.Pressed += AddSelectedItem;
        add.AddChild(addItem);
        _tradeWindow.AddChild(new Label { Text = Texts.Get("trade.their_offer") });
        _theirs = new ItemList { CustomMinimumSize = new Vector2(0, 70) };
        _tradeWindow.AddChild(_theirs);
        var buttons = new HBoxContainer();
        _tradeWindow.AddChild(buttons);
        _lock = new Button { Text = Texts.Get("trade.lock"), FocusMode = FocusModeEnum.None };
        _lock.Pressed += () => _c?.LockTrade();
        buttons.AddChild(_lock);
        _confirm = new Button { Text = Texts.Get("trade.confirm"), FocusMode = FocusModeEnum.None };
        _confirm.Pressed += () => _c?.ConfirmTrade();
        buttons.AddChild(_confirm);
        var cancel = new Button { Text = Texts.Get("trade.cancel"), FocusMode = FocusModeEnum.None };
        cancel.Pressed += () => _c?.CancelTrade();
        buttons.AddChild(cancel);
    }

    /// <param name="selectedBagItem">가방(Main)에서 고른 아이템 ID.</param>
    /// <param name="log">채팅 창에 한 줄.</param>
    public void Attach(WorldConnection c, Func<int?> selectedBagItem, Action<string> log)
    {
        _c = c;
        _selectedBagItem = selectedBagItem;
        _log = log;
        c.Quests.CatalogChanged += Refresh;
        c.Quests.Changed += Refresh;
        c.Quests.DialogOpened += _ => Refresh();
        c.Quests.QuestCompleted += q => log(Texts.Get("trade.quest_done", QuestName(q.QuestId), q.Exp, q.Gold, string.Concat(q.Items.Select(i => $", {WanderItems.Name(i.ItemId)} ×{i.Count}"))));
        c.Quests.Result += r =>
        {
            if (r.Code != WorldQuestResultCodes.Ok) log(Texts.Get("trade.quest_log", QuestReason(r.Code)));
            else if (r.Action == WorldQuestActions.Accept) log(Texts.Get("trade.quest_taken", QuestName(r.QuestId)));
        };
        c.Trade.Requested += t => { log(Texts.Get("trade.asked_log", t.FromName)); Refresh(); };
        c.Trade.Changed += Refresh;
        c.Trade.Result += r => { if (r.Code != WorldTradeResultCodes.Ok) log(Texts.Get("trade.trade_log", r.Name.Length > 0 ? r.Name + " — " : "", TradeReason(r.Code))); };
        c.Trade.Closed += t =>
        {
            _offerItems.Clear();
            _gold.SetValueNoSignal(0);
            log(Texts.Get("trade.trade_closed", CloseReason(t.Reason)));
            Refresh();
        };
        Refresh();
    }

    /// <summary>T: 가장 가까운 퀘스트 NPC (이 맵) 에게 말한다.</summary>
    public void TalkToNearest()
    {
        var c = _c;
        if (c?.Zone is null) return;
        var npc = c.Quests.Npcs.Where(n => WanderSession.IsHere(c, n.MapId))
            .OrderBy(n => (n.X - c.Movement.X) * (n.X - c.Movement.X) + (n.Z - c.Movement.Z) * (n.Z - c.Movement.Z))
            .Select(n => (QuestNpcInfo?)n).FirstOrDefault();
        if (npc is { } near) c.TalkToNpc(near.Id);
    }

    public void Refresh()
    {
        var c = _c;
        if (c is null) return;
        RefreshQuests(c);
        RefreshTrade(c);
    }

    private void RefreshQuests(WorldConnection c)
    {
        var quests = c.Quests;
        _questTitle.Text = Texts.Get("trade.quests_line", quests.Active.Count, quests.Completed.Count);
        _quests.Clear();
        foreach (var progress in quests.Active.Values.OrderBy(p => p.Id))
        {
            var quest = quests.Find(progress.Id);
            var goals = quest is null ? "" : string.Join(" · ", quest.Objectives.Select(o => $"{ObjectiveName(c, o)} {progress.Count(o.Index)}/{o.Count}"));
            var index = _quests.AddItem($"{(progress.IsReady ? "✔ " : "")}{quest?.Name ?? Texts.Get("trade.quest_unknown", progress.Id)} — {goals}");
            _quests.SetItemMetadata(index, progress.Id);
        }

        var dialog = quests.Dialog;
        _dialogTitle.Visible = _dialog.Visible = dialog is not null;
        if (dialog is null) return;
        _dialogTitle.Text = Texts.Get("trade.npc_line", quests.FindNpc(dialog.NpcId)?.Name ?? "NPC");
        _dialog.Clear();
        foreach (var id in dialog.TurnIns)
        {
            _dialog.SetItemMetadata(_dialog.AddItem(Texts.Get("trade.turn_in", QuestName(id))), -id);
        }

        foreach (var id in dialog.Offers.Where(id => !quests.Active.ContainsKey(id)))
        {
            var quest = quests.Find(id);
            _dialog.SetItemMetadata(_dialog.AddItem(Texts.Get("trade.take", QuestName(id), quest is null ? "" : Texts.Get("trade.reward_tag", quest.Info.Exp, quest.Info.Gold))), id);
        }

        if (_dialog.ItemCount == 0) _dialog.AddItem(Texts.Get("trade.nothing_to_say"));
    }

    private void DialogPick(int value)
    {
        if (_c is null || value == 0) return;
        if (value < 0) _c.TurnInQuest((ushort)-value);
        else _c.AcceptQuest((ushort)value);
        _c.Quests.CloseDialog();
        Refresh();
    }

    private void Abandon(int questId)
    {
        if (_c is not null && Input.IsKeyPressed(Key.Shift)) _c.AbandonQuest((ushort)questId);
    }

    private void RefreshTrade(WorldConnection c)
    {
        var trade = c.Trade;
        _tradePrompt.Visible = !trade.IsOpen && trade.Requests.Count > 0;
        if (_tradePrompt.Visible) _tradePromptText.Text = Texts.Get("trade.request_from", trade.Requests[^1].FromName);
        _tradeWindow.Visible = trade.Current is not null;
        if (trade.Current is not { } s)
        {
            _tradeTitle.Text = Texts.Get("trade.no_trade");
            return;
        }

        _tradeTitle.Text = Texts.Get("trade.trade_with", s.PartnerName, s.MyConfirmed ? Texts.Get("trade.confirmed_tag") : "");
        Fill(_mine, s.MyGold, s.MyItems, s.MyLocked, s.MyConfirmed, removable: true);
        Fill(_theirs, s.TheirGold, s.TheirItems, s.TheirLocked, s.TheirConfirmed, removable: false);
        _lock.Disabled = s.MyLocked;
        _confirm.Disabled = !trade.CanConfirm;
    }

    private static void Fill(ItemList list, uint gold, List<ItemStack> items, bool locked, bool confirmed, bool removable)
    {
        list.Clear();
        list.AddItem(Texts.Get("trade.offer_gold", gold, locked ? "  🔒" : "", confirmed ? "  ✔" : ""));
        list.SetItemMetadata(0, 0);
        foreach (var item in items)
        {
            var index = list.AddItem($"{WanderItems.Name(item.ItemId)} ×{item.Count}");
            list.SetItemMetadata(index, removable ? item.ItemId : 0);
        }
    }

    private void Request()
    {
        var name = _tradeName.Text.Trim();
        _tradeName.Clear();
        _tradeName.ReleaseFocus();
        if (name.Length > 0) _c?.RequestTrade(name);
    }

    private void Answer(bool accept)
    {
        var c = _c;
        if (c is null || c.Trade.Requests.Count == 0) return;
        c.RespondTrade(c.Trade.Requests[^1].TradeId, accept);
        Refresh();
    }

    private void AddSelectedItem()
    {
        if (_c is null || _selectedBagItem?.Invoke() is not { } itemId || !_c.Combat.Items.TryGetValue((ushort)itemId, out var owned)) return;
        var next = _offerItems.GetValueOrDefault((ushort)itemId) + 1;
        if (next > owned) return;
        _offerItems[(ushort)itemId] = next;
        SendOffer();
    }

    private void RemoveOffer(int itemId)
    {
        if (itemId == 0 || !_offerItems.Remove((ushort)itemId)) return;
        SendOffer();
    }

    private void SendOffer()
    {
        if (_c is { Trade.IsOpen: true } c) c.OfferTrade((uint)_gold.Value, _offerItems);
    }

    private string QuestName(ushort id) => _c?.Quests.Find(id)?.Name ?? Texts.Get("trade.quest_unknown", id);

    internal static string ObjectiveName(WorldConnection c, QuestObjectiveInfo o) => o.Kind switch
    {
        WorldQuestObjectiveKinds.Kill => Texts.Find($"monster.{o.Target}") ?? Texts.Get("monster.unknown", o.Target),
        WorldQuestObjectiveKinds.Collect => WanderItems.Name(o.Target),
        _ => Texts.Get("trade.talk_to", c.Quests.FindNpc(o.Target)?.Name ?? "NPC"),
    };

    internal static string QuestReason(byte code) => code switch
    {
        WorldQuestResultCodes.TooFar => Texts.Get("trade.npc_far"),
        WorldQuestResultCodes.UnknownNpc => Texts.Get("trade.npc_unknown"),
        WorldQuestResultCodes.LevelTooLow => Texts.Get("common.level_low"),
        WorldQuestResultCodes.Prerequisite => Texts.Get("trade.quest_first"),
        WorldQuestResultCodes.AlreadyActive => Texts.Get("trade.quest_active"),
        WorldQuestResultCodes.AlreadyCompleted => Texts.Get("trade.quest_finished"),
        WorldQuestResultCodes.NotActive => Texts.Get("trade.quest_not_active"),
        WorldQuestResultCodes.NotReady => Texts.Get("trade.quest_unmet"),
        WorldQuestResultCodes.LogFull => Texts.Get("trade.quest_full"),
        WorldQuestResultCodes.BagFull => Texts.Get("trade.bag_full"),
        WorldQuestResultCodes.Busy => Texts.Get("trade.turning_in"),
        _ => Texts.Get("common.code", code),
    };

    internal static string TradeReason(byte code) => code switch
    {
        WorldTradeResultCodes.NotFound => Texts.Get("trade.not_in_zone"),
        WorldTradeResultCodes.Self => Texts.Get("common.self"),
        WorldTradeResultCodes.PartnerBusy => Texts.Get("trade.partner_busy"),
        WorldTradeResultCodes.TooFar => Texts.Get("trade.too_far"),
        WorldTradeResultCodes.NoTrade => Texts.Get("trade.no_trade_now"),
        WorldTradeResultCodes.Locked => Texts.Get("trade.locked"),
        WorldTradeResultCodes.NotLocked => Texts.Get("trade.lock_first"),
        WorldTradeResultCodes.NotOwned => Texts.Get("trade.not_owned"),
        WorldTradeResultCodes.NotTradable => Texts.Get("common.not_tradable"),
        WorldTradeResultCodes.InvalidOffer => Texts.Get("trade.bad_offer"),
        WorldTradeResultCodes.AlreadyTrading => Texts.Get("trade.already_trading"),
        WorldTradeResultCodes.Settling => Texts.Get("trade.trading"),
        WorldTradeResultCodes.BagFull => Texts.Get("trade.bag_full"),
        _ => Texts.Get("common.code", code),
    };

    internal static string CloseReason(byte reason) => reason switch
    {
        WorldTradeCloseReasons.Completed => Texts.Get("trade.done"),
        WorldTradeCloseReasons.Cancelled => Texts.Get("trade.canceled"),
        WorldTradeCloseReasons.Declined => Texts.Get("trade.declined"),
        WorldTradeCloseReasons.Expired => Texts.Get("trade.timeout"),
        WorldTradeCloseReasons.TooFar => Texts.Get("trade.closed_far"),
        WorldTradeCloseReasons.Left => Texts.Get("trade.closed_left"),
        WorldTradeCloseReasons.BagFull => Texts.Get("trade.failed_bag"),
        WorldTradeCloseReasons.NotOwned => Texts.Get("trade.failed_spent"),
        _ => Texts.Get("trade.failed"),
    };
}
