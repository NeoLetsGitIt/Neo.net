using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>
/// 화면 흐름: 서버 주소 → 아이디 → 로비 → 대기실 → 게임. 화면은 코드로 만든다 (세로 720 기준, 노치를 피한다).
/// 실행 인자: <c>-- --server=http://localhost:5230 --profile=player1</c> (주면 config.json 대신 쓴다) · 확인용 <c>--auto=…</c> 는 Scenario.
/// </summary>
public partial class Main : Control
{
    private static readonly Dictionary<string, string> Args = ReadArgs()
        .GroupBy(a => a.Split('=')[0]).ToDictionary(g => g.Key, g => g.Last().Contains('=') ? g.Last()[(g.Last().IndexOf('=') + 1)..] : "");

    /// <summary>폰은 실행 인자를 줄 수 없어, 디버그 빌드에서는 설정 파일 폴더의 args.txt (한 줄에 하나) 도 읽는다.</summary>
    private static IEnumerable<string> ReadArgs()
    {
        var file = BoardConfig.Folder.PathJoin("args.txt");
        return OS.IsDebugBuild() && OS.HasFeature("mobile") && FileAccess.FileExists(file)
            ? FileAccess.GetFileAsString(file).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : OS.GetCmdlineUserArgs();
    }

    private readonly MarginContainer _safe = new();
    private readonly VBoxContainer _screen = new();
    private readonly Control _overlay = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly Sfx _sfx = new();
    private readonly Sky _sky = new();
    private Label _toast = null!;
    private Label _offline = null!;
    private Label? _countdown;
    private string _left = "";
    private Uri? _server;
    private BoardSession? _session;
    private VBoxContainer? _rooms;
    private string? _shown; // 지금 보이는 세션 화면 (다시 만들지 정하는 열쇠)
    private bool _resultShown;

    public GameView? Game { get; private set; }

    public BoardSession? Session => _session;

    public override void _Ready()
    {
        Theme = Ui.MakeTheme();
        AddChild(_sky);
        AddChild(_sfx);
        Ui.Clicked += _sfx.Click;
        this.Add(_safe).SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _safe.AddChild(_screen);
        this.Add(_overlay).SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _toast = this.Add(Ui.Text("", 27, Colors.White, center: true));
        _toast.AddThemeStyleboxOverride("normal", Ui.Box(Ui.Ink, 34));
        _toast.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide, LayoutPresetMode.Minsize, 40);
        _toast.GrowVertical = GrowDirection.Begin;
        _toast.Visible = false;
        _offline = this.Add(Ui.Text("다시 연결하는 중…", 22, Ui.Ink, center: true));
        _offline.AddThemeStyleboxOverride("normal", Ui.Box(Ui.Gold, 0, 8));
        _offline.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        _offline.Visible = false;
        GetViewport().SizeChanged += FitSafeArea;
        FitSafeArea();

