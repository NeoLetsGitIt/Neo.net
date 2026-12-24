using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// 맨 오른쪽 패널 (M9): 길드 · 계정 창고.
/// <list type="bullet">
/// <item>길드: 이름으로 만들기(골드 — 원장) · 초대 · 받은 초대 수락/거절, 길드원(등급 · 접속 ●/○ — 다른 존 서버에 있어도), 고른 길드원을 간부/길드원으로 · 길드장 넘기기 · 내보내기, 떠나기 · 해산, 금고 넣기/꺼내기. 길드 채팅은 <c>/g 내용</c></item>
/// <item>계정 창고: B 로 가까운 창고지기(청록 네모)에게서 연다 — 내 캐릭터 모두가 함께 쓴다. 골드 · 가방에서 고른 아이템 넣기, 창고 줄을 두 번 누르면 모두 꺼내기. 캐릭터 귀속 아이템은 넣을 수 없다</item>
/// </list>
/// </summary>
public partial class GuildStoragePanel : VBoxContainer
{
    private WorldConnection? _c;
    private Func<int?>? _selectedBagItem;
    private Action<string>? _log;

    private readonly Label _guildTitle;
    private readonly LineEdit _guildName;
    private readonly HBoxContainer _create;
    private readonly HBoxContainer _invitePrompt;
    private readonly Label _inviteText;
    private readonly VBoxContainer _guildWindow;
    private readonly LineEdit _inviteName;
    private readonly ItemList _members;
    private readonly SpinBox _bankGold;
    private readonly Label _storageTitle;
    private readonly VBoxContainer _storageWindow;
    private readonly ItemList _storageItems;
    private readonly SpinBox _storageGold;

