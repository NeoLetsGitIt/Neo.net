using System;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoWander;

/// <summary>
/// Neo Wander 화면: 게스트 로그인 → 캐릭터 고르기 · 만들기 → 입장. 방향키(WASD)로 걸어 다니고, 노란 점(골드)을 밟으면 줍는다.
/// 사냥: 빨간 점(몬스터)을 클릭하거나 Tab(가까운 몬스터)으로 타깃 → 1 공격 · 2 강타. 죽으면 R 로 부활. 가방(I)에서 아이템을 두 번 누르면 낀다 · 뺀다.
/// 채팅: 입력 칸에 그냥 쓰면 주변(시야 반경), <c>/z 내용</c> 은 존 전체, <c>/w 이름 내용</c> 은 귓속말(다른 존 서버에 있어도), <c>/p 내용</c> 은 파티.
/// 퀘스트 · 거래(오른쪽 끝, M8): 보라 네모가 퀘스트 NPC — 가까이 가서 T 로 말하면 받기 · 반납, 추적기에 목표별 진행. 이름으로 거래 신청 → 제안(골드 · 가방에서 고른 아이템) · 잠금 · 확정.
/// 길드 · 계정 창고(맨 오른쪽, M9): 이름으로 길드 만들기(골드) · 초대 · 등급 · 금고, 길드원 접속 상태(다른 존 서버도), <c>/g 내용</c> 은 길드 채팅. 청록 네모가 창고지기 — 가까이 가서 B 로 열면 내 캐릭터 모두가 함께 쓰는 창고.
/// 우편 · 경매장(M10): 하늘색 네모가 우편함(M), 금색 네모가 경매인(N) — 가까이 가서 연다. 경매의 물건 · 대금 · 환불은 우편으로 온다.
/// 파티(오른쪽 아래): 이름으로 초대 · 받은 초대 수락 · 거절 · 떠나기, 파티원 HP · 어느 맵에 있는지. 숲 서쪽 남쪽의 동굴 입구는 파티 던전(파티장이 먼저).
/// 다른 플레이어(파랑) · NPC(주황)는 서버 틱 사이를 보간해 그린다. 맵 끝의 출구(초원 동쪽 · 숲 서쪽)로 가면 다른 맵(서버를 나눴으면 다른 존 서버)으로 옮긴다.
/// 실행 인자: <c>-- --server=http://localhost:5090</c> · <c>--profile=이름</c> · <c>--websocket</c> · <c>--tls-pin=지문</c> · <c>--scenario</c> (헤드리스 검증 후 종료).
/// </summary>
public partial class Main : Control
{
    private const double SendInterval = 0.05; // 20Hz

    // 백그라운드 콜백(HTTP 응답 · 실시간 수신)을 메인 스레드로 — 애드온 NeoGodot 이 SceneTree.ProcessFrame 에서 비운다 (노드 · _Process 필요 없음)
    private readonly QueueDispatcher _queue = NeoGodot.MainThread;
    private WanderSession? _session;
    private double _sinceSend;
    private double _sinceWallet;
    private long _picked;

    private Label _status = null!;
    private Label _hud = null!;
    private VBoxContainer _lobby = null!;
    private ItemList _characters = null!;
    private LineEdit _name = null!;
    private MapView _map = null!;
    private RichTextLabel _chatLog = null!;
    private LineEdit _chatInput = null!;
    private ProgressBar _hp = null!;
    private ProgressBar _exp = null!;
    private Label _level = null!;
    private Label _target = null!;
    private ProgressBar _targetHp = null!;
    private Button[] _skills = null!;
    private ItemList _bag = null!;
    private Label _bagTitle = null!;
    private Label _partyTitle = null!;
    private ItemList _party = null!;
    private LineEdit _inviteName = null!;
    private HBoxContainer _invitePrompt = null!;
    private Label _inviteText = null!;
    private TradeQuestPanel _tradeQuest = null!;
    private GuildStoragePanel _guildStorage = null!;
    private MarketPanel _market = null!;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs().ToDictionary(a => a.Split('=')[0], a => a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "");
        var server = new Uri(args.TryGetValue("--server", out var url) && url.Length > 0 ? url : "http://localhost:5090/");
        var webSocket = args.ContainsKey("--websocket");
        var tlsPin = args.TryGetValue("--tls-pin", out var pin) && pin.Length > 0 ? pin : null;

