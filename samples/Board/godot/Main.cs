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
    internal readonly VBoxContainer Screen = new();
    internal readonly Control Overlay = new() { MouseFilter = MouseFilterEnum.Ignore };
    internal readonly Sfx Sfx = new();
    internal readonly Sky Sky = new();
    private Label _toast = null!;
    private Label _offline = null!;
    internal Label? Countdown;
    private string _left = "";
    internal Uri? Server;
    internal string? Shown; // 지금 보이는 세션 화면 (다시 만들지 정하는 열쇠)

    public GameView? Game { get; internal set; }

    public BoardSession? Session { get; private set; }

    internal ConnectScreens Connecting { get; }

    internal LobbyScreen Lobby { get; }

    internal RoomScreens Rooms { get; }

    public Main() => (Connecting, Lobby, Rooms) = (new ConnectScreens(this), new LobbyScreen(this), new RoomScreens(this));

    public override void _Ready()
    {
        Theme = Ui.MakeTheme();
        AddChild(Sky);
        AddChild(Sfx);
        Ui.Clicked += Sfx.Click;
        this.Add(_safe).SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _safe.AddChild(Screen);
        this.Add(Overlay).SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _toast = this.Add(Ui.Text("", 27, Colors.White, center: true));
        _toast.AddThemeStyleboxOverride("normal", Ui.Box(Ui.Ink, 34));
        _toast.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide, LayoutPresetMode.Minsize, 40);
        _toast.GrowVertical = GrowDirection.Begin;
        _toast.Visible = false;
        _offline = this.Add(Ui.Text(Texts.Get("app.reconnecting"), 22, Ui.Ink, center: true));
        _offline.AddThemeStyleboxOverride("normal", Ui.Box(Ui.Gold, 0, 8));
        _offline.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        _offline.Visible = false;
        GetViewport().SizeChanged += FitSafeArea;
        FitSafeArea();

        Server = BoardConfig.Normalize(Args.GetValueOrDefault("--server")) ?? BoardConfig.Load();
        GD.Print($"[CONFIG] {BoardConfig.Path} → {Server}");
        if (Args.TryGetValue("--auto", out var auto)) Scenario.Start(GetTree(), auto, Args);
        if (Server is null) Connecting.Server();
        else Ui.Run(ConnectAsync);
    }

    public override void _ExitTree()
    {
        Ui.Clicked -= Sfx.Click;
        if (Session is { } session) Ui.Run(async () => await session.DisposeAsync());
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationResumed && Session is { } session) Ui.Run(session.WakeAsync);
        if (what == NotificationWMGoBackRequest) Back();
    }

    public override void _Process(double delta)
    {
        if (Countdown is null) return;
        var deadline = Session?.Room?.Play is { Result: null, Deadline: { } at } ? at : 0;
        var left = Math.Ceiling((deadline - Session!.Now) / 1000);
        var text = deadline > 0 && left is >= 0 and <= 120 ? Texts.Get("app.seconds", left) : "";
        if (text == _left) return;
        _left = Countdown.Text = text;
        Countdown.AddThemeColorOverride("font_color", left <= 5 ? Ui.Bad : Ui.Ink);
    }

    /// <summary>안드로이드 뒤로 가기: 열린 창을 닫고, 세션이면 나가기, 로비면 앱을 끝낸다.</summary>
    private void Back()
    {
        if (Overlay.GetChildCount() > 0) Overlay.Clear();
        else if (Session?.Room is not null) Rooms.AskLeave();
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

    internal void NewScreen(string? shown = null, string? game = null)
    {
        Sky.Paint(game);
        Screen.Clear();
        Overlay.Clear();
        Countdown = null;
        _left = "";
        Game = null;
        Shown = shown;
    }

    internal void Toast(string text)
    {
        _toast.Text = text;
        _toast.Visible = true;
        _toast.Modulate = Colors.White;
        var tween = _toast.CreateTween();
        tween.TweenInterval(2.4);
        tween.TweenProperty(_toast, "modulate:a", 0, 0.3);
    }

    /// <summary>위쪽에 뜨는 창 (화면 키보드에 가리지 않게).</summary>
    internal VBoxContainer Dialog(string title)
    {
        Overlay.Clear();
        var shade = Overlay.Add(new ColorRect { Color = new Color("3a2550a6") });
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
        head.Add(Ui.Button("×", Overlay.Clear, plain: true));
        return box;
    }

    // ───────── 접속 ─────────

    private async Task ConnectAsync()
    {
        NewScreen();
        Screen.Add(Ui.Text(Texts.Get("app.loading"), center: true)).SizeFlagsVertical = SizeFlags.ExpandFill;
        var session = Session = new BoardSession(Server!, Args.GetValueOrDefault("--profile", "player"));
        session.Notice += Toast;
        session.RoomChanged += Rooms.Show;
        session.RoomsChanged += Lobby.ShowRooms;
        session.Invited += Lobby.ShowInvite;
        session.Kicked += () => Connecting.Message(Texts.Get("app.replaced"));
        session.OnlineChanged += () => _offline.Visible = !session.Online && session.Handle is not null;

        var error = await session.SignInAsync();
        if (!IsInsideTree()) return;
        if (error is not null) Connecting.Message(Texts.Get("app.connect_failed", Server!.GetLeftPart(UriPartial.Authority), error));
        else if (session.Handle is null) Connecting.Handle();
        else await EnterAsync();
    }

    internal async Task EnterAsync()
    {
        var error = await Session!.ConnectAsync();
        if (error is not null) Connecting.Message(error);
        else if (Session.Room is null) Lobby.Show();
    }
}
