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

        _guildTitle = new Label { Text = Texts.Get("guild.none"), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_guildTitle);
        _create = new HBoxContainer();
        AddChild(_create);
        _guildName = new LineEdit { PlaceholderText = Texts.Get("guild.name_hint"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _guildName.TextSubmitted += _ => Create();
        _create.AddChild(_guildName);
        _create.AddChild(Button(Texts.Get("common.create"), Create));

        _invitePrompt = new HBoxContainer { Visible = false };
        AddChild(_invitePrompt);
        _inviteText = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _invitePrompt.AddChild(_inviteText);
        _invitePrompt.AddChild(Button(Texts.Get("common.accept"), () => Answer(true)));
        _invitePrompt.AddChild(Button(Texts.Get("common.decline"), () => Answer(false)));

        _guildWindow = new VBoxContainer { Visible = false };
        AddChild(_guildWindow);
        var invite = new HBoxContainer();
        _guildWindow.AddChild(invite);
        _inviteName = new LineEdit { PlaceholderText = Texts.Get("common.invite_hint"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _inviteName.TextSubmitted += _ => Invite();
        invite.AddChild(_inviteName);
        invite.AddChild(Button(Texts.Get("common.invite"), Invite));
        _members = new ItemList { CustomMinimumSize = new Vector2(0, 140) };
        _guildWindow.AddChild(_members);
        var ranks = new HBoxContainer();
        _guildWindow.AddChild(ranks);
        ranks.AddChild(Button(Texts.Get("guild.promote"), () => OnSelected(id => _c!.SetGuildRank(id, WorldGuildRanks.Officer))));
        ranks.AddChild(Button(Texts.Get("guild.demote"), () => OnSelected(id => _c!.SetGuildRank(id, WorldGuildRanks.Member))));
        var manage = new HBoxContainer();
        _guildWindow.AddChild(manage);
        manage.AddChild(Button(Texts.Get("guild.hand_over"), () => OnSelected(id => _c!.TransferGuild(id))));
        manage.AddChild(Button(Texts.Get("guild.kick"), () => OnSelected(id => _c!.KickFromGuild(id))));
        manage.AddChild(Button(Texts.Get("common.leave"), () => _c?.LeaveGuild()));
        manage.AddChild(Button(Texts.Get("guild.disband"), () => _c?.DisbandGuild()));
        var bank = new HBoxContainer();
        _guildWindow.AddChild(bank);
        _bankGold = new SpinBox { MinValue = 1, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = Texts.Get("guild.bank") };
        bank.AddChild(_bankGold);
        bank.AddChild(Button(Texts.Get("guild.deposit"), () => _c?.DepositToGuild((uint)_bankGold.Value)));
        bank.AddChild(Button(Texts.Get("guild.withdraw"), () => _c?.WithdrawFromGuild((uint)_bankGold.Value)));

        AddChild(new HSeparator());
        _storageTitle = new Label { Text = Texts.Get("guild.storage_title"), AutowrapMode = TextServer.AutowrapMode.WordSmart };
        AddChild(_storageTitle);
        _storageWindow = new VBoxContainer { Visible = false };
        AddChild(_storageWindow);
        _storageWindow.AddChild(new Label { Text = Texts.Get("guild.take_all_hint") });
        _storageItems = new ItemList { CustomMinimumSize = new Vector2(0, 110) };
        _storageItems.ItemActivated += index => WithdrawItem(_storageItems.GetItemMetadata((int)index).AsInt32());
        _storageWindow.AddChild(_storageItems);
        var gold = new HBoxContainer();
        _storageWindow.AddChild(gold);
        _storageGold = new SpinBox { MinValue = 1, MaxValue = 1_000_000, Step = 1, SizeFlagsHorizontal = SizeFlags.ExpandFill, Prefix = Texts.Get("common.gold") };
        gold.AddChild(_storageGold);
        gold.AddChild(Button(Texts.Get("guild.deposit"), () => _c?.DepositToStorage((uint)_storageGold.Value)));
        gold.AddChild(Button(Texts.Get("guild.withdraw"), () => _c?.WithdrawFromStorage((uint)_storageGold.Value)));
        _storageWindow.AddChild(Button(Texts.Get("guild.store_picked"), DepositSelected));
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
            if (id != c.CharacterId && c.Guild.TryGetMember(id, out var m)) log(Texts.Get("guild.member_log", m.Name, online ? Texts.Get("guild.online") : Texts.Get("guild.offline")));
            Refresh();
        };
        c.Guild.BankChanged += b =>
        {
            log(Texts.Get("guild.bank_log", b.By, b.Delta >= 0 ? "+" : "", b.Delta, b.Gold));
            Refresh();
        };
        c.Guild.Invited += i =>
        {
            log(Texts.Get("guild.invited_log", i.FromName, i.GuildName));
            Refresh();
        };
        c.Guild.Result += r =>
        {
            if (r.Code != WorldGuildResultCodes.Ok) log(Texts.Get("guild.log", r.Name.Length > 0 ? r.Name + " — " : "", GuildReason(r.Code)));
            else if (r.Action == WorldGuildActions.Create) log(Texts.Get("guild.created_log", r.Name));
            else if (r.Action == WorldGuildActions.Kick && r.Name.Length > 0) log(Texts.Get("guild.kicked_log", r.Name));
            Refresh();
        };
        c.Storage.CatalogChanged += Refresh;
        c.Storage.Changed += Refresh;
        c.Storage.Result += r =>
        {
            if (r.Code != WorldStorageResultCodes.Ok) log(Texts.Get("guild.storage_log", r.ItemId != 0 ? WanderItems.Name(r.ItemId) + " — " : "", StorageReason(r.Code)));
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
        else _log?.Invoke(Texts.Get("guild.no_keeper"));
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
        if (_invitePrompt.Visible) _inviteText.Text = Texts.Get("guild.invite_line", guild.Invites[^1].FromName, guild.Invites[^1].GuildName);
        if (!guild.InGuild)
        {
            _guildTitle.Text = Texts.Get("guild.none_hint");
            return;
        }

        var online = guild.Members.Count(m => m.Online);
        _guildTitle.Text = Texts.Get("guild.guild_line", guild.Name, guild.Members.Count, online, guild.Bank, RankName(guild.RankOf(c.CharacterId)));
        var selected = SelectedMember();
        _members.Clear();
        foreach (var member in guild.Members.OrderBy(m => m.Rank).ThenByDescending(m => m.Online))
        {
            var index = _members.AddItem($"{(member.Online ? "●" : "○")} {member.Name} — {RankName(member.Rank)}{(member.Id == c.CharacterId ? Texts.Get("guild.me_tag") : "")}");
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
            _storageTitle.Text = storage.Npcs.Count == 0 ? Texts.Get("guild.no_storage") : Texts.Get("guild.storage_hint");
            return;
        }

        var npc = storage.Npcs.FirstOrDefault(n => n.Id == storage.OpenNpcId);
        _storageTitle.Text = Texts.Get("guild.storage_line", npc.Name, storage.Gold, storage.Items.Count, storage.Slots);
        _storageItems.Clear();
        foreach (var (id, count) in storage.Items.OrderBy(i => i.Key))
        {
            _storageItems.SetItemMetadata(_storageItems.AddItem($"{WanderItems.Name(id)} ×{count}"), (int)id);
        }

        if (_storageItems.ItemCount == 0) _storageItems.AddItem(Texts.Get("guild.empty"));
    }

    private string? SelectedMember()
        => _members.GetSelectedItems() is { Length: > 0 } picked && _members.GetItemMetadata(picked[0]).VariantType == Variant.Type.String
            ? _members.GetItemMetadata(picked[0]).AsString()
            : null;

    private void OnSelected(Action<string> act)
    {
        if (_c is null) return;
        if (SelectedMember() is { } id) act(id);
        else _log?.Invoke(Texts.Get("guild.pick_member"));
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
        WorldGuildRanks.Master => Texts.Get("guild.master"),
        WorldGuildRanks.Officer => Texts.Get("guild.officer"),
        WorldGuildRanks.Member => Texts.Get("guild.member"),
        _ => "-",
    };

    private static string GuildReason(byte code) => code switch
    {
        WorldGuildResultCodes.NotFound => Texts.Get("guild.not_found"),
        WorldGuildResultCodes.AlreadyInGuild => Texts.Get("guild.already_in"),
        WorldGuildResultCodes.NotInGuild => Texts.Get("common.no_guild"),
        WorldGuildResultCodes.NoPermission => Texts.Get("guild.rank_low"),
        WorldGuildResultCodes.Full => Texts.Get("guild.full"),
        WorldGuildResultCodes.NoInvite => Texts.Get("guild.no_invite"),
        WorldGuildResultCodes.Declined => Texts.Get("common.invite_declined"),
        WorldGuildResultCodes.Self => Texts.Get("common.self"),
        WorldGuildResultCodes.Busy => Texts.Get("guild.busy"),
        WorldGuildResultCodes.NameTaken => Texts.Get("guild.name_taken"),
        WorldGuildResultCodes.InvalidName => Texts.Get("guild.name_bad"),
        WorldGuildResultCodes.NotEnoughGold => Texts.Get("common.not_enough_gold"),
        WorldGuildResultCodes.InvalidRank => Texts.Get("guild.bad_rank"),
        WorldGuildResultCodes.MasterMustTransfer => Texts.Get("guild.master_first"),
        WorldGuildResultCodes.BankNotEmpty => Texts.Get("guild.bank_not_empty"),
        WorldGuildResultCodes.Unavailable => Texts.Get("guild.no_guild_server"),
        WorldGuildResultCodes.Loading => Texts.Get("common.loading"),
        WorldGuildResultCodes.InvalidAmount => Texts.Get("guild.bad_gold"),
        _ => Texts.Get("common.code", code),
    };

    private static string StorageReason(byte code) => code switch
    {
        WorldStorageResultCodes.Unavailable => Texts.Get("guild.no_storage_server"),
        WorldStorageResultCodes.NotFound => Texts.Get("guild.no_keeper_code"),
        WorldStorageResultCodes.TooFar => Texts.Get("guild.keeper_far"),
        WorldStorageResultCodes.NotOpen => Texts.Get("guild.open_first"),
        WorldStorageResultCodes.InvalidAmount => Texts.Get("guild.bad_count"),
        WorldStorageResultCodes.NotOwned => Texts.Get("common.not_owned"),
        WorldStorageResultCodes.CharacterBound => Texts.Get("guild.bound"),
        WorldStorageResultCodes.StorageFull => Texts.Get("guild.storage_full"),
        WorldStorageResultCodes.BagFull => Texts.Get("common.bag_full"),
        WorldStorageResultCodes.Busy => Texts.Get("guild.storage_busy"),
        WorldStorageResultCodes.Loading => Texts.Get("common.loading"),
        WorldStorageResultCodes.InTrade => Texts.Get("common.in_trade"),
        _ => Texts.Get("common.code", code),
    };
}