        if (args.ContainsKey("--scenario"))
        {
            var code = await new Scenario(server, _queue, webSocket, tlsPin).RunAsync();
            GetTree().Quit(code);
            return;
        }

        BuildUi();
        _session = new WanderSession(server, _queue, args.TryGetValue("--profile", out var profile) && profile.Length > 0 ? profile : "player", webSocket: webSocket, tlsPin: tlsPin);
        var signIn = await _session.SignInAsync();
        if (signIn.IsFailure)
        {
            _status.Text = "로그인 실패: " + signIn.Error!.Message;
            return;
        }

        _status.Text = $"게스트 {_session.User!.DisplayName ?? _session.User.Id} — 캐릭터를 고르거나 만드세요";
        await RefreshCharactersAsync();
    }

    public override void _Process(double delta)
    {
        var c = _session?.Connection;
        if (c is null || c.Zone is null)
        {
            return;
        }

        // 입력 → 20Hz 로 이동 보내기 (예측은 SDK 가 바로 반영)
        _sinceSend += delta;
        if (_sinceSend >= SendInterval && _chatInput.HasFocus())
        {
            _sinceSend = 0; // 채팅을 쓰는 동안은 걷지 않는다
        }

        if (_sinceSend >= SendInterval)
        {
            var input = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
            if (Input.IsKeyPressed(Key.A)) input.X -= 1;
            if (Input.IsKeyPressed(Key.D)) input.X += 1;
            if (Input.IsKeyPressed(Key.W)) input.Y -= 1;
            if (Input.IsKeyPressed(Key.S)) input.Y += 1;
            if (input.LengthSquared() > 0)
            {
                input = input.Normalized() * WanderSession.Speed * (float)_sinceSend;
                _session!.Step(input.X, input.Y);
            }

            _sinceSend = 0;
        }

        _sinceWallet += delta;
        if (_sinceWallet > 5)
        {
            _sinceWallet = 0;
            RefreshWallet();
        }

        _hud.Text = $"맵 {c.Zone.MapId} · 채널 {c.Zone.Channel} · 보이는 엔터티 {c.Entities.Count} · RTT {c.RoundTripMilliseconds:0}ms · 주운 골드 {_picked} · 존 이동 {c.Transfers}";
        UpdateCombatUi(c);
        _map.QueueRedraw();
    }

    private void BuildUi()
    {
        var root = new HBoxContainer();
        root.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(root);

        _lobby = new VBoxContainer { CustomMinimumSize = new Vector2(260, 0) };
        root.AddChild(_lobby);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _lobby.AddChild(_status);
        _lobby.AddChild(new Label { Text = "내 캐릭터" });
        _characters = new ItemList { CustomMinimumSize = new Vector2(0, 200) };
        _lobby.AddChild(_characters);
        var enter = new Button { Text = "들어가기" };
        enter.Pressed += EnterSelected;
        _lobby.AddChild(enter);
        _name = new LineEdit { PlaceholderText = "새 캐릭터 이름 (2~16자)" };
        _lobby.AddChild(_name);
        var create = new Button { Text = "만들기" };
        create.Pressed += Create;
        _lobby.AddChild(create);
        _hud = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _lobby.AddChild(_hud);
        _chatLog = new RichTextLabel { CustomMinimumSize = new Vector2(0, 180), ScrollFollowing = true, BbcodeEnabled = false, SizeFlagsVertical = SizeFlags.ExpandFill };
        _lobby.AddChild(_chatLog);
        _chatInput = new LineEdit { PlaceholderText = "채팅 (/z 존, /w 이름 귓속말, /p 파티, /g 길드)" };
        _chatInput.TextSubmitted += SendChat;
        _lobby.AddChild(_chatInput);

        _map = new MapView { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        _map.EntityClicked += id => _session?.Connection?.SelectTarget(id);
        root.AddChild(_map);

        // 전투 · 성장 · 가방 (오른쪽)
        var side = new VBoxContainer { CustomMinimumSize = new Vector2(220, 0) };
        root.AddChild(side);
        _level = new Label { Text = "레벨 -" };
        side.AddChild(_level);
        _hp = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 18) };
        side.AddChild(_hp);
        _exp = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8) };
        side.AddChild(_exp);
        _target = new Label { Text = "타깃 없음 (Tab · 클릭)" };
        side.AddChild(_target);
        _targetHp = new ProgressBar { ShowPercentage = false, CustomMinimumSize = new Vector2(0, 14) };
        side.AddChild(_targetHp);
        var bar = new HBoxContainer();
        side.AddChild(bar);
        _skills = WanderSkills.All.Select(s =>
        {
            var button = new Button { Text = s.Label, CustomMinimumSize = new Vector2(100, 40), FocusMode = FocusModeEnum.None };
            button.Pressed += () => _session?.Connection?.UseSkill(s.Id);
            bar.AddChild(button);
            return button;
        }).ToArray();
        _bagTitle = new Label { Text = "가방 (I)" };
        side.AddChild(_bagTitle);
        _bag = new ItemList { CustomMinimumSize = new Vector2(0, 220), SizeFlagsVertical = SizeFlags.ExpandFill };
        _bag.ItemActivated += index => ToggleEquip(_bag.GetItemMetadata((int)index).AsInt32());
        side.AddChild(_bag);

        // 파티
        _partyTitle = new Label { Text = "파티 없음" };
        side.AddChild(_partyTitle);
        _party = new ItemList { CustomMinimumSize = new Vector2(0, 110) };
        _party.ItemActivated += index => PromoteOrKick(_party.GetItemMetadata((int)index).AsString());
        side.AddChild(_party);
        var invite = new HBoxContainer();
        side.AddChild(invite);
        _inviteName = new LineEdit { PlaceholderText = "초대할 이름", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _inviteName.TextSubmitted += _ => Invite();
        invite.AddChild(_inviteName);
        var inviteButton = new Button { Text = "초대", FocusMode = FocusModeEnum.None };
        inviteButton.Pressed += Invite;
        invite.AddChild(inviteButton);
        var leave = new Button { Text = "떠나기", FocusMode = FocusModeEnum.None };
        leave.Pressed += () => _session?.Connection?.LeaveParty();
        invite.AddChild(leave);
        _invitePrompt = new HBoxContainer { Visible = false };
        side.AddChild(_invitePrompt);
        _inviteText = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _invitePrompt.AddChild(_inviteText);
        var accept = new Button { Text = "수락", FocusMode = FocusModeEnum.None };
        accept.Pressed += () => AnswerInvite(true);
        _invitePrompt.AddChild(accept);
        var decline = new Button { Text = "거절", FocusMode = FocusModeEnum.None };
        decline.Pressed += () => AnswerInvite(false);
        _invitePrompt.AddChild(decline);

        // 퀘스트 · 거래 (오른쪽 끝, M8)
        _tradeQuest = new TradeQuestPanel();
        root.AddChild(_tradeQuest);

        // 길드 · 계정 창고 (맨 오른쪽, M9)
        _guildStorage = new GuildStoragePanel();
        root.AddChild(_guildStorage);

        // 우편 · 경매장 (M · N 으로 보이기, M10)
        _market = new MarketPanel();
        root.AddChild(_market);
    }

    private void Invite()
    {
        var name = _inviteName.Text.Trim();
        _inviteName.Clear();
        _inviteName.ReleaseFocus();
        if (name.Length > 0) _session?.Connection?.InviteToParty(name);
    }

    private void AnswerInvite(bool accept)
    {
        var c = _session?.Connection;
        if (c is null || c.Party.Invites.Count == 0) return;
        c.RespondPartyInvite(c.Party.Invites[^1].FromId, accept);
        RefreshParty(c);
    }

    /// <summary>파티원 두 번 누르기: 파티장이면 그 사람에게 파티장을 넘긴다 (Shift 를 누르고 있으면 내보낸다).</summary>
    private void PromoteOrKick(string characterId)
    {
        var c = _session?.Connection;
        if (c is null || !c.Party.IsLeader(c.CharacterId) || characterId == c.CharacterId) return;
        if (Input.IsKeyPressed(Key.Shift)) c.KickFromParty(characterId);
        else c.PromoteToLeader(characterId);
    }

    private void RefreshParty(WorldConnection c)
    {
        var party = c.Party;
        _partyTitle.Text = party.InParty ? $"파티 {party.Members.Count}명 · 분배 {(party.LootRule == WorldPartyLootRules.RoundRobin ? "차례" : "자유")}" : "파티 없음";
        _party.Clear();
        foreach (var member in party.Members)
        {
            var where = member.Id == c.CharacterId ? "나"
                : party.TryGetVitals(member.Id, out var v) ? $"{(v.Dead ? "쓰러짐" : $"HP {v.HpPct}%")} · 맵 {v.MapId}{(v.Instance != 0 ? " (던전)" : "")} · Lv {v.Level}"
                : "…";
            var index = _party.AddItem($"{(party.IsLeader(member.Id) ? "★ " : "")}{member.Name} — {where}");
            _party.SetItemMetadata(index, member.Id);
        }

        _invitePrompt.Visible = party.Invites.Count > 0;
        if (party.Invites.Count > 0) _inviteText.Text = $"{party.Invites[^1].FromName} 의 파티 초대";
    }

    internal static string PartyReason(byte code) => code switch
    {
        WorldPartyResultCodes.NotFound => "그 이름은 접속해 있지 않음",
        WorldPartyResultCodes.AlreadyInParty => "이미 다른 파티",
        WorldPartyResultCodes.Full => "파티가 가득 참",
        WorldPartyResultCodes.NotLeader => "파티장만 할 수 있음",
        WorldPartyResultCodes.NoInvite => "초대가 끝남",
        WorldPartyResultCodes.NotInParty => "파티에 없음",
        WorldPartyResultCodes.Declined => "초대를 거절함",
        WorldPartyResultCodes.Self => "자기 자신",
        WorldPartyResultCodes.LeaderFirst => "파티장이 먼저 들어가야 함",
        WorldPartyResultCodes.NeedParty => "파티가 있어야 함",
        WorldPartyResultCodes.LevelTooLow => "레벨이 모자람",
        WorldPartyResultCodes.NoServer => "던전을 열 서버가 없음",
        _ => $"코드 {code}",
    };

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        var c = _session?.Connection;
        if (c is null || @event is not InputEventKey { Pressed: true, Echo: false } key || _chatInput.HasFocus() || _market.IsTyping) return;
        switch (key.Keycode)
        {
            case Key.Key1:
                c.UseSkill(WanderSkills.Attack.Id);
                break;
            case Key.Key2:
                c.UseSkill(WanderSkills.Smash.Id);
                break;
            case Key.Tab:
                if (WanderSession.NearestMonster(c) is { } monster) c.SelectTarget(monster.Id);
                break;
            case Key.Escape:
                c.SelectTarget(0);
                break;
            case Key.R:
                c.Respawn();
                break;
            case Key.I:
                _bag.Visible = !_bag.Visible;
                break;
            case Key.T:
                _tradeQuest.TalkToNearest();
                break;
            case Key.B:
                _guildStorage.OpenNearest();
                break;
            case Key.M:
                _market.ToggleMail();
                break;
            case Key.N:
                _market.ToggleAuction();
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    private void UpdateCombatUi(WorldConnection c)
    {
        var combat = c.Combat;
        _level.Text = $"레벨 {combat.Level} · HP {combat.Hp}/{combat.MaxHp} · 공격 {combat.Attack} · 방어 {combat.Defense}{(combat.IsDead ? $" — 쓰러짐 (R 부활 {combat.RespawnIn.TotalSeconds:0}초)" : "")}";
        _hp.MaxValue = Math.Max(1, combat.MaxHp);
        _hp.Value = combat.Hp;
        _exp.MaxValue = Math.Max(1, combat.ExpToNext);
        _exp.Value = combat.Exp;
        _target.Text = combat.TargetId == 0 ? "타깃 없음 (Tab · 클릭)" : $"타깃 {(combat.TargetKind == WorldEntityKinds.Monster ? "몬스터" : "플레이어")} #{combat.TargetId} — {combat.TargetHp}/{combat.TargetMaxHp}";
        _targetHp.MaxValue = Math.Max(1, combat.TargetMaxHp);
        _targetHp.Value = combat.TargetHp;
        for (var i = 0; i < _skills.Length; i++)
        {
            var skill = WanderSkills.All[i];
            var left = combat.CooldownOf(skill.Id);
            _skills[i].Text = left > TimeSpan.Zero ? $"{skill.Label}\n{left.TotalSeconds:0.0}s" : skill.Label;
            _skills[i].Disabled = left > TimeSpan.Zero || combat.IsDead;
        }
    }

    private void RefreshBag(WorldConnection c)
    {
        _bag.Clear();
        _bagTitle.Text = $"가방 (I) · 골드 {c.Combat.Gold}";
        foreach (var (itemId, count) in c.Combat.Items.OrderBy(i => i.Key))
        {
            var worn = c.Combat.Equipped.Values.Contains(itemId);
            var index = _bag.AddItem($"{WanderItems.Name(itemId)} ×{count}{(worn ? "  [착용]" : "")}");
            _bag.SetItemMetadata(index, itemId);
        }
    }

    private void ToggleEquip(int itemId)
    {
        var c = _session?.Connection;
        if (c is null) return;
        var slot = c.Combat.Equipped.FirstOrDefault(e => e.Value == itemId);
        if (slot.Value == itemId && slot.Key != 0) c.Unequip(slot.Key);
        else c.Equip((ushort)itemId);
    }

    private async System.Threading.Tasks.Task RefreshCharactersAsync()
    {
        _characters.Clear();
        foreach (var character in await _session!.CharactersAsync())
        {
            var index = _characters.AddItem(character.ToString());
            _characters.SetItemMetadata(index, character.Id);
        }
    }

    private async void Create()
    {
        var created = await _session!.CreateAsync(_name.Text.Trim());
        _status.Text = created.IsSuccess ? $"{created.Value.Name} 을(를) 만들었습니다" : "만들지 못함: " + created.Error!.Message;
        await RefreshCharactersAsync();
    }

    private async void EnterSelected()
    {
        var selected = _characters.GetSelectedItems();
        if (selected.Length == 0) return;
        var id = _characters.GetItemMetadata(selected[0]).AsString();
        var character = (await _session!.CharactersAsync()).FirstOrDefault(c => c.Id == id);
        if (character is null) return;
        var entered = await _session.EnterAsync(character);
        if (entered.IsFailure)
        {
            _status.Text = "들어가지 못함: " + entered.Error!.Message;
            return;
        }

        var c = _session.Connection!;
        _map.Connection = c;
        _status.Text = $"{character.Name} — 방향키 · WASD 로 걷기, 노란 점이 골드";
        c.GoldPicked += g => _picked += g.Amount;
        c.ChatReceived += m => _chatLog.AddText(ChatLine(m) + "\n");
        c.ChatRejected += r => _chatLog.AddText($"(보내지 못함: {RejectReason(r.Code)})\n");
        c.ZoneChanged += z => _status.Text = $"맵 {z.MapId} 로 왔습니다";
        c.Reconnecting += () => _status.Text = "연결이 끊겨 다시 들어가는 중…";
        c.Kicked += reason => _status.Text = $"다른 곳에서 접속해 끊겼습니다 ({reason})";
        c.Disconnected += d => _status.Text = $"연결 끝: {d}";
        c.Combat.InventoryChanged += () => RefreshBag(c);
        c.Combat.LeveledUp += level => _chatLog.AddText($"(레벨 {level}!)\n");
        c.Combat.LootReceived += loot => _chatLog.AddText($"(얻음: 골드 {loot.Gold}{string.Concat(loot.Items.Select(i => $", {WanderItems.Name(i.ItemId)} ×{i.Count}"))})\n");
        c.Combat.Died += _ => _chatLog.AddText("(쓰러졌습니다 — R 로 부활)\n");
        c.Combat.EquipResult += r => { if (r.Code != WorldEquipResultCodes.Ok) _chatLog.AddText($"(장비 실패: 코드 {r.Code})\n"); };
        c.Party.Changed += () => RefreshParty(c);
        c.Party.VitalsChanged += () => RefreshParty(c);
        c.Party.Invited += i => { _chatLog.AddText($"({i.FromName} 이(가) 파티에 초대했습니다)\n"); RefreshParty(c); };
        c.Party.Result += r =>
        {
            if (r.Code == WorldPartyResultCodes.Ok && r.Action == WorldPartyActions.Invite) _chatLog.AddText($"({r.Name} 에게 초대를 보냈습니다)\n");
            else if (r.Code == WorldPartyResultCodes.Ok && r.Action == WorldPartyActions.Kick) _chatLog.AddText("(파티에서 내보내졌습니다)\n");
            else if (r.Code != WorldPartyResultCodes.Ok) _chatLog.AddText($"(파티: {(r.Name.Length > 0 ? r.Name + " — " : "")}{PartyReason(r.Code)})\n");
        };
        c.Combat.SkillResult += r => { if (r.Code is not (WorldSkillResultCodes.Ok or WorldSkillResultCodes.GlobalCooldown or WorldSkillResultCodes.Cooldown)) _status.Text = $"스킬 실패: {SkillReason(r.Code)}"; };
        _tradeQuest.Attach(c, () => _bag.GetSelectedItems() is { Length: > 0 } picked ? _bag.GetItemMetadata(picked[0]).AsInt32() : null, line => _chatLog.AddText(line + "\n"));
        _guildStorage.Attach(c, () => _bag.GetSelectedItems() is { Length: > 0 } picked ? _bag.GetItemMetadata(picked[0]).AsInt32() : null, line => _chatLog.AddText(line + "\n"));
        _market.Attach(c, () => _bag.GetSelectedItems() is { Length: > 0 } picked ? _bag.GetItemMetadata(picked[0]).AsInt32() : null, line => _chatLog.AddText(line + "\n"));
        RefreshWallet();
    }

    private void SendChat(string line)
    {
        _chatInput.Clear();
        _chatInput.ReleaseFocus();
        var c = _session?.Connection;
        line = line.Trim();
        if (c is null || line.Length == 0) return;
        if (line.StartsWith("/z ", StringComparison.Ordinal))
        {
            c.SayToZone(line[3..]);
        }
        else if (line.StartsWith("/w ", StringComparison.Ordinal) && line[3..].Split(' ', 2) is [var name, var text])
        {
            c.Whisper(name, text);
        }
        else if (line.StartsWith("/p ", StringComparison.Ordinal))
        {
            c.SayToParty(line[3..]);
        }
        else if (line.StartsWith("/g ", StringComparison.Ordinal))
        {
            c.SayToGuild(line[3..]);
        }
        else
        {
            c.Say(line);
        }
    }

    internal static string ChatLine(ChatMessage m) => m.Channel switch
    {
        WorldChatChannels.Zone => $"[존] {m.From}: {m.Text}",
        WorldChatChannels.Whisper => $"[귓] {m.From} → {m.To}: {m.Text}",
        WorldChatChannels.Party => $"[파티] {m.From}: {m.Text}",
        WorldChatChannels.Guild => $"[길드] {m.From}: {m.Text}",
        _ => $"{m.From}: {m.Text}",
    };

    private static string RejectReason(byte code) => code switch
    {
        WorldChatResultCodes.TooLong => "너무 김",
        WorldChatResultCodes.RateLimited => "너무 자주",
        WorldChatResultCodes.Blocked => "쓸 수 없는 말",
        WorldChatResultCodes.TargetNotFound => "그 이름은 접속해 있지 않음",
        WorldChatResultCodes.NoParty => "파티가 없음",
        WorldChatResultCodes.NoGuild => "길드가 없음",
        _ => $"코드 {code}",
    };

    private static string SkillReason(byte code) => code switch
    {
        WorldSkillResultCodes.NoTarget => "타깃 없음",
        WorldSkillResultCodes.TargetDead => "이미 쓰러짐",
        WorldSkillResultCodes.OutOfRange => "너무 멂",
        WorldSkillResultCodes.NotVisible => "보이지 않음",
        WorldSkillResultCodes.InvalidTarget => "칠 수 없는 대상",
        WorldSkillResultCodes.Dead => "쓰러져 있음",
        _ => $"코드 {code}",
    };

    private async void RefreshWallet()
    {
        var gold = await _session!.WalletGoldAsync();
        if (gold is not null) _status.Text = $"{_session.Character?.Name} — 지갑 골드 {gold} (원장)";
    }
}

