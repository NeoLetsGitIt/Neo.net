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
        var title = top.Add(Ui.Text("네오 보드 라이브", 40, Colors.White, wrap: false));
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
            var box = main.Dialog("아이디 바꾸기");
            var name = box.Add(Ui.Input("아이디 (2~12자)", main.Session.Handle!, 12));
            box.Add(Ui.Button("저장", async () =>
            {
                if (await main.Session.SetHandleAsync(name.Text)) Show();
            }));
        }, plain: true, size: 24));

        var scroll = main.Screen.Add(new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });
        var list = scroll.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        list.Add(Ui.Text("게임을 골라 세션 만들기", 30));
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
            box.Add(Ui.Text($"{game.MinPlayers}~{game.MaxPlayers}명" + (game.RealTime ? " · 실시간" : ""), 21, Ui.Soft, center: true)).MouseFilter = Control.MouseFilterEnum.Ignore;
        }

        list.Add(Ui.Text("세션 목록", 30));
        _rooms = list.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        list.Add(new Control { CustomMinimumSize = new Vector2(0, 10) });

        var foot = main.Screen.Add(new HBoxContainer());
        foot.Add(Ui.Text($"서버 {main.Server!.GetLeftPart(UriPartial.Authority)}", 20));
        foot.Add(Ui.Button("바꾸기", main.Connecting.Server, plain: true, size: 22));
        ShowRooms();
        Ui.Run(main.Session.RefreshAsync);
    }

    public void ShowRooms()
    {
        if (!GodotObject.IsInstanceValid(_rooms)) return;
        _rooms!.Clear();
        if (main.Session!.Rooms.Count == 0) _rooms.Add(Ui.Text("열린 세션이 없습니다. 위에서 게임을 골라 첫 세션을 만들어 보세요.", 24, null, center: true));
        foreach (var room in main.Session.Rooms)
        {
            var panel = _rooms.Add(new PanelContainer { Name = room.Id });
            panel.AddThemeStyleboxOverride("panel", Ui.Sheet(28, 16));
            var row = panel.Add(new HBoxContainer());
            row.Add(Ui.Picture(Ui.GameIcon(room.Game), 76, 76));
            var text = row.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            text.AddThemeConstantOverride("separation", 2);
            text.Add(Ui.Text(room.Title, 28));
            var mode = room.Mode switch { "password" => "비밀번호", "invite" => room.Invited ? "초대 받음" : "초대", _ => "공개" };
            text.Add(Ui.Text($"{mode} · 방장 {room.Host} · {room.Count}/{room.Capacity}명", 21, Ui.Soft));
            if (!room.CanJoin) row.Add(Ui.Text(room.Reason ?? "", 20, Ui.Soft)).HorizontalAlignment = HorizontalAlignment.Right;
            else if (room.Mode == "password") row.Add(Ui.Button("참여", () => PasswordDialog(room)));
            else row.Add(Ui.Button("참여", () => main.Session.JoinAsync(room.Id)));
        }
    }

    private void PasswordDialog(RoomSummary room)
    {
        var box = main.Dialog(room.Title);
        var password = box.Add(Ui.Input("비밀번호"));
        box.Add(Ui.Button("참여", () => main.Session!.JoinAsync(room.Id, password.Text)));
    }

    private void CreateDialog(GameInfo game)
    {
        var box = main.Dialog($"{game.Name} 세션 만들기");
        box.Add(Ui.Picture(Ui.GameIcon(game.Id), 0, 130));
        var title = box.Add(Ui.Input("제목 (비워 두면 자동)", max: 30));
        var mode = "public";
        var capacity = Math.Clamp(4, game.MinPlayers, game.MaxPlayers);
        var password = Ui.Input("비밀번호", max: 50);
        var invites = Ui.Input("초대할 아이디 (띄어쓰기로 여러 명)");

        var modes = box.Add(new HBoxContainer());
        var buttons = new Dictionary<string, Button>();
        void Pick(string next)
        {
            mode = next;
            password.Visible = mode == "password";
            invites.Visible = mode == "invite";
            foreach (var (key, button) in buttons) Ui.Paint(button, key == mode ? Ui.Accent : Colors.White, key == mode ? Colors.White : Ui.Ink);
        }

        foreach (var (key, text) in new[] { ("public", "아무나"), ("password", "비밀번호"), ("invite", "아이디 초대") })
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
            count.Text = $"최대 인원 {capacity}명";
        }

        row.Add(Ui.Button("  −  ", () => Change(-1), plain: true));
        row.Add(count);
        row.Add(Ui.Button("  +  ", () => Change(1), plain: true));
        Change(0);

        box.Add(Ui.Button("세션 만들기", () => main.Session!.CreateAsync(new CreateRoom(game.Id, title.Text, mode, capacity, password.Text,
            invites.Text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).ToList()))));
        if (game.MinPlayers == 1)
        {
            box.Add(Ui.Button("혼자 바로 하기", async () =>
            {
                if (await main.Session!.CreateAsync(new CreateRoom(game.Id, null, "invite", 1, null, new List<string>()))) await main.Session.CommandAsync("start");
            }, plain: true));
        }

        box.Add(Ui.Text(game.Summary, 25, Ui.Soft));
        box.Add(Ui.Rules(game.Id));
    }

    public void ShowInvite(Invite invite)
    {
        if (main.Session!.Room is not null)
        {
            main.Toast($"{invite.From} 님이 “{invite.Title}”에 초대했습니다.");
            return;
        }

        if (main.Session.Games.All(g => g.Name != invite.GameName))
        {
            main.Toast($"{invite.From} 님이 {invite.GameName}에 초대했습니다. 이 게임은 웹에서 할 수 있습니다.");
            return;
        }

        var box = main.Dialog("초대를 받았습니다");
        box.Add(Ui.Text($"{invite.From} 님이 {invite.GameName} “{invite.Title}”에 초대했습니다.", 28, Ui.Ink));
        box.Add(Ui.Button("참여", () => main.Session.JoinAsync(invite.Id)));
        box.Add(Ui.Button("나중에", main.Overlay.Clear, plain: true));
    }
}
