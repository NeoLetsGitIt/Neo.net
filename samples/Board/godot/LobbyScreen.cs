using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>로비: 게임 고르기 · 세션 목록 · 세션 만들기 · 받은 초대.</summary>
public sealed class LobbyScreen(Main main)
{
    private VBoxContainer? _rooms;

    public void Show()
    {
        main.NewScreen("lobby");
        var top = main.Screen.Add(new HBoxContainer());
        top.Add(Ui.Picture(GameArt.Get("cat-happy"), 84, 84));
        var title = top.Add(Ui.Text(Texts.Get("app.name"), 40, Colors.White, wrap: false));
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        title.AddThemeConstantOverride("outline_size", 14);
        title.AddThemeColorOverride("font_outline_color", Ui.Ink);
        Button sound = null!;
        sound = top.Add(Ui.Button("", () =>
        {
            main.Sfx.Muted = !main.Sfx.Muted;
            sound.Icon = Speaker();
        }, plain: true));
        sound.Icon = Speaker();
        sound.ExpandIcon = true;
        sound.CustomMinimumSize = new Vector2(84, 76);
        Texture2D Speaker() => GameArt.Get(main.Sfx.Muted ? "sound-off" : "sound-on");
        top.Add(Ui.Button(main.Session!.Handle!, () =>
        {
            var box = main.Dialog(Texts.Get("lobby.change_id"));
            var name = box.Add(Ui.Input(Texts.Get("lobby.id_input"), main.Session.Handle!, 12));
            box.Add(Ui.Button(Texts.Get("lobby.save"), async () =>
            {
                if (await main.Session.SetHandleAsync(name.Text)) Show();
            }));
        }, plain: true, size: 24));

        var scroll = main.Screen.Add(new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });
        var list = scroll.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        list.Add(Ui.Text(Texts.Get("lobby.choose_game"), 30));
        var games = list.Add(new GridContainer { Columns = 2 });
        games.AddThemeConstantOverride("h_separation", 16);
        games.AddThemeConstantOverride("v_separation", 22);
        foreach (var game in main.Session.Games)
        {
            var card = games.Add(Ui.Button("", () => CreateDialog(game)));
            card.Name = game.Id;
            card.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            card.CustomMinimumSize = new Vector2(0, 268);
            card.MouseFilter = Control.MouseFilterEnum.Pass; // 카드 위에서도 화면을 밀 수 있게
            Ui.Style(card, Ui.Paper, 36, 14, Colors.White, 5);
            var box = card.Add(new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center });
            box.AddThemeConstantOverride("separation", 4);
            box.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, Control.LayoutPresetMode.Minsize, 12);
            box.Add(Ui.Picture(Ui.GameIcon(game.Id), 160, 160));
            box.Add(Ui.Text(game.Name, 30, center: true)).MouseFilter = Control.MouseFilterEnum.Ignore;
            box.Add(Ui.Text(Texts.Get("lobby.players_range", game.MinPlayers, game.MaxPlayers, game.RealTime ? Texts.Get("lobby.real_time") : ""), 21, Ui.Soft, center: true)).MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        list.Add(Ui.Text(Texts.Get("lobby.sessions"), 30));
        _rooms = list.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        list.Add(new Control { CustomMinimumSize = new Vector2(0, 10) });

        var foot = main.Screen.Add(new HBoxContainer());
        foot.Add(Ui.Text(Texts.Get("lobby.server", main.Server!.GetLeftPart(UriPartial.Authority)), 20));
        foot.Add(Ui.Button(Texts.Get("lobby.change"), main.Connecting.Server, plain: true, size: 22));
        ShowRooms();
        Ui.Run(main.Session.RefreshAsync);
    }

    public void ShowRooms()
    {
        if (!GodotObject.IsInstanceValid(_rooms)) return;
        _rooms!.Clear();
        if (main.Session!.Rooms.Count == 0) _rooms.Add(Ui.Text(Texts.Get("lobby.no_sessions"), 24, null, center: true));
        foreach (var room in main.Session.Rooms)
        {
            var panel = _rooms.Add(new PanelContainer { Name = room.Id });
            panel.AddThemeStyleboxOverride("panel", Ui.Sheet(28, 16));
            var row = panel.Add(new HBoxContainer());
            row.Add(Ui.Picture(Ui.GameIcon(room.Game), 76, 76));
            var text = row.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            text.AddThemeConstantOverride("separation", 2);
            text.Add(Ui.Text(room.Title, 28));
            var mode = room.Mode switch { "password" => Texts.Get("lobby.password"), "invite" => room.Invited ? Texts.Get("lobby.invited") : Texts.Get("lobby.invite"), _ => Texts.Get("lobby.public") };
            text.Add(Ui.Text(Texts.Get("lobby.session_line", mode, room.Host, room.Count, room.Capacity), 21, Ui.Soft));
            if (!room.CanJoin) row.Add(Ui.Text(room.Reason ?? "", 20, Ui.Soft)).HorizontalAlignment = HorizontalAlignment.Right;
            else if (room.Mode == "password") row.Add(Ui.Button(Texts.Get("lobby.join"), () => PasswordDialog(room)));
            else row.Add(Ui.Button(Texts.Get("lobby.join"), () => main.Session.JoinAsync(room.Id)));
        }
    }

    private void PasswordDialog(RoomSummary room)
    {
        var box = main.Dialog(room.Title);
        var password = box.Add(Ui.Input(Texts.Get("lobby.password")));
        box.Add(Ui.Button(Texts.Get("lobby.join"), () => main.Session!.JoinAsync(room.Id, password.Text)));
    }

    private void CreateDialog(GameInfo game)
    {
        var box = main.Dialog(Texts.Get("lobby.create_title", game.Name));
        box.Add(Ui.Picture(Ui.GameIcon(game.Id), 0, 130));
        var title = box.Add(Ui.Input(Texts.Get("lobby.title_input"), max: 30));
        var mode = "public";
        var capacity = Math.Clamp(4, game.MinPlayers, game.MaxPlayers);
        var password = Ui.Input(Texts.Get("lobby.password"), max: 50);
        var invites = Ui.Input(Texts.Get("lobby.invite_ids_native"));

        var modes = box.Add(new HBoxContainer());
        var buttons = new Dictionary<string, Button>();
        void Pick(string next)
        {
            mode = next;
            password.Visible = mode == "password";
            invites.Visible = mode == "invite";
            foreach (var (key, button) in buttons) Ui.Paint(button, key == mode ? Ui.Accent : Colors.White, key == mode ? Colors.White : Ui.Ink);
        }

        foreach (var (key, text) in new[] { ("public", Texts.Get("lobby.anyone")), ("password", Texts.Get("lobby.password")), ("invite", Texts.Get("lobby.invite_by_id")) })
        {
            buttons[key] = modes.Add(Ui.Button(text, () => Pick(key), size: 25));
            buttons[key].SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        }

        box.Add(password);
        box.Add(invites);
        Pick(mode);

        var row = box.Add(new HBoxContainer());
        var count = Ui.Text("", 28, Ui.Ink, center: true);
        void Change(int by)
        {
            capacity = Math.Clamp(capacity + by, game.MinPlayers, game.MaxPlayers);
            count.Text = Texts.Get("lobby.capacity_native", capacity);
        }

        row.Add(Ui.Button("  −  ", () => Change(-1), plain: true));
        row.Add(count);
        row.Add(Ui.Button("  +  ", () => Change(1), plain: true));
        Change(0);

        box.Add(Ui.Button(Texts.Get("lobby.create"), () => main.Session!.CreateAsync(new CreateRoom(game.Id, title.Text, mode, capacity, password.Text,
            invites.Text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).ToList()))));
        if (game.MinPlayers == 1)
        {
            box.Add(Ui.Button(Texts.Get("lobby.play_alone"), async () =>
            {
                if (await main.Session!.CreateAsync(new CreateRoom(game.Id, null, "invite", 1, null, new List<string>()))) await main.Session.CommandAsync("start");
            }, plain: true));
        }

        box.Add(Ui.Text(game.Summary, 25, Ui.Soft));
        box.Add(Ui.Rules(main.Session!.Rules[game.Id]));
    }

    public void ShowInvite(Invite invite)
    {
        if (main.Session!.Room is not null)
        {
            main.Toast(Texts.Get("lobby.invited_by", invite.From, invite.Title));
            return;
        }

        if (main.Session.Games.All(g => g.Name != invite.GameName))
        {
            main.Toast(Texts.Get("lobby.invited_web_only", invite.From, invite.GameName));
            return;
        }

        var box = main.Dialog(Texts.Get("lobby.invited_dialog"));
        box.Add(Ui.Text(Texts.Get("lobby.invited_by_title", invite.From, invite.GameName, invite.Title), 28, Ui.Ink));
        box.Add(Ui.Button(Texts.Get("lobby.join"), () => main.Session.JoinAsync(invite.Id)));
        box.Add(Ui.Button(Texts.Get("lobby.later"), main.Overlay.Clear, plain: true));
    }
}