/// <summary>위에서 본 맵: 존 테두리, 엔터티(보간한 위치), 몬스터 HP 바 · 타깃 표시, 내 캐릭터(예측 위치). 클릭하면 가까운 엔터티를 고른다.</summary>
public partial class MapView : Control
{
    public WorldConnection? Connection { get; set; }

    public event Action<uint>? EntityClicked;

    private float MapScale => Connection is { } c ? Mathf.Min(Size.X / c.Entities.Width, Size.Y / c.Entities.Height) : 1;

    public override void _GuiInput(InputEvent @event)
    {
        var c = Connection;
        if (c?.Zone is null || @event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        var (wx, wz) = (click.Position.X / MapScale, click.Position.Y / MapScale);
        var best = c.Entities.All.Values
            .Where(e => e.Id != c.EntityId && e.Kind is WorldEntityKinds.Monster or WorldEntityKinds.Player)
            .Select(e => (e.Id, Distance: c.Entities.TryGetRenderPosition(e.Id, out var x, out var z) ? MathF.Sqrt((x - wx) * (x - wx) + (z - wz) * (z - wz)) : float.MaxValue))
            .OrderBy(e => e.Distance).FirstOrDefault();
        if (best.Id != 0 && best.Distance < 4) EntityClicked?.Invoke(best.Id);
    }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.12f, 0.16f, 0.12f));
        var c = Connection;
        if (c?.Zone is null) return;
        var scale = MapScale;
        Vector2 At(float x, float z) => new(x * scale, z * scale);
        DrawRect(new Rect2(Vector2.Zero, new Vector2(c.Entities.Width, c.Entities.Height) * scale), new Color(0.3f, 0.5f, 0.3f), filled: false, width: 2);

        foreach (var entity in c.Entities.All.Values)
        {
            if (entity.Id == c.EntityId) continue;
            c.Entities.TryGetRenderPosition(entity.Id, out var x, out var z);
            var (color, radius) = entity.Kind switch
            {
                WorldEntityKinds.Gold => (new Color(1f, 0.85f, 0.2f), 2.5f),
                WorldEntityKinds.Npc => (new Color(1f, 0.55f, 0.2f), 4f),
                WorldEntityKinds.Monster => entity.Anim == 3 ? (new Color(0.4f, 0.2f, 0.2f), 4f) : (new Color(0.95f, 0.25f, 0.25f), 5f),
                _ => (new Color(0.35f, 0.6f, 1f), 5f),
            };
            DrawCircle(At(x, z), radius, color);
            if (entity.Kind is WorldEntityKinds.Monster or WorldEntityKinds.Player && entity.HpPct < 100)
            {
                var top = At(x, z) + new Vector2(-8, -radius - 5);
                DrawRect(new Rect2(top, new Vector2(16, 3)), new Color(0.2f, 0.2f, 0.2f));
                DrawRect(new Rect2(top, new Vector2(16 * entity.HpPct / 100f, 3)), new Color(0.3f, 0.9f, 0.3f));
            }

            if (entity.Kind == WorldEntityKinds.Player && IsPartyMember(c, entity.Id))
            {
                DrawArc(At(x, z), radius + 2, 0, Mathf.Tau, 24, new Color(0.4f, 1f, 0.6f), 1.5f); // 파티원
            }

            if (entity.Id == c.Combat.TargetId)
            {
                DrawArc(At(x, z), radius + 4, 0, Mathf.Tau, 24, new Color(1f, 1f, 1f), 1.5f);
            }
        }

        // 퀘스트 NPC (엔터티가 아니라 정의의 자리 — QuestCatalog): 보라 네모 + 이름, 반납할 퀘스트가 있으면 노란 테두리
        foreach (var npc in c.Quests.NpcsOn(c.Zone.MapId))
        {
            var at = At(npc.X, npc.Z);
            DrawRect(new Rect2(at - new Vector2(5, 5), new Vector2(10, 10)), new Color(0.7f, 0.4f, 1f));
            var ready = c.Quests.Active.Values.Any(p => p.IsReady && c.Quests.Find(p.Id)?.Info.TurnIn == npc.Id);
            if (ready) DrawRect(new Rect2(at - new Vector2(7, 7), new Vector2(14, 14)), new Color(1f, 0.9f, 0.2f), filled: false, width: 2);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(8, 4), npc.Name, HorizontalAlignment.Left, -1, 12, new Color(0.9f, 0.8f, 1f));
        }

        // 창고지기 (M9, StorageCatalog): 청록 네모 + 이름, 창고가 열려 있으면 흰 테두리
        foreach (var npc in c.Storage.Npcs.Where(n => n.MapId == c.Zone.MapId))
        {
            var at = At(npc.X, npc.Z);
            DrawRect(new Rect2(at - new Vector2(5, 5), new Vector2(10, 10)), new Color(0.2f, 0.85f, 0.8f));
            if (c.Storage.OpenNpcId == npc.Id) DrawRect(new Rect2(at - new Vector2(7, 7), new Vector2(14, 14)), Colors.White, filled: false, width: 2);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(8, 4), npc.Name, HorizontalAlignment.Left, -1, 12, new Color(0.7f, 1f, 0.95f));
        }

        // 우편함(하늘색) · 경매인(금색) (M10)
        foreach (var (npc, color) in c.Mail.Npcs.Select(n => (n, new Color(0.45f, 0.75f, 1f))).Concat(c.Auction.Npcs.Select(n => (n, new Color(1f, 0.75f, 0.2f)))))
        {
            if (npc.MapId != c.Zone.MapId) continue;
            var at = At(npc.X, npc.Z);
            DrawRect(new Rect2(at - new Vector2(5, 5), new Vector2(10, 10)), color);
            DrawString(ThemeDB.FallbackFont, at + new Vector2(8, 4), npc.Name, HorizontalAlignment.Left, -1, 12, color.Lightened(0.5f));
        }

        DrawCircle(At(c.Movement.X, c.Movement.Z), 6, new Color(0.3f, 1f, 0.4f));
    }

    /// <summary>같은 존의 파티원 엔터티 (PartyVitals 의 엔터티 번호 · 맵 · 인스턴스로).</summary>
    private static bool IsPartyMember(WorldConnection c, uint entityId)
    {
        foreach (var member in c.Party.Members)
        {
            if (c.Party.TryGetVitals(member.Id, out var v) && v.EntityId == entityId && v.MapId == c.Zone!.MapId && v.Instance == c.Zone.Instance && v.Channel == c.Zone.Channel) return true;
        }

        return false;
    }
}