    public GuildStoragePanel()
    {
        CustomMinimumSize = new Vector2(240, 0);

        _guildTitle = new Label { Text = "길드 없음", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_guildTitle);
        _create = new HBoxContainer();
        AddChild(_create);
        _guildName = new LineEdit { PlaceholderText = "길드 이름 (2~16자)", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _guildName.TextSubmitted += _ => Create();
        _create.AddChild(_guildName);
        _create.AddChild(Button("만들기", Create));

        _invitePrompt = new HBoxContainer { Visible = false };
        AddChild(_invitePrompt);
        _inviteText = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _invitePrompt.AddChild(_inviteText);
        _invitePrompt.AddChild(Button("수락", () => Answer(true)));
        _invitePrompt.AddChild(Button("거절", () => Answer(false)));

        _guildWindow = new VBoxContainer { Visible = false };
        AddChild(_guildWindow);
        var invite = new HBoxContainer();
        _guildWindow.AddChild(invite);
        _inviteName = new LineEdit { PlaceholderText = "초대할 이름", SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _inviteName.TextSubmitted += _ => Invite();
        invite.AddChild(_inviteName);
        invite.AddChild(Button("초대", Invite));
        _members = new ItemList { CustomMinimumSize = new Vector2(0, 140) };
        _guildWindow.AddChild(_members);
        var ranks = new HBoxContainer();
        _guildWindow.AddChild(ranks);
        ranks.AddChild(Button("간부로", () => OnSelected(id => _c!.SetGuildRank(id, WorldGuildRanks.Officer))));
        ranks.AddChild(Button("길드원으로", () => OnSelected(id => _c!.SetGuildRank(id, WorldGuildRanks.Member))));
        var manage = new HBoxContainer();
        _guildWindow.AddChild(manage);
        manage.AddChild(Button("넘기기", () => OnSelected(id => _c!.TransferGuild(id))));
        manage.AddChild(Button("내보내기", () => OnSelected(id => _c!.KickFromGuild(id))));
        manage.AddChild(Button("떠나기", () => _c?.LeaveGuild()));
        manage.AddChild(Button("해산", () => _c?.DisbandGuild()));
        var bank = new HBoxContainer();
        _guildWindow.AddChild(bank);
        _bankGold = new SpinBox { MinValue = 1, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = "금고" };
        bank.AddChild(_bankGold);
        bank.AddChild(Button("넣기", () => _c?.DepositToGuild((uint)_bankGold.Value)));
        bank.AddChild(Button("꺼내기", () => _c?.WithdrawFromGuild((uint)_bankGold.Value)));

        AddChild(new HSeparator());
        _storageTitle = new Label { Text = "계정 창고 (B: 창고지기)", AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_storageTitle);
        _storageWindow = new VBoxContainer { Visible = false };
        AddChild(_storageWindow);
        _storageWindow.AddChild(new Label { Text = "두 번 누르면 모두 꺼낸다" });
        _storageItems = new ItemList { CustomMinimumSize = new Vector2(0, 110) };
        _storageItems.ItemActivated += index => WithdrawItem(_storageItems.GetItemMetadata((int)index).AsInt32());
        _storageWindow.AddChild(_storageItems);
        var gold = new HBoxContainer();
        _storageWindow.AddChild(gold);
        _storageGold = new SpinBox { MinValue = 1, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = "골드" };
        gold.AddChild(_storageGold);
        gold.AddChild(Button("넣기", () => _c?.DepositToStorage((uint)_storageGold.Value)));
        gold.AddChild(Button("꺼내기", () => _c?.WithdrawFromStorage((uint)_storageGold.Value)));
        _storageWindow.AddChild(Button("+ 가방에서 고른 것 모두 넣기", DepositSelected));
    }

    private static Button Button(string text, Action pressed)
    {
        var button = new Button { Text = text, FocusMode = FocusModeEnum.None };
        button.Pressed += pressed;
        return button;
    }

    /// <param name="selectedBagItem">가방(Main)에서 고른 아이템 ID.</param>
    /// <param name="log">채팅 창에 한 줄.</param>
    public void Attach(WorldConnection c, Func<int?> selectedBagItem, Action<string> log)
    {
        _c = c;
        _selectedBagItem = selectedBagItem;
        _log = log;
        c.Guild.Changed += Refresh;
        c.Guild.PresenceChanged += (id, online) =>
        {
            if (id != c.CharacterId && c.Guild.TryGetMember(id, out var m)) log($"(길드: {m.Name} {(online ? "접속" : "퇴장")})");
            Refresh();
        };
        c.Guild.BankChanged += b =>
        {
            log($"(길드 금고: {b.By} {(b.Delta >= 0 ? "+" : "")}{b.Delta} → {b.Gold})");
            Refresh();
        };
        c.Guild.Invited += i =>
        {
            log($"({i.FromName} 이(가) 길드 {i.GuildName} 에 초대했습니다)");
            Refresh();
        };
        c.Guild.Result += r =>
        {
            if (r.Code != WorldGuildResultCodes.Ok) log($"(길드: {(r.Name.Length > 0 ? r.Name + " — " : "")}{GuildReason(r.Code)})");
            else if (r.Action == WorldGuildActions.Create) log($"(길드 {r.Name} 을(를) 만들었습니다)");
            else if (r.Action == WorldGuildActions.Kick && r.Name.Length > 0) log($"(길드: {r.Name} 을(를) 내보냈습니다)");
            Refresh();
        };
        c.Storage.CatalogChanged += Refresh;
        c.Storage.Changed += Refresh;
        c.Storage.Result += r =>
        {
            if (r.Code != WorldStorageResultCodes.Ok) log($"(창고: {(r.ItemId != 0 ? WanderItems.Name(r.ItemId) + " — " : "")}{StorageReason(r.Code)})");
            Refresh();
        };
        Refresh();
    }

    /// <summary>B: 이 맵에서 가장 가까운 창고지기의 창고를 연다 (열려 있으면 닫는 대신 다시 받는다).</summary>
    public void OpenNearest()
    {
        var c = _c;
        if (c?.Zone is null) return;
        var npc = c.Storage.Npcs.Where(n => WanderSession.IsHere(c, n.MapId))
            .OrderBy(n => (n.X - c.Movement.X) * (n.X - c.Movement.X) + (n.Z - c.Movement.Z) * (n.Z - c.Movement.Z))
            .Select(n => (QuestNpcInfo?)n).FirstOrDefault();
        if (npc is { } near) c.OpenStorage(near.Id);
        else _log?.Invoke("(이 맵에는 창고지기가 없습니다)");
    }

    public void Refresh()
    {
        var c = _c;
        if (c is null) return;
        RefreshGuild(c);
        RefreshStorage(c);
    }

    private void RefreshGuild(WorldConnection c)
    {
        var guild = c.Guild;
        _create.Visible = !guild.InGuild;
        _guildWindow.Visible = guild.InGuild;
        _invitePrompt.Visible = !guild.InGuild && guild.Invites.Count > 0;
        if (_invitePrompt.Visible) _inviteText.Text = $"{guild.Invites[^1].FromName}: 길드 {guild.Invites[^1].GuildName}";
        if (!guild.InGuild)
        {
            _guildTitle.Text = "길드 없음 — 만들기 · 초대 받기";
            return;
        }

        var online = guild.Members.Count(m => m.Online);
        _guildTitle.Text = $"길드 {guild.Name} — {guild.Members.Count}명 (접속 {online}) · 금고 {guild.Bank} 골드 · 내 등급 {RankName(guild.RankOf(c.CharacterId))}";
        var selected = SelectedMember();
        _members.Clear();
        foreach (var member in guild.Members.OrderBy(m => m.Rank).ThenByDescending(m => m.Online))
        {
            var index = _members.AddItem($"{(member.Online ? "●" : "○")} {member.Name} — {RankName(member.Rank)}{(member.Id == c.CharacterId ? " (나)" : "")}");
            _members.SetItemMetadata(index, member.Id);
            if (member.Id == selected) _members.Select(index);
        }
    }

    private void RefreshStorage(WorldConnection c)
    {
        var storage = c.Storage;
        _storageWindow.Visible = storage.IsOpen;
        if (!storage.IsOpen)
        {
            _storageTitle.Text = storage.Npcs.Count == 0 ? "계정 창고 없음" : "계정 창고 (B: 가까운 창고지기)";
            return;
        }

        var npc = storage.Npcs.FirstOrDefault(n => n.Id == storage.OpenNpcId);
        _storageTitle.Text = $"계정 창고 — {npc.Name} · 골드 {storage.Gold} · {storage.Items.Count}/{storage.Slots}칸";
        _storageItems.Clear();
        foreach (var (id, count) in storage.Items.OrderBy(i => i.Key))
        {
            _storageItems.SetItemMetadata(_storageItems.AddItem($"{WanderItems.Name(id)} ×{count}"), (int)id);
        }

        if (_storageItems.ItemCount == 0) _storageItems.AddItem("(비어 있다)");
    }

    private string? SelectedMember()
        => _members.GetSelectedItems() is { Length: > 0 } picked && _members.GetItemMetadata(picked[0]).VariantType == Variant.Type.String
            ? _members.GetItemMetadata(picked[0]).AsString()
            : null;

    private void OnSelected(Action<string> act)
    {
        if (_c is null) return;
        if (SelectedMember() is { } id) act(id);
        else _log?.Invoke("(길드원을 먼저 고르세요)");
    }

    private void Create()
    {
        var name = _guildName.Text.Trim();
        if (_c is null || name.Length == 0) return;
        _c.CreateGuild(name);
        _guildName.Clear();
    }

    private void Invite()
    {
        var name = _inviteName.Text.Trim();
        if (_c is null || name.Length == 0) return;
        _c.InviteToGuild(name);
        _inviteName.Clear();
    }

    private void Answer(bool accept)
    {
        if (_c is null || _c.Guild.Invites.Count == 0) return;
        _c.RespondGuildInvite(_c.Guild.Invites[^1].GuildId, accept);
        Refresh();
    }

    private void DepositSelected()
    {
        if (_c is null || _selectedBagItem?.Invoke() is not { } id) return;
        var count = _c.Combat.Items.TryGetValue((ushort)id, out var n) ? n : 0u;
        if (count > 0) _c.DepositToStorage(0, new[] { new KeyValuePair<ushort, uint>((ushort)id, count) });
    }

    private void WithdrawItem(int id)
    {
        if (_c is null || !_c.Storage.Items.TryGetValue((ushort)id, out var count)) return;
        _c.WithdrawFromStorage(0, new[] { new KeyValuePair<ushort, uint>((ushort)id, count) });
    }

    internal static string RankName(byte rank) => rank switch
    {
        WorldGuildRanks.Master => "길드장",
        WorldGuildRanks.Officer => "간부",
        WorldGuildRanks.Member => "길드원",
        _ => "-",
    };

    private static string GuildReason(byte code) => code switch
    {
        WorldGuildResultCodes.NotFound => "찾을 수 없음 (접속해 있지 않거나 길드가 없음)",
        WorldGuildResultCodes.AlreadyInGuild => "이미 길드에 있음",
        WorldGuildResultCodes.NotInGuild => "길드가 없음",
        WorldGuildResultCodes.NoPermission => "등급이 모자람",
        WorldGuildResultCodes.Full => "정원이 다 참",
        WorldGuildResultCodes.NoInvite => "초대가 없거나 지났음",
        WorldGuildResultCodes.Declined => "초대를 거절함",
        WorldGuildResultCodes.Self => "자기 자신",
        WorldGuildResultCodes.Busy => "다른 요청을 처리 중 — 잠시 뒤에",
        WorldGuildResultCodes.NameTaken => "이미 있는 길드 이름",
        WorldGuildResultCodes.InvalidName => "쓸 수 없는 이름",
        WorldGuildResultCodes.NotEnoughGold => "골드가 모자람",
        WorldGuildResultCodes.InvalidRank => "그 등급으로 바꿀 수 없음",
        WorldGuildResultCodes.MasterMustTransfer => "길드장은 먼저 넘겨야 떠날 수 있음",
        WorldGuildResultCodes.BankNotEmpty => "금고가 비어야 해산할 수 있음",
        WorldGuildResultCodes.Unavailable => "길드를 쓸 수 없는 서버",
        WorldGuildResultCodes.Loading => "아직 불러오는 중",
        WorldGuildResultCodes.InvalidAmount => "골드 양이 맞지 않음",
        _ => $"코드 {code}",
    };

    private static string StorageReason(byte code) => code switch
    {
        WorldStorageResultCodes.Unavailable => "창고를 쓸 수 없는 서버",
        WorldStorageResultCodes.NotFound => "창고지기가 없음",
        WorldStorageResultCodes.TooFar => "창고지기에게서 너무 멂",
        WorldStorageResultCodes.NotOpen => "창고를 먼저 열어야 함",
        WorldStorageResultCodes.InvalidAmount => "양이 맞지 않음",
        WorldStorageResultCodes.NotOwned => "가진 것보다 많음",
        WorldStorageResultCodes.CharacterBound => "캐릭터 귀속 — 창고에 넣을 수 없음",
        WorldStorageResultCodes.StorageFull => "창고가 다 참",
        WorldStorageResultCodes.BagFull => "가방이 다 참",
        WorldStorageResultCodes.Busy => "같은 계정의 다른 요청을 처리 중",
        WorldStorageResultCodes.Loading => "아직 불러오는 중",
        WorldStorageResultCodes.InTrade => "거래 중에는 쓸 수 없음",
        _ => $"코드 {code}",
    };
}