        _server = BoardConfig.Normalize(Args.GetValueOrDefault("--server")) ?? BoardConfig.Load();
        GD.Print($"[CONFIG] {BoardConfig.Path} → {_server}");
        if (Args.TryGetValue("--auto", out var auto)) Scenario.Start(GetTree(), auto, Args);
        if (_server is null) ServerScreen();
        else Ui.Run(ConnectAsync);
    }

    public override void _ExitTree()
    {
        Ui.Clicked -= _sfx.Click;
        if (_session is { } session) Ui.Run(async () => await session.DisposeAsync());
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationResumed && _session is { } session) Ui.Run(session.WakeAsync);
        if (what == NotificationWMGoBackRequest) Back();
    }

    public override void _Process(double delta)
    {
        if (_countdown is null) return;
        var deadline = _session?.Room?.Play is { Result: null, Deadline: { } at } ? at : 0;
        var left = Math.Ceiling((deadline - _session!.Now) / 1000);
        var text = deadline > 0 && left is >= 0 and <= 120 ? $"{left}초" : "";
        if (text == _left) return;
        _left = _countdown.Text = text;
        _countdown.AddThemeColorOverride("font_color", left <= 5 ? Ui.Bad : Ui.Ink);
    }

    /// <summary>안드로이드 뒤로 가기: 열린 창을 닫고, 세션이면 나가기, 로비면 앱을 끝낸다.</summary>
    private void Back()
    {
        if (_overlay.GetChildCount() > 0) _overlay.Clear();
        else if (_session?.Room is not null) AskLeave();
        else GetTree().Quit();
    }

    private void FitSafeArea()
    {
        var window = DisplayServer.WindowGetSize();
        var safe = OS.HasFeature("mobile") ? DisplayServer.GetDisplaySafeArea() : new Rect2I(Vector2I.Zero, window);
        var scale = window.X > 0 ? GetViewportRect().Size.X / window.X : 1;
        void Margin(string side, int pixels) => _safe.AddThemeConstantOverride("margin_" + side, 24 + (int)(Math.Max(0, pixels) * scale));
        Margin("left", safe.Position.X);
        Margin("top", safe.Position.Y);
        Margin("right", window.X - safe.End.X);
        Margin("bottom", window.Y - safe.End.Y);
    }

    private void NewScreen(string? shown = null, string? game = null)
    {
        _sky.Paint(game);
        _screen.Clear();
        _overlay.Clear();
        _rooms = null;
        _countdown = null;
        _left = "";
        Game = null;
        _shown = shown;
    }

    private void Toast(string text)
    {
        _toast.Text = text;
        _toast.Visible = true;
        _toast.Modulate = Colors.White;
        var tween = _toast.CreateTween();
        tween.TweenInterval(2.4);
        tween.TweenProperty(_toast, "modulate:a", 0, 0.3);
    }

    /// <summary>위쪽에 뜨는 창 (화면 키보드에 가리지 않게).</summary>
    private VBoxContainer Dialog(string title)
    {
        _overlay.Clear();
        var shade = _overlay.Add(new ColorRect { Color = new Color("3a2550a6") });
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel = shade.Add(new PanelContainer());
        panel.AddThemeStyleboxOverride("panel", Ui.Sheet(40, 30));
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide, LayoutPresetMode.Minsize, 30);
        panel.OffsetTop = _safe.GetThemeConstant("margin_top") + 60;
        panel.PivotOffset = new Vector2(GetViewportRect().Size.X / 2 - 30, 200);
        panel.CreateTween().TweenProperty(panel, "scale", Vector2.One, 0.2).From(Vector2.One * 0.85f).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        var box = panel.Add(new VBoxContainer());
        var head = box.Add(new HBoxContainer());
        head.Add(Ui.Text(title, 34, Ui.Ink));
        head.Add(Ui.Button("×", _overlay.Clear, plain: true));
        return box;
    }

    // ───────── 접속 ─────────

    private void ServerScreen()
    {
        NewScreen();
        var page = Welcome();
        page.Add(Ui.Text("접속할 서버 주소를 적으세요.", center: true));
        var address = page.Add(Ui.Input("예: 192.168.0.10:5230", _server?.GetLeftPart(UriPartial.Authority) ?? ""));
        address.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Url;
        var error = Ui.Text("", 25, Ui.Bad, center: true);
        async Task Connect()
        {
            error.Text = "";
            if (BoardConfig.Normalize(address.Text) is not { } server) error.Text = "주소를 다시 확인하세요.";
            else if (!await BoardConfig.CheckAsync(server)) error.Text = $"{server.GetLeftPart(UriPartial.Authority)} 에서 보드게임 서버를 찾지 못했습니다.";
            else if (!BoardConfig.Save(server)) error.Text = $"{BoardConfig.Path} 에 저장하지 못했습니다.";
            else GetTree().ReloadCurrentScene(); // 처음부터 새 주소로
        }

        page.Add(Ui.Button("연결", Connect));
        address.TextSubmitted += _ => Ui.Run(Connect);
        if (_session is not null) page.Add(Ui.Button("취소", () => _ = GetTree().ReloadCurrentScene(), plain: true));
        page.Add(error);
        page.Add(Ui.Text($"이 주소는 설정 파일에 저장됩니다.\n{BoardConfig.Path}", 20, Ui.Soft, center: true));
    }

    /// <summary>동물들이 맞아 주는 첫 화면의 종이 판.</summary>
    private VBoxContainer Welcome()
    {
        _screen.Add(new Control { CustomMinimumSize = new Vector2(0, 60) });
        var friends = _screen.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        friends.AddThemeConstantOverride("separation", 0);
        foreach (var (name, size) in new[] { ("penguin-idle", 160), ("cat-happy", 210), ("rabbit-idle", 160) }) friends.Add(Ui.Picture(GameArt.Get(name, pixels: 420), size, 210));
        var sheet = _screen.Add(new PanelContainer());
        sheet.AddThemeStyleboxOverride("panel", Ui.Sheet(44, 34));
        var page = sheet.Add(new VBoxContainer());
        page.Add(Ui.Text("네오 보드 라이브", 54, center: true));
        return page;
    }

    private async Task ConnectAsync()
    {
        NewScreen();
        _screen.Add(Ui.Text("불러오는 중…", center: true)).SizeFlagsVertical = SizeFlags.ExpandFill;
        var session = _session = new BoardSession(_server!, Args.GetValueOrDefault("--profile", "player"));
        session.Notice += Toast;
        session.RoomChanged += ShowRoom;
        session.RoomsChanged += ShowRooms;
        session.Invited += ShowInvite;
        session.Kicked += () => MessageScreen("다른 곳에서 같은 계정으로 접속해 연결이 끊겼습니다.");
        session.OnlineChanged += () => _offline.Visible = !session.Online && session.Handle is not null;

        var error = await session.SignInAsync();
        if (!IsInsideTree()) return;
        if (error is not null) MessageScreen($"서버에 연결하지 못했습니다.\n{_server!.GetLeftPart(UriPartial.Authority)}\n\n{error}");
        else if (session.Handle is null) HandleScreen();
        else await EnterAsync();
    }

    private void MessageScreen(string text)
    {
        NewScreen();
        _screen.Add(new Control { CustomMinimumSize = new Vector2(0, 100) });
        _screen.Add(Ui.Picture(GameArt.Get("rabbit-sad", pixels: 420), 0, 230));
        _screen.Add(Ui.Text(text, center: true));
        _screen.Add(Ui.Button("다시 시도", () => _ = GetTree().ReloadCurrentScene()));
        _screen.Add(Ui.Button("서버 주소 바꾸기", ServerScreen, plain: true));
    }

    private void HandleScreen()
    {
        NewScreen();
        var page = Welcome();
        page.Add(Ui.Text("다른 사람에게 보일 아이디를 정하세요.\n초대를 받을 때도 씁니다.", center: true));
        var name = page.Add(Ui.Input("아이디 (2~12자)", max: 12));
        async Task Save()
        {
            if (await _session!.SetHandleAsync(name.Text)) await EnterAsync();
        }

        name.TextSubmitted += _ => Ui.Run(Save);
        page.Add(Ui.Button("시작하기", Save));
    }

    private async Task EnterAsync()
    {
        var error = await _session!.ConnectAsync();
        if (error is not null) MessageScreen(error);
        else if (_session.Room is null) LobbyScreen();
    }

    // ───────── 로비 ─────────

    private void LobbyScreen()
    {
        NewScreen("lobby");
        var top = _screen.Add(new HBoxContainer());
        top.Add(Ui.Picture(GameArt.Get("cat-happy"), 84, 84));
        var title = top.Add(Ui.Text("네오 보드 라이브", 40, Colors.White, wrap: false));
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.AddThemeConstantOverride("outline_size", 14);
        title.AddThemeColorOverride("font_outline_color", Ui.Ink);
        Button sound = null!;
        sound = top.Add(Ui.Button("", () =>
        {
            _sfx.Muted = !_sfx.Muted;
            sound.Icon = Speaker();
        }, plain: true));
        sound.Icon = Speaker();
        sound.ExpandIcon = true;
        sound.CustomMinimumSize = new Vector2(84, 76);
        Texture2D Speaker() => GameArt.Get(_sfx.Muted ? "sound-off" : "sound-on");
        top.Add(Ui.Button(_session!.Handle!, () =>
        {
            var box = Dialog("아이디 바꾸기");
            var name = box.Add(Ui.Input("아이디 (2~12자)", _session.Handle!, 12));
            box.Add(Ui.Button("저장", async () =>
            {
                if (await _session.SetHandleAsync(name.Text)) LobbyScreen();
            }));
        }, plain: true, size: 24));

        var scroll = _screen.Add(new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });
        var list = scroll.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        list.Add(Ui.Text("게임을 골라 세션 만들기", 30));
        var games = list.Add(new GridContainer { Columns = 2 });
        games.AddThemeConstantOverride("h_separation", 16);
        games.AddThemeConstantOverride("v_separation", 22);
        foreach (var game in _session.Games)
        {
            var card = games.Add(Ui.Button("", () => CreateDialog(game)));
            card.Name = game.Id;
            card.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            card.CustomMinimumSize = new Vector2(0, 268);
            card.MouseFilter = MouseFilterEnum.Pass; // 카드 위에서도 화면을 밀 수 있게
            Ui.Style(card, Ui.Paper, 36, 14, Colors.White, 5);
            var box = card.Add(new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore, Alignment = BoxContainer.AlignmentMode.Center });
            box.AddThemeConstantOverride("separation", 4);
            box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 12);
            box.Add(Ui.Picture(Ui.GameIcon(game.Id), 160, 160));
            box.Add(Ui.Text(game.Name, 30, center: true)).MouseFilter = MouseFilterEnum.Ignore;
            box.Add(Ui.Text($"{game.MinPlayers}~{game.MaxPlayers}명" + (game.RealTime ? " · 실시간" : ""), 21, Ui.Soft, center: true)).MouseFilter = MouseFilterEnum.Ignore;
        }

        list.Add(Ui.Text("세션 목록", 30));
        _rooms = list.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        list.Add(new Control { CustomMinimumSize = new Vector2(0, 10) });

        var foot = _screen.Add(new HBoxContainer());
        foot.Add(Ui.Text($"서버 {_server!.GetLeftPart(UriPartial.Authority)}", 20));
        foot.Add(Ui.Button("바꾸기", ServerScreen, plain: true, size: 22));
        ShowRooms();
        Ui.Run(_session.RefreshAsync);
    }

    private void ShowRooms()
    {
        if (_rooms is null) return;
        _rooms.Clear();
        if (_session!.Rooms.Count == 0) _rooms.Add(Ui.Text("열린 세션이 없습니다. 위에서 게임을 골라 첫 세션을 만들어 보세요.", 24, null, center: true));
        foreach (var room in _session.Rooms)
        {
            var panel = _rooms.Add(new PanelContainer { Name = room.Id });
            panel.AddThemeStyleboxOverride("panel", Ui.Sheet(28, 16));
            var row = panel.Add(new HBoxContainer());
            row.Add(Ui.Picture(Ui.GameIcon(room.Game), 76, 76));
            var text = row.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            text.AddThemeConstantOverride("separation", 2);
            text.Add(Ui.Text(room.Title, 28));
            var mode = room.Mode switch { "password" => "비밀번호", "invite" => room.Invited ? "초대 받음" : "초대", _ => "공개" };
            text.Add(Ui.Text($"{mode} · 방장 {room.Host} · {room.Count}/{room.Capacity}명", 21, Ui.Soft));
            if (!room.CanJoin) row.Add(Ui.Text(room.Reason ?? "", 20, Ui.Soft)).HorizontalAlignment = HorizontalAlignment.Right;
            else if (room.Mode == "password") row.Add(Ui.Button("참여", () => PasswordDialog(room)));
            else row.Add(Ui.Button("참여", () => _session.JoinAsync(room.Id)));
        }
    }

    private void PasswordDialog(RoomSummary room)
    {
        var box = Dialog(room.Title);
        var password = box.Add(Ui.Input("비밀번호"));
        box.Add(Ui.Button("참여", () => _session!.JoinAsync(room.Id, password.Text)));
    }

    private void CreateDialog(GameInfo game)
    {
        var box = Dialog($"{game.Name} 세션 만들기");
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
            buttons[key].SizeFlagsHorizontal = SizeFlags.ExpandFill;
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

        box.Add(Ui.Button("세션 만들기", () => _session!.CreateAsync(new CreateRoom(game.Id, title.Text, mode, capacity, password.Text,
            invites.Text.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries).ToList()))));
        if (game.MinPlayers == 1)
        {
            box.Add(Ui.Button("혼자 바로 하기", async () =>
            {
                if (await _session!.CreateAsync(new CreateRoom(game.Id, null, "invite", 1, null, new List<string>()))) await _session.CommandAsync("start");
            }, plain: true));
        }

        box.Add(Ui.Text(game.Summary, 25, Ui.Soft));
        box.Add(Ui.Rules(game.Id));
    }

    private void ShowInvite(Invite invite)
    {
        if (_session!.Room is not null)
        {
            Toast($"{invite.From} 님이 “{invite.Title}”에 초대했습니다.");
            return;
        }

        if (_session.Games.All(g => g.Name != invite.GameName))
        {
            Toast($"{invite.From} 님이 {invite.GameName}에 초대했습니다. 이 게임은 웹에서 할 수 있습니다.");
            return;
        }

        var box = Dialog("초대를 받았습니다");
        box.Add(Ui.Text($"{invite.From} 님이 {invite.GameName} “{invite.Title}”에 초대했습니다.", 28, Ui.Ink));
        box.Add(Ui.Button("참여", () => _session.JoinAsync(invite.Id)));
        box.Add(Ui.Button("나중에", _overlay.Clear, plain: true));
    }

    // ───────── 세션 ─────────

    private void ShowRoom()
    {
        if (_session!.Room is not { } room)
        {
            LobbyScreen();
            return;
        }

        var supported = GameView.Has(room.Game.Id);
        if (room.Status == "waiting" || room.Play is null || !supported)
        {
            WaitingScreen(room, supported);
            return;
        }

        var key = $"{room.Id}/{string.Join(",", room.Players.Select(p => p.UserId))}";
        if (_shown != key || Game is null)
        {
            GameScreen(room, key);
        }

        Game!.Show(room, room.Play);
        if (room.Play.Result is null)
        {
            if (_resultShown) _overlay.Clear();
            _resultShown = false;
        }
        else if (!_resultShown)
        {
            _resultShown = true;
            ResultDialog(room, room.Play.Result);
        }
    }

    private void RoomHead(Room room)
    {
        var top = _screen.Add(new HBoxContainer());
        var title = top.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        title.AddThemeConstantOverride("separation", 0);
        title.Add(Ui.Text(room.Title, 30));
        title.Add(Ui.Text(room.Game.Name, 21));
        if (GameView.Has(room.Game.Id)) top.Add(Ui.Button("규칙", () => Dialog(room.Game.Name).Add(Ui.Rules(room.Game.Id)), plain: true, size: 24));
        top.Add(Ui.Button("나가기", AskLeave, plain: true, size: 24));
    }

    private void AskLeave()
    {
        if (_session!.Room is not { Status: "playing" })
        {
            Ui.Run(() => _session.CommandAsync("leave"));
            return;
        }

        var box = Dialog("게임에서 나갈까요?");
        box.Add(Ui.Text("남은 게임은 컴퓨터가 대신 두고, 이 판으로 다시 돌아올 수 없습니다.", 27, Ui.Ink));
        box.Add(Ui.Button("나가기", () => _session.CommandAsync("leave")));
        box.Add(Ui.Button("계속하기", _overlay.Clear, plain: true));
    }

    private void WaitingScreen(Room room, bool supported)
    {
        // 초대할 아이디를 적는 동안 다른 사람이 드나들어도 글이 남게
        var typing = _screen.FindChild("invite", owned: false) as LineEdit;
        var (text, focused) = (typing?.Text ?? "", typing?.HasFocus() ?? false);
        NewScreen("waiting", room.Game.Id);
        _resultShown = false;
        RoomHead(room);
        if (!supported)
        {
            _screen.Add(Ui.Text($"{room.Game.Name}은(는) 아직 이 앱에 없습니다. 웹에서 이어서 하거나 여기서 나갈 수 있습니다.", center: true));
            return;
        }

        _screen.Add(Ui.Picture(Ui.GameIcon(room.Game.Id), 0, 190));
        _screen.Add(Ui.Text(room.Game.Summary, 26, center: true));
        for (var i = 0; i < room.Capacity; i++)
        {
            var player = i < room.Players.Count ? room.Players[i] : null;
            var panel = _screen.Add(new PanelContainer { CustomMinimumSize = new Vector2(0, 88) });
            panel.AddThemeStyleboxOverride("panel", player is null ? Ui.Box(new Color(Colors.White, 0.35f), 28, 16, new Color(Colors.White, 0.7f), 4) : Ui.Sheet(28, 14));
            var row = panel.Add(new HBoxContainer());
            if (player is not null) row.Add(Ui.Avatar(i, player.Connected ? "happy" : "sleep", 64));
            if (player is not null && player.UserId == room.HostId) row.Add(Ui.Picture(GameArt.Get("crown"), 42, 34));
            row.Add(Ui.Text(player is null ? "빈자리"
                : player.Name + (i == room.You ? " (나)" : "") + (player.Connected ? "" : " · 연결 끊김"),
                28, center: player is null));
            if (room.IsHost && player is not null && i != room.You) row.Add(Ui.Button("내보내기", () => _session!.CommandAsync("kick", player.Name), plain: true, size: 22));
        }

        if (room.Mode == "invite")
        {
            _screen.Add(Ui.Text("초대한 사람: " + (room.Invited.Count > 0 ? string.Join(", ", room.Invited) : "없음"), 23));
            if (room.IsHost)
            {
                var row = _screen.Add(new HBoxContainer());
                var handle = row.Add(Ui.Input("초대할 아이디", text));
                handle.Name = "invite";
                handle.CaretColumn = text.Length;
                if (focused) handle.GrabFocus();
                row.Add(Ui.Button("초대", async () =>
                {
                    var name = handle.Text;
                    handle.Text = "";
                    await _session!.CommandAsync("invite", name);
                }));
            }
        }

        var missing = room.Game.MinPlayers - room.Players.Count;
        if (!room.IsHost) _screen.Add(Ui.Text(missing > 0 ? $"{missing}명이 더 와야 합니다." : "방장이 시작하기를 기다리는 중입니다.", center: true));
        else if (missing > 0) _screen.Add(Ui.Button($"{missing}명이 더 와야 합니다", () => { })).Disabled = true;
        else _screen.Add(Ui.Button("게임 시작", () => _session!.CommandAsync("start")));
    }

    private void GameScreen(Room room, string key)
    {
        NewScreen(key, room.Game.Id);
        _resultShown = false;
        RoomHead(room);
        _countdown = Ui.Text("", 26, center: true);
        _countdown.Visible = room.Game.Id != "plane-spin"; // 비행기는 남은 시간이 없다
        var sheet = _screen.Add(new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill });
        sheet.AddThemeStyleboxOverride("panel", Ui.Sheet(36, 16));
        _sky.Cover = sheet;
        var inside = sheet.Add(new VBoxContainer());
        inside.AddThemeConstantOverride("separation", 6);
        inside.Add(_countdown);
        var game = GameView.Create(room.Game.Id);
        (game.Session, game.Sfx, game.OpenDialog, game.CloseDialog) = (_session!, _sfx, Dialog, _overlay.Clear);
        Game = inside.Add(game);
    }

    private void ResultDialog(Room room, GameResult result)
    {
        if (room.Play!.View.TryGetProperty("outcome", out var outcome))
        {
            DrawDialog(room, outcome.Deserialize(BoardJsonContext.Default.ListDrawOutcome)!);
            return;
        }

        var won = result.Winners.Contains(room.You);
        var box = Dialog(won ? "이겼습니다!" : "게임이 끝났습니다");
        _sfx.End(won);
        if (won) _overlay.Add(new Confetti());
        box.Add(Ui.Picture(won ? GameArt.Get("star") : Ui.Animal(room.You, "sad"), 0, 150));
        foreach (var seat in Enumerable.Range(0, room.Players.Count).OrderByDescending(result.Winners.Contains).ThenByDescending(i => result.Scores[i]))
        {
            var winner = result.Winners.Contains(seat);
            var line = box.Add(new PanelContainer());
            line.AddThemeStyleboxOverride("panel", Ui.Box(winner ? Ui.Sun : Colors.White, 26, 14, winner ? Ui.Gold : null, winner ? 3 : 0));
            var row = line.Add(new HBoxContainer());
            row.Add(Ui.Avatar(seat, winner ? "happy" : "sad", 64));
            row.Add(Ui.Text(room.Players[seat].Name, 30));
            if (winner) row.Add(Ui.Picture(GameArt.Get("crown"), 48, 38));
            row.Add(Ui.Text(result.Scores[seat].ToString(), 30, Ui.Accent, wrap: false));
        }

        if (room.IsHost) box.Add(Ui.Button("같은 사람들과 다시", () => _session!.CommandAsync("again")));
        else box.Add(Ui.Text("방장이 다시 열면 대기실로 돌아갑니다.", 23, Ui.Ink));
        box.Add(Ui.Button("나가기", () => _session!.CommandAsync("leave"), plain: true));
    }

    /// <summary>뽑기는 이기고 지는 자리가 아니라 뽑힌 이름을 보여 준다.</summary>
    private void DrawDialog(Room room, List<DrawOutcome> outcome)
    {
        var box = Dialog("결과가 나왔습니다!");
        _sfx.End(true);
        _overlay.Add(new Confetti());
        var many = outcome.Count > 6;
        foreach (var one in outcome)
        {
            var line = box.Add(new PanelContainer());
            line.AddThemeStyleboxOverride("panel", Ui.Box(one.Hit ? Ui.Sun : Colors.White, 26, many ? 8 : 14, one.Hit ? Ui.Gold : null, one.Hit ? 3 : 0));
            var row = line.Add(new HBoxContainer());
            row.Add(Ui.Avatar(one.Entry, one.Hit ? "happy" : "idle", many ? 52 : 64));
            row.Add(Ui.Text(one.Name, 30));
            row.Add(Ui.Text(one.Text, 30, one.Hit ? Ui.Accent : Ui.Soft, wrap: false));
        }

        if (room.IsHost)
        {
            // 대기실을 거치지 않고 바로 한 번 더
            box.Add(Ui.Button("한 번 더 뽑기", async () =>
            {
                if (await _session!.CommandAsync("again")) await _session.CommandAsync("start");
            }));
        }
        else box.Add(Ui.Text("방장이 다시 열면 대기실로 돌아갑니다.", 23, Ui.Ink));
        box.Add(Ui.Button("나가기", () => _session!.CommandAsync("leave"), plain: true));
    }
}
