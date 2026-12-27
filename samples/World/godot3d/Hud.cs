using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// 화면 UI: 아래 가운데 HP 구슬 · 스킬 · 경험치, 왼쪽 아래 채팅, 위 가운데 타깃, 오른쪽 위 지도 · 퀘스트 추적, 오른쪽 아래 메뉴,
/// 그리고 여닫는 창 (가방 · 파티 · 퀘스트/거래 · 길드/창고 · 우편/경매 — 뒤의 셋은 2D 클라이언트의 패널을 창에 담았다).
/// </summary>
public partial class Hud : Control
{
    private readonly Main _main;
    private readonly TradeQuestPanel _tradeQuest = new();
    private readonly GuildStoragePanel _guildStorage = new();
    private readonly MarketPanel _market = new();

    private Control _game = null!;
    private Control _lobby = null!;
    private Label _lobbyStatus = null!;
    private ItemList _characters = null!;
    private LineEdit _newName = null!;
    private Button _enter = null!;
    private Orb _hp = null!;
    private SkillSlot[] _skills = null!;
    private ProgressBar _exp = null!;
    private Label _level = null!;
    private Control _target = null!;
    private Label _targetName = null!;
    private ProgressBar _targetHp = null!;
    private RichTextLabel _log = null!;
    private LineEdit _chat = null!;
    private MiniMap _mini = null!;
    private Label _place = null!;
    private Label _tracker = null!;
    private Label _title = null!;
    private Label _notice = null!;
    private double _noticeLeft;
    private Control _death = null!;
    private Button _respawn = null!;
    private PanelContainer _bagWindow = null!;
    private GridContainer _bag = null!;
    private Label _bagInfo = null!;
    private int _picked;
    private PanelContainer _partyWindow = null!;
    private Label _partyTitle = null!;
    private ItemList _party = null!;
    private LineEdit _partyName = null!;
    private PanelContainer _invite = null!;
    private Label _inviteText = null!;
    private PanelContainer _questWindow = null!;
    private PanelContainer _guildWindow = null!;
    private PanelContainer _marketWindow = null!;

    public Hud(Main main)
    {
        _main = main;
        Theme = WanderTheme.Create();
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
        BuildGame();
        BuildLobby();
    }

    public bool IsTyping => GetViewport()?.GuiGetFocusOwner() is LineEdit;

    public int? PickedItem => _picked == 0 ? null : _picked;

    public bool IsGameVisible => _game.Visible;

    // ── 만들기 ──────────────────────────────────────────────────────

    private static T Place<T>(Control parent, T child, LayoutPreset preset, Vector2 offset, Vector2 size) where T : Control
    {
        parent.AddChild(child);
        child.CustomMinimumSize = size;
        child.SetAnchorsAndOffsetsPreset(preset, LayoutPresetMode.Minsize);
        child.OffsetLeft += offset.X;
        child.OffsetRight += offset.X;
        child.OffsetTop += offset.Y;
        child.OffsetBottom += offset.Y;
        // 내용이 늘면 화면 안쪽으로 자란다
        child.GrowHorizontal = child.AnchorLeft >= 1 ? GrowDirection.Begin : child.AnchorLeft >= 0.5f ? GrowDirection.Both : GrowDirection.End;
        child.GrowVertical = child.AnchorTop >= 1 ? GrowDirection.Begin : child.AnchorTop >= 0.5f ? GrowDirection.Both : GrowDirection.End;
        return child;
    }

    private static Label Shadowed(int size, Color color, HorizontalAlignment align = HorizontalAlignment.Center)
    {
        var label = new Label { HorizontalAlignment = align, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
        label.AddThemeConstantOverride("outline_size", 5);
        return label;
    }

    private static Button MakeButton(string text, Action pressed)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
        button.Pressed += pressed;
        return button;
    }

