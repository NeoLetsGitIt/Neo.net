using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>세션 화면: 대기실 · 게임. 서버가 알려 준 세션에 맞춰 무엇을 보일지 정한다.</summary>
public sealed class RoomScreens(Main main)
{
    private readonly ResultDialog _result = new(main);
    private bool _resultShown;

    public void Show()
    {
        if (main.Session!.Room is not { } room)
        {
            main.Lobby.Show();
            return;
        }

        var supported = GameView.Has(room.Game.Id);
        if (room.Status == "waiting" || room.Play is null || !supported)
        {
            Waiting(room, supported);
            return;
        }

        var key = $"{room.Id}/{string.Join(",", room.Players.Select(p => p.UserId))}";
        if (main.Shown != key || main.Game is null)
        {
            Playing(room, key);
        }

        main.Game!.Show(room, room.Play);
        if (room.Play.Result is null)
        {
            if (_resultShown) main.Overlay.Clear();
            _resultShown = false;
        }
        else if (!_resultShown)
        {
            _resultShown = true;
            _result.Show(room, room.Play.Result);
        }
    }

    private void Head(Room room)
    {
        var top = main.Screen.Add(new HBoxContainer());
        var title = top.Add(new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        title.AddThemeConstantOverride("separation", 0);
        title.Add(Ui.Text(room.Title, 30));
        title.Add(Ui.Text(room.Game.Name, 21));
        if (GameView.Has(room.Game.Id)) top.Add(Ui.Button(Texts.Get("room.rules"), () => main.Dialog(room.Game.Name).Add(Ui.Rules(main.Session!.Rules[room.Game.Id])), plain: true, size: 24));
        top.Add(Ui.Button(Texts.Get("room.leave"), AskLeave, plain: true, size: 24));
    }

    public void AskLeave()
    {
        if (main.Session!.Room is not { Status: "playing" })
        {
            Ui.Run(() => main.Session.CommandAsync("leave"));
            return;
        }

        var box = main.Dialog(Texts.Get("room.leave_title"));
        box.Add(Ui.Text(Texts.Get("room.leave_body"), 27, Ui.Ink));
        box.Add(Ui.Button(Texts.Get("room.leave"), () => main.Session.CommandAsync("leave")));
        box.Add(Ui.Button(Texts.Get("room.stay"), main.Overlay.Clear, plain: true));
    }

    private void Waiting(Room room, bool supported)
    {
        // 초대할 아이디를 적는 동안 다른 사람이 드나들어도 글이 남게
        var typing = main.Screen.FindChild("invite", owned: false) as LineEdit;
        var (text, focused) = (typing?.Text ?? "", typing?.HasFocus() ?? false);
        main.NewScreen("waiting", room.Game.Id);
        _resultShown = false;
        Head(room);
        if (!supported)
        {
            main.Screen.Add(Ui.Text(Texts.Get("room.not_in_app", room.Game.Name), center: true));
            return;
        }

        main.Screen.Add(Ui.Picture(Ui.GameIcon(room.Game.Id), 0, 190));
        main.Screen.Add(Ui.Text(room.Game.Summary, 26, center: true));
        for (var i = 0; i < room.Capacity; i++)
        {
            var player = i < room.Players.Count ? room.Players[i] : null;
            var panel = main.Screen.Add(new PanelContainer { CustomMinimumSize = new Vector2(0, 88) });
            panel.AddThemeStyleboxOverride("panel", player is null ? Ui.Box(new Color(Colors.White, 0.35f), 28, 16, new Color(Colors.White, 0.7f), 4) : Ui.Sheet(28, 14));
            var row = panel.Add(new HBoxContainer());
            if (player is not null) row.Add(Ui.Avatar(i, player.Connected ? "happy" : "sleep", 64));
            if (player is not null && player.UserId == room.HostId) row.Add(Ui.Picture(GameArt.Get("crown"), 42, 34));
            row.Add(Ui.Text(player is null ? Texts.Get("room.empty_seat")
                : player.Name + (i == room.You ? Texts.Get("room.me_mark") : "") + (player.Connected ? "" : Texts.Get("room.offline_tag")),
                28, center: player is null));
            if (room.IsHost && player is not null && i != room.You) row.Add(Ui.Button(Texts.Get("room.kick"), () => main.Session!.CommandAsync("kick", player.Name), plain: true, size: 22));
        }

        if (room.Mode == "invite")
        {
            main.Screen.Add(Ui.Text(Texts.Get("room.invited_list", room.Invited.Count > 0 ? string.Join(", ", room.Invited) : Texts.Get("room.nobody")), 23));
            if (room.IsHost)
            {
                var row = main.Screen.Add(new HBoxContainer());
                var handle = row.Add(Ui.Input(Texts.Get("room.invite_id"), text));
                handle.Name = "invite";
                handle.CaretColumn = text.Length;
                if (focused) handle.GrabFocus();
                row.Add(Ui.Button(Texts.Get("room.invite"), async () =>
                {
                    var name = handle.Text;
                    handle.Text = "";
                    await main.Session!.CommandAsync("invite", name);
                }));
            }
        }

        var missing = room.Game.MinPlayers - room.Players.Count;
        if (!room.IsHost) main.Screen.Add(Ui.Text(missing > 0 ? Texts.Get("room.more_needed_native", missing) : Texts.Get("room.waiting_host"), center: true));
        else if (missing > 0) main.Screen.Add(Ui.Button(Texts.Get("room.more_needed", missing), () => { })).Disabled = true;
        else main.Screen.Add(Ui.Button(Texts.Get("room.start"), () => main.Session!.CommandAsync("start")));
    }

    private void Playing(Room room, string key)
    {
        main.NewScreen(key, room.Game.Id);
        _resultShown = false;
        Head(room);
        main.Countdown = Ui.Text("", 26, center: true);
        main.Countdown.Visible = room.Game.Id != "plane-spin"; // 비행기는 남은 시간이 없다
        var sheet = main.Screen.Add(new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill });
        sheet.AddThemeStyleboxOverride("panel", Ui.Sheet(36, 16));
        main.Sky.Cover = sheet;
        var inside = sheet.Add(new VBoxContainer());
        inside.AddThemeConstantOverride("separation", 6);
        inside.Add(main.Countdown);
        var game = GameView.Create(room.Game.Id);
        (game.Session, game.Sfx, game.OpenDialog, game.CloseDialog) = (main.Session!, main.Sfx, main.Dialog, main.Overlay.Clear);
        main.Game = inside.Add(game);
    }
}
