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

        _questTitle = new Label { Text = "퀘스트 (T: NPC 와 말하기)" };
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
        _tradeTitle = new Label { Text = "거래 없음" };
        AddChild(_tradeTitle);
        var request = new HBoxContainer();
        AddChild(request);
        _tradeName = new LineEdit { PlaceholderText = "거래할 이름", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _tradeName.TextSubmitted += _ => Request();
        request.AddChild(_tradeName);
        var requestButton = new Button { Text = "신청", FocusMode = FocusModeEnum.None };
        requestButton.Pressed += Request;
        request.AddChild(requestButton);

        _tradePrompt = new HBoxContainer { Visible = false };
        AddChild(_tradePrompt);
        _tradePromptText = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _tradePrompt.AddChild(_tradePromptText);
        var accept = new Button { Text = "수락", FocusMode = FocusModeEnum.None };
        accept.Pressed += () => Answer(true);
        _tradePrompt.AddChild(accept);
        var decline = new Button { Text = "거절", FocusMode = FocusModeEnum.None };
        decline.Pressed += () => Answer(false);
        _tradePrompt.AddChild(decline);

        _tradeWindow = new VBoxContainer { Visible = false };
        AddChild(_tradeWindow);
        _tradeWindow.AddChild(new Label { Text = "내 제안 (두 번 누르면 뺀다)" });
        _mine = new ItemList { CustomMinimumSize = new Vector2(0, 70) };
        _mine.ItemActivated += index => RemoveOffer(_mine.GetItemMetadata((int)index).AsInt32());
        _tradeWindow.AddChild(_mine);
        var add = new HBoxContainer();
        _tradeWindow.AddChild(add);
        _gold = new SpinBox { MinValue = 0, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = "골드" };
        _gold.ValueChanged += _ => SendOffer();
        add.AddChild(_gold);
        var addItem = new Button { Text = "+ 가방에서 고른 것", FocusMode = FocusModeEnum.None };
        addItem.Pressed += AddSelectedItem;
        add.AddChild(addItem);
        _tradeWindow.AddChild(new Label { Text = "상대 제안" });
        _theirs = new ItemList { CustomMinimumSize = new Vector2(0, 70) };
        _tradeWindow.AddChild(_theirs);
        var buttons = new HBoxContainer();
        _tradeWindow.AddChild(buttons);
        _lock = new Button { Text = "잠금", FocusMode = FocusModeEnum.None };
        _lock.Pressed += () => _c?.LockTrade();
        buttons.AddChild(_lock);
        _confirm = new Button { Text = "확정", FocusMode = FocusModeEnum.None };
        _confirm.Pressed += () => _c?.ConfirmTrade();
        buttons.AddChild(_confirm);
        var cancel = new Button { Text = "취소", FocusMode = FocusModeEnum.None };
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
        c.Quests.QuestCompleted += q => log($"(퀘스트 완료: {QuestName(q.QuestId)} — 경험치 {q.Exp} · 골드 {q.Gold}{string.Concat(q.Items.Select(i => $", {WanderItems.Name(i.ItemId)} ×{i.Count}"))})");
        c.Quests.Result += r =>
        {
            if (r.Code != WorldQuestResultCodes.Ok) log($"(퀘스트: {QuestReason(r.Code)})");
            else if (r.Action == WorldQuestActions.Accept) log($"(퀘스트를 받았습니다: {QuestName(r.QuestId)})");
        };
        c.Trade.Requested += t => { log($"({t.FromName} 이(가) 거래를 신청했습니다)"); Refresh(); };
        c.Trade.Changed += Refresh;
        c.Trade.Result += r => { if (r.Code != WorldTradeResultCodes.Ok) log($"(거래: {(r.Name.Length > 0 ? r.Name + " — " : "")}{TradeReason(r.Code)})"); };
        c.Trade.Closed += t =>
        {
            _offerItems.Clear();
            _gold.SetValueNoSignal(0);
            log($"(거래 {CloseReason(t.Reason)})");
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
        _questTitle.Text = $"퀘스트 {quests.Active.Count}개 · 끝냄 {quests.Completed.Count} (T: NPC)";
        _quests.Clear();
        foreach (var progress in quests.Active.Values.OrderBy(p => p.Id))
        {
            var quest = quests.Find(progress.Id);
            var goals = quest is null ? "" : string.Join(" · ", quest.Objectives.Select(o => $"{ObjectiveName(c, o)} {progress.Count(o.Index)}/{o.Count}"));
            var index = _quests.AddItem($"{(progress.IsReady ? "✔ " : "")}{quest?.Name ?? $"퀘스트 {progress.Id}"} — {goals}");
            _quests.SetItemMetadata(index, progress.Id);
        }

        var dialog = quests.Dialog;
        _dialogTitle.Visible = _dialog.Visible = dialog is not null;
        if (dialog is null) return;
        _dialogTitle.Text = $"{quests.FindNpc(dialog.NpcId)?.Name ?? "NPC"} — 두 번 눌러 받기 · 반납";
        _dialog.Clear();
        foreach (var id in dialog.TurnIns)
        {
            _dialog.SetItemMetadata(_dialog.AddItem($"반납: {QuestName(id)}"), -id);
        }

        foreach (var id in dialog.Offers.Where(id => !quests.Active.ContainsKey(id)))
        {
            var quest = quests.Find(id);
            _dialog.SetItemMetadata(_dialog.AddItem($"받기: {QuestName(id)}{(quest is null ? "" : $" (경험치 {quest.Info.Exp} · 골드 {quest.Info.Gold})")}"), id);
        }

        if (_dialog.ItemCount == 0) _dialog.AddItem("(할 이야기가 없다)");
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
        if (_tradePrompt.Visible) _tradePromptText.Text = $"{trade.Requests[^1].FromName} 의 거래 신청";
        _tradeWindow.Visible = trade.Current is not null;
        if (trade.Current is not { } s)
        {
            _tradeTitle.Text = "거래 없음";
            return;
        }

        _tradeTitle.Text = $"{s.PartnerName} 와(과) 거래{(s.MyConfirmed ? " — 확정함, 상대를 기다림" : "")}";
        Fill(_mine, s.MyGold, s.MyItems, s.MyLocked, s.MyConfirmed, removable: true);
        Fill(_theirs, s.TheirGold, s.TheirItems, s.TheirLocked, s.TheirConfirmed, removable: false);
        _lock.Disabled = s.MyLocked;
        _confirm.Disabled = !trade.CanConfirm;
    }

    private static void Fill(ItemList list, uint gold, List<ItemStack> items, bool locked, bool confirmed, bool removable)
    {
        list.Clear();
        list.AddItem($"골드 {gold}{(locked ? "  🔒" : "")}{(confirmed ? "  ✔" : "")}");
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

    private string QuestName(ushort id) => _c?.Quests.Find(id)?.Name ?? $"퀘스트 {id}";

    internal static string ObjectiveName(WorldConnection c, QuestObjectiveInfo o) => o.Kind switch
    {
        WorldQuestObjectiveKinds.Kill => o.Target switch { 1 => "슬라임", 2 => "늑대", _ => $"몬스터 {o.Target}" },
        WorldQuestObjectiveKinds.Collect => WanderItems.Name(o.Target),
        _ => (c.Quests.FindNpc(o.Target)?.Name ?? "NPC") + " 와 말하기",
    };

    internal static string QuestReason(byte code) => code switch
    {
        WorldQuestResultCodes.TooFar => "NPC 가 너무 멂",
        WorldQuestResultCodes.UnknownNpc => "모르는 NPC",
        WorldQuestResultCodes.LevelTooLow => "레벨이 모자람",
        WorldQuestResultCodes.Prerequisite => "먼저 끝낼 퀘스트가 있음",
        WorldQuestResultCodes.AlreadyActive => "이미 진행 중",
        WorldQuestResultCodes.AlreadyCompleted => "이미 끝냄",
        WorldQuestResultCodes.NotActive => "진행 중이 아님",
        WorldQuestResultCodes.NotReady => "아직 목표를 다 채우지 않음",
        WorldQuestResultCodes.LogFull => "퀘스트 목록이 가득 참",
        WorldQuestResultCodes.BagFull => "가방이 가득 참",
        WorldQuestResultCodes.Busy => "반납하는 중",
        _ => $"코드 {code}",
    };

    internal static string TradeReason(byte code) => code switch
    {
        WorldTradeResultCodes.NotFound => "그 이름은 이 존에 없음",
        WorldTradeResultCodes.Self => "자기 자신",
        WorldTradeResultCodes.PartnerBusy => "상대가 다른 거래 중",
        WorldTradeResultCodes.TooFar => "너무 멂 (8m 안)",
        WorldTradeResultCodes.NoTrade => "거래가 없음",
        WorldTradeResultCodes.Locked => "잠근 뒤에는 바꿀 수 없음",
        WorldTradeResultCodes.NotLocked => "둘 다 잠가야 확정",
        WorldTradeResultCodes.NotOwned => "갖고 있지 않음",
        WorldTradeResultCodes.NotTradable => "거래할 수 없는 아이템",
        WorldTradeResultCodes.InvalidOffer => "잘못된 제안 (둘 다 비었거나 너무 많음)",
        WorldTradeResultCodes.AlreadyTrading => "이미 거래 중",
        WorldTradeResultCodes.Settling => "주고받는 중",
        WorldTradeResultCodes.BagFull => "가방이 가득 참",
        _ => $"코드 {code}",
    };

    internal static string CloseReason(byte reason) => reason switch
    {
        WorldTradeCloseReasons.Completed => "완료",
        WorldTradeCloseReasons.Cancelled => "취소됨",
        WorldTradeCloseReasons.Declined => "거절됨",
        WorldTradeCloseReasons.Expired => "시간 초과",
        WorldTradeCloseReasons.TooFar => "끝 — 너무 멀어짐",
        WorldTradeCloseReasons.Left => "끝 — 상대가 떠남",
        WorldTradeCloseReasons.BagFull => "실패 — 가방 가득",
        WorldTradeCloseReasons.NotOwned => "실패 — 그 사이 써 버림",
        _ => "실패",
    };
}