    private static ProgressBar Bar(Color color, float height)
    {
        var bar = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, height), MouseFilter = MouseFilterEnum.Ignore, Step = 0.001 };
        bar.AddThemeStyleboxOverride("background", WanderTheme.Box(new Color(0.03f, 0.025f, 0.02f, 0.9f), new Color("5c4930"), 1, 2));
        bar.AddThemeStyleboxOverride("fill", WanderTheme.Box(color, new Color("5c4930"), 1, 2));
        return bar;
    }

    /// <summary>제목 · 닫기가 있는 창. 제목 줄을 끌면 옮긴다.</summary>
    private PanelContainer Window(string title, Control content, LayoutPreset preset, Vector2 offset, float width, Action? close = null)
    {
        var window = new PanelContainer { Visible = false };
        var box = new VBoxContainer();
        window.AddChild(box);
        var head = new HBoxContainer { MouseFilter = MouseFilterEnum.Stop, MouseDefaultCursorShape = CursorShape.Move };
        var label = new Label { Text = title, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeColorOverride("font_color", WanderTheme.Gold);
        label.AddThemeFontSizeOverride("font_size", 17);
        head.AddChild(label);
        head.AddChild(MakeButton("✕", close ?? (() => window.Visible = false)));
        head.GuiInput += e =>
        {
            if (e is InputEventMouseMotion { ButtonMask: MouseButtonMask.Left } drag) window.Position += drag.Relative;
            if (e is InputEventMouseButton { Pressed: true }) window.MoveToFront();
        };
        box.AddChild(head);
        box.AddChild(new HSeparator());
        box.AddChild(content);
        return Place(_game, window, preset, offset, new Vector2(width, 0));
    }

    private void BuildGame()
    {
        _game = new Control { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
        _game.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_game);

        // 아래 가운데
        _exp = Place(_game, Bar(new Color("c9a13b"), 9), LayoutPreset.CenterBottom, new Vector2(66, -12), new Vector2(270, 9));
        _hp = Place(_game, new Orb(new Color("b3161b")), LayoutPreset.CenterBottom, new Vector2(-150, -10), new Vector2(132, 132));
        var slots = Place(_game, new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center }, LayoutPreset.CenterBottom, new Vector2(66, -30), new Vector2(200, 58));
        _skills = WanderSkills.All.Select(skill =>
        {
            var slot = new SkillSlot(skill);
            slot.Pressed += () => _main.Controls.Cast(skill);
            slots.AddChild(slot);
            return slot;
        }).ToArray();
        _level = Place(_game, Shadowed(15, WanderTheme.Gold), LayoutPreset.CenterBottom, new Vector2(66, -94), new Vector2(270, 20));

        // 타깃
        var target = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _targetName = Shadowed(17, new Color("ffb0a0"));
        _targetHp = Bar(new Color("b3261e"), 14);
        target.AddChild(_targetName);
        target.AddChild(_targetHp);
        _target = Place(_game, target, LayoutPreset.CenterTop, new Vector2(0, 14), new Vector2(330, 0));

        // 지도 · 추적
        _mini = Place(_game, new MiniMap(), LayoutPreset.TopRight, new Vector2(-14, 38), new Vector2(190, 190));
        _place = Place(_game, Shadowed(14, WanderTheme.Gold, HorizontalAlignment.Right), LayoutPreset.TopRight, new Vector2(-14, 12), new Vector2(400, 20));
        _tracker = Place(_game, Shadowed(14, new Color("e6dcc8"), HorizontalAlignment.Right), LayoutPreset.TopRight, new Vector2(-14, 236), new Vector2(330, 0));

        // 채팅
        var chat = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        _log = new RichTextLabel { ScrollFollowing = true, BbcodeEnabled = false, CustomMinimumSize = new Vector2(380, 150), MouseFilter = MouseFilterEnum.Ignore };
        _log.GetVScrollBar().Modulate = Colors.Transparent;
        _log.AddThemeConstantOverride("outline_size", 4);
        _log.AddThemeColorOverride("font_outline_color", new Color(0, 0, 0, 0.8f));
        chat.AddChild(_log);
        _chat = new LineEdit { PlaceholderText = "Enter 채팅 (/z 존, /w 이름 귓속말, /p 파티, /g 길드)" };
        _chat.TextSubmitted += SendChat;
        chat.AddChild(_chat);
        Place(_game, chat, LayoutPreset.BottomLeft, new Vector2(14, -14), new Vector2(380, 0));

        // 메뉴
        var menu = new HBoxContainer();
        foreach (var (text, action) in new (string, Action)[]
                 {
                     ("가방 I", ToggleBag), ("퀘스트 Q", ToggleQuest), ("파티 P", ToggleParty), ("길드 G", ToggleGuild), ("우편 M", ToggleMail), ("경매 N", ToggleAuction),
                 }) menu.AddChild(MakeButton(text, action));
        Place(_game, menu, LayoutPreset.BottomRight, new Vector2(-14, -14), Vector2.Zero);

        // 창
        _bag = new GridContainer { Columns = 5 };
        for (var i = 0; i < 20; i++)
        {
            var slot = new BagSlot();
            slot.Picked += id => { _picked = _picked == id ? 0 : id; RefreshBag(); };
            slot.Used += _main.Controls.ToggleEquip;
            _bag.AddChild(slot);
        }

        var bag = new VBoxContainer();
        _bagInfo = new Label();
        bag.AddChild(_bagInfo);
        bag.AddChild(_bag);
        var hint = new Label { Text = "한 번: 고르기 (거래 · 창고 · 우편 · 경매에 쓴다)\n두 번: 끼기 · 빼기" };
        hint.AddThemeFontSizeOverride("font_size", 12);
        hint.AddThemeColorOverride("font_color", new Color("a09078"));
        bag.AddChild(hint);
        _bagWindow = Window("가방", bag, LayoutPreset.BottomRight, new Vector2(-14, -62), 320);

        var party = new VBoxContainer();
        _partyTitle = new Label();
        party.AddChild(_partyTitle);
        _party = new ItemList { CustomMinimumSize = new Vector2(0, 130) };
        _party.ItemActivated += index => PromoteOrKick(_party.GetItemMetadata((int)index).AsString());
        party.AddChild(_party);
        var row = new HBoxContainer();
        _partyName = new LineEdit { PlaceholderText = "초대할 이름", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _partyName.TextSubmitted += _ => InviteToParty();
        row.AddChild(_partyName);
        row.AddChild(MakeButton("초대", InviteToParty));
        row.AddChild(MakeButton("떠나기", () => _main.Connection?.LeaveParty()));
        party.AddChild(row);
        var partyHint = new Label { Text = "파티장: 두 번 눌러 파티장 넘기기 · Shift + 두 번 눌러 내보내기" };
        partyHint.AddThemeFontSizeOverride("font_size", 12);
        party.AddChild(partyHint);
        _partyWindow = Window("파티", party, LayoutPreset.TopLeft, new Vector2(14, 14), 360);
        _questWindow = Window("퀘스트 · 거래", _tradeQuest, LayoutPreset.CenterLeft, new Vector2(14, -70), 380);
        _guildWindow = Window("길드 · 창고", _guildStorage, LayoutPreset.CenterLeft, new Vector2(410, -70), 380);
        _marketWindow = Window("우편 · 경매장", _market, LayoutPreset.CenterLeft, new Vector2(410, -70), 480, () => _market.Visible = false);

        var invite = new HBoxContainer();
        _inviteText = new Label();
        invite.AddChild(_inviteText);
        invite.AddChild(MakeButton("수락", () => AnswerInvite(true)));
        invite.AddChild(MakeButton("거절", () => AnswerInvite(false)));
        _invite = new PanelContainer { Visible = false };
        _invite.AddChild(invite);
        Place(_game, _invite, LayoutPreset.CenterTop, new Vector2(0, 90), Vector2.Zero);

        // 알림 · 맵 이름 · 쓰러짐
        _notice = Place(_game, Shadowed(18, new Color("ffd8a0")), LayoutPreset.CenterTop, new Vector2(0, 150), new Vector2(700, 0));
        _title = Place(_game, Shadowed(46, WanderTheme.Gold), LayoutPreset.CenterTop, new Vector2(0, 190), new Vector2(700, 0));
        var death = new VBoxContainer { Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        var fell = Shadowed(44, new Color("d8453a"));
        fell.Text = "쓰러졌습니다";
        death.AddChild(fell);
        _respawn = MakeButton("부활 (R)", () => _main.Connection?.Respawn());
        _respawn.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        death.AddChild(_respawn);
        _death = Place(_game, death, LayoutPreset.Center, new Vector2(0, -60), new Vector2(400, 0));
    }

    private void BuildLobby()
    {
        var panel = new PanelContainer();
        var box = new VBoxContainer();
        panel.AddChild(box);
        var title = Shadowed(38, WanderTheme.Gold);
        title.Text = "NEO WANDER";
        box.AddChild(title);
        _lobbyStatus = new Label { Text = "서버에 로그인하는 중…", AutowrapMode = TextServer.AutowrapMode.WordSmart, HorizontalAlignment = HorizontalAlignment.Center };
        box.AddChild(_lobbyStatus);
        box.AddChild(new HSeparator());
        _characters = new ItemList { CustomMinimumSize = new Vector2(0, 170) };
        _characters.ItemActivated += _ => EnterSelected();
        box.AddChild(_characters);
        _enter = MakeButton("들어가기", EnterSelected);
        _enter.CustomMinimumSize = new Vector2(0, 42);
        box.AddChild(_enter);
        var row = new HBoxContainer();
        _newName = new LineEdit { PlaceholderText = "새 캐릭터 이름 (2~16자)", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _newName.TextSubmitted += _ => _main.CreateCharacter(_newName.Text.Trim());
        row.AddChild(_newName);
        row.AddChild(MakeButton("만들기", () => _main.CreateCharacter(_newName.Text.Trim())));
        box.AddChild(row);
        _lobby = Place(this, panel, LayoutPreset.Center, Vector2.Zero, new Vector2(430, 0));
    }

    // ── 로비 ────────────────────────────────────────────────────────

    public void LobbyStatus(string text) => _lobbyStatus.Text = text;

    public void ShowCharacters(IReadOnlyList<WorldCharacterDto> characters)
    {
        _characters.Clear();
        foreach (var character in characters) _characters.SetItemMetadata(_characters.AddItem(character.ToString()), character.Id);
        if (_characters.ItemCount > 0) _characters.Select(0);
        _newName.Clear();
    }

    private void EnterSelected()
    {
        if (_characters.GetSelectedItems() is not { Length: > 0 } picked) return;
        _enter.Disabled = true;
        _main.EnterCharacter(_characters.GetItemMetadata(picked[0]).AsString());
    }

    public void ShowLobby(string status)
    {
        _enter.Disabled = false;
        _lobby.Visible = true;
        _game.Visible = false;
        LobbyStatus(status);
    }

    // ── 게임 ────────────────────────────────────────────────────────

    public void Attach(WorldConnection c)
    {
        _lobby.Visible = false;
        _game.Visible = true;
        GetViewport().GuiReleaseFocus();
        _mini.Connection = c;
        c.ChatRejected += r => Log($"(보내지 못함: {WanderText.RejectReason(r.Code)})");
        c.Combat.InventoryChanged += RefreshBag;
        c.Combat.StatsChanged += RefreshBag;
        c.Party.Changed += RefreshParty;
        c.Party.VitalsChanged += RefreshParty;
        c.Party.Invited += _ => RefreshParty();
        c.Party.Result += r =>
        {
            if (r.Code == WorldPartyResultCodes.Ok && r.Action == WorldPartyActions.Invite) Log($"({r.Name} 에게 초대를 보냈습니다)");
            else if (r.Code == WorldPartyResultCodes.Ok && r.Action == WorldPartyActions.Kick) Log("(파티에서 내보내졌습니다)");
            else if (r.Code != WorldPartyResultCodes.Ok) Notice($"파티: {(r.Name.Length > 0 ? r.Name + " — " : "")}{WanderText.PartyReason(r.Code)}");
        };
        c.Quests.DialogOpened += _ => _questWindow.Visible = true;
        c.Trade.Requested += _ => _questWindow.Visible = true;
        c.Trade.Changed += () => { if (c.Trade.IsOpen) _questWindow.Visible = _bagWindow.Visible = true; };
        c.Storage.Changed += () => { if (c.Storage.IsOpen) _guildWindow.Visible = true; };
        c.Guild.Invited += _ => _guildWindow.Visible = true;
        _tradeQuest.Attach(c, () => PickedItem, Log);
        _guildStorage.Attach(c, () => PickedItem, Log);
        _market.Attach(c, () => PickedItem, Log);
        RefreshBag();
        RefreshParty();
    }

    public void Log(string line) => _log.AddText(line + "\n");

    public void Notice(string text)
    {
        _notice.Text = text;
        _noticeLeft = 2.5;
    }

    public void ShowMap(WanderMap map)
    {
        _mini.Map = map;
        _title.Text = map.Name;
        _title.Modulate = Colors.White;
        var tween = _title.CreateTween();
        tween.TweenInterval(1.6);
        tween.TweenProperty(_title, "modulate:a", 0f, 1.2);
    }

    public void Update(WorldConnection c, double delta)
    {
        var combat = c.Combat;
        _hp.Value = combat.Hp / (float)Math.Max(1, combat.MaxHp);
        _hp.Text.Text = $"{combat.Hp}\n/ {combat.MaxHp}";
        _exp.MaxValue = Math.Max(1, combat.ExpToNext);
        _exp.Value = combat.Exp;
        _level.Text = $"레벨 {combat.Level}  ·  공격 {combat.Attack}  ·  방어 {combat.Defense}";
        for (var i = 0; i < _skills.Length; i++) _skills[i].Update(combat.CooldownOf(WanderSkills.All[i].Id), combat.IsDead);

        _target.Visible = combat.TargetId != 0;
        if (_target.Visible)
        {
            _targetName.Text = c.Entities.TryGet(combat.TargetId, out var e) && e.Name.Length > 0 ? e.Name : combat.TargetKind == WorldEntityKinds.Monster ? "몬스터" : "플레이어";
            _targetHp.MaxValue = Math.Max(1, combat.TargetMaxHp);
            _targetHp.Value = combat.TargetHp;
        }

        _place.Text = $"{_main.Map?.Name} · 채널 {c.Zone!.Channel} · {c.RoundTripMilliseconds:0}ms";
        _tracker.Text = Tracker(c);
        _mini.QueueRedraw();
        _marketWindow.Visible = _market.Visible;
        _death.Visible = combat.IsDead;
        if (combat.IsDead)
        {
            var left = combat.RespawnIn.TotalSeconds;
            _respawn.Disabled = left > 0;
            _respawn.Text = left > 0 ? $"부활까지 {left:0}초" : "부활 (R)";
        }

        _noticeLeft -= delta;
        _notice.Visible = _noticeLeft > 0;
    }

    private static string Tracker(WorldConnection c)
    {
        var lines = new List<string>();
        foreach (var progress in c.Quests.Active.Values.OrderBy(p => p.Id))
        {
            var quest = c.Quests.Find(progress.Id);
            if (quest is null) continue;
            lines.Add(progress.IsReady ? $"✔ {quest.Name} — {c.Quests.FindNpc(quest.Info.TurnIn)?.Name} 에게" : quest.Name);
            if (!progress.IsReady) lines.AddRange(quest.Objectives.Select(o => $"{TradeQuestPanel.ObjectiveName(c, o)}  {progress.Count(o.Index)}/{o.Count}"));
        }

        return string.Join("\n", lines);
    }

    // ── 창 ──────────────────────────────────────────────────────────

    public void ToggleBag() => _bagWindow.Visible = !_bagWindow.Visible;

    public void ToggleQuest() => _questWindow.Visible = !_questWindow.Visible;

    public void ToggleParty() => _partyWindow.Visible = !_partyWindow.Visible;

    public void ToggleGuild() => _guildWindow.Visible = !_guildWindow.Visible;

    public void ToggleMail()
    {
        _guildWindow.Visible = false; // 같은 자리에 뜬다
        _market.ToggleMail();
    }

    public void ToggleAuction()
    {
        _guildWindow.Visible = false;
        _market.ToggleAuction();
    }

    /// <summary>NPC 옆에 닿았다: 말하기 · 창고 · 우편 · 경매 창을 연다.</summary>
    public void OpenNpc(WorldConnection c, NpcSpot npc)
    {
        switch (npc.Role)
        {
            case NpcRole.Quest:
                c.TalkToNpc(npc.Id);
                break;
            case NpcRole.Storage:
                _market.Visible = false;
                _bagWindow.Visible = true;
                c.OpenStorage(npc.Id);
                break;
            case NpcRole.Mail:
                _market.Visible = false;
                ToggleMail();
                break;
            case NpcRole.Auction:
                _market.Visible = false;
                _bagWindow.Visible = true;
                ToggleAuction();
                break;
        }
    }

    /// <summary>열린 창을 모두 닫는다. 닫은 것이 있으면 true.</summary>
    public bool CloseWindows()
    {
        PanelContainer[] windows = [_bagWindow, _partyWindow, _questWindow, _guildWindow];
        var any = windows.Any(w => w.Visible) || _market.Visible;
        foreach (var window in windows) window.Visible = false;
        _market.Visible = false;
        return any;
    }

    /// <summary>열려 있는 창의 수 (검증용).</summary>
    public int OpenWindows => new[] { _bagWindow, _partyWindow, _questWindow, _guildWindow }.Count(w => w.Visible) + (_market.Visible ? 1 : 0);

    public void FocusChat() => _chat.GrabFocus();

    private void SendChat(string line)
    {
        _chat.Clear();
        _chat.ReleaseFocus();
        if (_main.Connection is { } c) WanderText.SendChat(c, line);
    }

    private void RefreshBag()
    {
        var c = _main.Connection;
        if (c is null) return;
        var items = c.Combat.Items.OrderBy(i => i.Key).ToArray();
        if (!c.Combat.Items.ContainsKey((ushort)_picked)) _picked = 0;
        for (var i = 0; i < _bag.GetChildCount(); i++)
        {
            var slot = (BagSlot)_bag.GetChild(i);
            if (i >= items.Length) slot.Set(0, 0, false, false);
            else slot.Set(items[i].Key, items[i].Value, c.Combat.Equipped.Values.Contains(items[i].Key), items[i].Key == _picked);
        }

        _bagInfo.Text = $"골드 {c.Combat.Gold}{(_picked == 0 ? "" : $"  ·  고른 것: {WanderItems.Name(_picked)}")}";
    }

    private void InviteToParty()
    {
        var name = _partyName.Text.Trim();
        _partyName.Clear();
        _partyName.ReleaseFocus();
        if (name.Length > 0) _main.Connection?.InviteToParty(name);
    }

    private void AnswerInvite(bool accept)
    {
        var c = _main.Connection;
        if (c is null || c.Party.Invites.Count == 0) return;
        c.RespondPartyInvite(c.Party.Invites[^1].FromId, accept);
        RefreshParty();
    }

    private void PromoteOrKick(string id)
    {
        var c = _main.Connection;
        if (c is null || !c.Party.IsLeader(c.CharacterId) || id == c.CharacterId) return;
        if (Input.IsKeyPressed(Key.Shift)) c.KickFromParty(id);
        else c.PromoteToLeader(id);
    }

    private void RefreshParty()
    {
        var c = _main.Connection;
        if (c is null) return;
        var party = c.Party;
        _partyTitle.Text = party.InParty ? $"파티 {party.Members.Count}명 · 분배 {(party.LootRule == WorldPartyLootRules.RoundRobin ? "차례" : "자유")}" : "파티 없음 — 이름으로 초대하세요";
        _party.Clear();
        foreach (var member in party.Members)
        {
            var where = member.Id == c.CharacterId ? "나"
                : party.TryGetVitals(member.Id, out var v) ? $"{(v.Dead ? "쓰러짐" : $"HP {v.HpPct}%")} · {WanderMaps.Of(v.MapId, 1, 1).Name} · Lv {v.Level}"
                : "…";
            _party.SetItemMetadata(_party.AddItem($"{(party.IsLeader(member.Id) ? "★ " : "")}{member.Name} — {where}"), member.Id);
        }

        _invite.Visible = party.Invites.Count > 0;
        if (_invite.Visible) _inviteText.Text = $"{party.Invites[^1].FromName} 이(가) 파티에 초대했습니다";
    }
}
