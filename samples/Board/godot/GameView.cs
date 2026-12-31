using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>한 게임의 화면. 판이 시작될 때 만들고 상태가 올 때마다 <see cref="Show"/>.</summary>
public abstract partial class GameView : VBoxContainer
{
    private static readonly Dictionary<string, Func<GameView>> Views = new()
    {
        ["tile-rummy"] = () => new TileRummyView(),
        ["fruit-bell"] = () => new FruitBellView(),
        ["gem-merchant"] = () => new GemMerchantView(),
        ["secret-code"] = () => new SecretCodeView(),
        ["color-cards"] = () => new ColorCardsView(),
        ["plane-spin"] = () => new PlaneSpinView(),
        ["bug-chase"] = () => new BugChaseView(),
        ["dice-casino"] = () => new DiceCasinoView(),
        ["wild-shootout"] = () => new WildShootoutView(),
        ["castle-roads"] = () => new CastleRoadsView(),
        ["world-estate"] = () => new WorldEstateView(),
        ["island-village"] = () => new IslandVillageView(),
        ["corner-blocks"] = () => new CornerBlocksView(),
        ["chess"] = () => new ChessView(),
        ["janggi"] = () => new JanggiView(),
        ["go"] = () => new GoView(),
        ["sudoku"] = () => new SudokuView(),
        ["parking-escape"] = () => new ParkingEscapeView(),
        ["pinball-draw"] = () => new PinballDrawView(),
        ["ladder-draw"] = () => new LadderDrawView(),
    };

    /// <summary>이 앱에 화면이 있는 게임인지 (서버에 새 게임이 먼저 생길 수 있다).</summary>
    public static bool Has(string game) => Views.ContainsKey(game);

    public static GameView Create(string game) => Views[game]();

    public BoardSession Session { get; set; } = null!;

    public Sfx Sfx { get; set; } = null!;

    /// <summary>위에 뜨는 창을 열고 닫는다 (Main 이 준다).</summary>
    public Func<string, VBoxContainer> OpenDialog { get; set; } = null!;

    public Action CloseDialog { get; set; } = null!;

    public abstract void Show(Room room, Play play);

    /// <summary>확인용(Scenario): 사람 대신 할 일이 있으면 한다. 매 프레임 불린다.</summary>
    public abstract void AutoPlay();

    /// <summary>시작한 누르기가 모두 끝났는지 (확인용).</summary>
    public virtual bool Settled => true;
}

/// <summary>
/// 카드 · 타일 게임의 공통 틀: 위(사람들) · 가운데(판, 넘치면 밀어 본다) · 아래(할 일과 손패)를 상태가 올 때마다 새로 그린다.
/// 누르고 있는 동안에는 다시 그리지 않아 손가락 아래의 단추가 사라지지 않는다.
/// </summary>
public abstract partial class TableView : GameView
{
    private Label _log = null!;
    private VBoxContainer? _dialog;
    private string _moment = "";
    private bool _stale;
    private double _nextAuto;
    private readonly Queue<(Func<Control?> Find, Vector2? At)> _taps = new();

    protected Room Room { get; private set; } = null!;

    protected Play Play { get; private set; } = null!;

    protected int You => Room.You;

    protected bool Over => Play.Result is not null;

    /// <summary>지금 내가 할 일이 있다.</summary>
    protected bool Mine { get; private set; }

    /// <summary>보낸 행동의 답을 기다리는 중.</summary>
    protected bool Busy { get; private set; }

    protected VBoxContainer Top { get; private set; } = null!;

    protected VBoxContainer Middle { get; private set; } = null!;

    protected VBoxContainer Bottom { get; private set; } = null!;

    public override void _Ready()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("separation", 10);
        Top = this.Add(new VBoxContainer());
        Top.AddThemeConstantOverride("separation", 8);
        if (MakeBoard() is { } board)
        {
            board.SizeFlagsVertical = SizeFlags.ExpandFill;
            AddChild(board);
            Middle = this.Add(new VBoxContainer());
        }
        else
        {
            var scroll = this.Add(new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled });
            Middle = scroll.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill });
        }

        _log = this.Add(Ui.Text("", 20, Ui.Soft, center: true));
        Bottom = this.Add(new VBoxContainer());
        Bottom.AddThemeConstantOverride("separation", 10);
    }

    public sealed override void Show(Room room, Play play)
    {
        var first = Play is null;
        Room = room;
        Play = play;
        var mine = play.Result is null && play.Waiting.Contains(room.You);
        Read(play, first);
        if (mine && !Mine) Sfx.Turn();
        Mine = mine;
        var moment = Moment();
        if (moment != _moment)
        {
            // 고르던 것은 상황이 바뀌면 버린다
            _moment = moment;
            if (_dialog is not null && IsInstanceValid(_dialog) && _dialog.IsInsideTree()) CloseDialog();
            _dialog = null;
            Reset();
        }

        _log.Text = string.Join("\n", play.Log.TakeLast(2));
        Redraw();
    }

    public override void _Process(double delta)
    {
        if (_stale && !Input.IsMouseButtonPressed(MouseButton.Left)) Redraw();
    }

    public sealed override bool Settled => _taps.Count == 0 && !Busy;

    public sealed override void AutoPlay()
    {
        if (Play is null || Over || Busy || !Mine || _taps.Count > 0 || Session.Now < _nextAuto) return;
        _nextAuto = Session.Now + 200;
        Auto();
    }

    /// <summary>스크롤 대신 쓸 판 (직접 그리는 게임).</summary>
    protected virtual Control? MakeBoard() => null;

    /// <summary>상태를 읽고, 달라진 것에 맞춰 소리를 낸다.</summary>
    protected abstract void Read(Play play, bool first);

    /// <summary>같은 상황인지 가리는 열쇠 — 바뀌면 <see cref="Reset"/>.</summary>
    protected virtual string Moment() => $"{Mine}/{string.Join(",", Play.Waiting)}";

    protected virtual void Reset()
    {
    }

    /// <summary>Top · Middle · Bottom 을 채운다 (비워진 채로 불린다).</summary>
    protected abstract void Build();

    protected abstract void Auto();

    protected void Redraw()
    {
        _stale = Input.IsMouseButtonPressed(MouseButton.Left);
        if (_stale) return;
        Top.Clear();
        Middle.Clear();
        Bottom.Clear();
        Build();
    }

    protected async Task<bool> Send(string type, params (string Name, JsonNode? Value)[] fields)
    {
        if (Busy) return false;
        Busy = true;
        try
        {
            return await Session.ActAsync(type, fields);
        }
        finally
        {
            Busy = false;
        }
    }

    protected VBoxContainer Ask(string title) => _dialog = OpenDialog(title);

    /// <summary>창에서 하나를 골랐다: 닫고 보낸다.</summary>
    protected Task<bool> Answer(string type, params (string, JsonNode?)[] fields)
    {
        CloseDialog();
        return Send(type, fields);
    }

    protected string Who(int seat) => Room.Players[seat].Name;

    protected string WaitingFor() => Over ? "" : Texts.Get("common.turn_of", string.Join(", ", Play.Waiting.Select(Who)));

    /// <summary>사람마다 이름과 한 줄 — 차례인 사람은 금색 테두리.</summary>
    protected void People(Func<int, string> about)
    {
        var row = Top.Add(Flow(8));
        for (var i = 0; i < Room.Players.Count; i++)
        {
            var now = !Over && Play.Waiting.Contains(i);
            var chip = row.Add(Panel(now ? Ui.Sun : Ui.Lilac, 34, 8, now ? Ui.Gold : Ui.Lilac, 3));
            var box = chip.Add(new HBoxContainer());
            box.AddThemeConstantOverride("separation", 8);
            var winners = Play.Result?.Winners;
            var avatar = box.Add(Ui.Avatar(i, winners is null ? Room.Players[i].Away ? "sleep" : "idle" : winners.Contains(i) ? "happy" : "sad", 50));
            if (now) Hop(avatar);
            var text = box.Add(new VBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
            text.AddThemeConstantOverride("separation", -4);
            text.Add(Ui.Text(i == You ? Texts.Get("common.me") : Who(i), 20, Ui.Soft, wrap: false));
            text.Add(Ui.Text(about(i) + " ", 22, wrap: false));
        }
    }

    /// <summary>차례인 사람의 얼굴이 통통 뛴다.</summary>
    protected static void Hop(Control face)
    {
        var inner = face.GetChild<Control>(0);
        face.TreeEntered += Start;
        if (face.IsInsideTree()) Start();
        void Start()
        {
            var tween = inner.CreateTween().SetLoops(4); // 계속 뛰면 화면을 쉬지 않고 다시 그려 배터리를 쓴다
            tween.TweenProperty(inner, "scale", new Vector2(1.12f, 0.94f), 0.28).SetTrans(Tween.TransitionType.Sine);
            tween.TweenProperty(inner, "scale", new Vector2(0.98f, 1.1f), 0.28).SetTrans(Tween.TransitionType.Sine);
            tween.TweenProperty(inner, "scale", Vector2.One, 0.2);
        }
    }

    protected Label Hint(string text, bool alert = false)
    {
        var hint = Bottom.Add(Ui.Text(text, 25, alert ? Ui.Bad : Ui.Soft, center: true));
        hint.CustomMinimumSize = new Vector2(0, 40);
        return hint;
    }

    protected static HFlowContainer Flow(int gap = 10)
    {
        var flow = new HFlowContainer { Alignment = FlowContainer.AlignmentMode.Center };
        flow.AddThemeConstantOverride("h_separation", gap);
        flow.AddThemeConstantOverride("v_separation", gap);
        return flow;
    }

    protected static PanelContainer Panel(Color color, int radius = 12, int pad = 12, Color? border = null, int width = 0)
    {
        var panel = new PanelContainer { MouseFilter = MouseFilterEnum.Pass };
        panel.AddThemeStyleboxOverride("panel", Ui.Box(color, radius, pad, border, width));
        return panel;
    }

    /// <summary>카드 · 타일처럼 생긴 단추. 못 누를 때도 색이 그대로다.</summary>
    protected static Button Face(string id, Vector2 size, Color color, Action? pressed, Color? border = null, int radius = 12, int width = 4)
    {
        var face = new Button { CustomMinimumSize = size, FocusMode = FocusModeEnum.None, Disabled = pressed is null, MouseFilter = MouseFilterEnum.Pass };
        face.SetMeta("id", id);
        if (color.A > 0) Ui.Style(face, color, radius, 4, border, border is null ? 0 : width, gray: false);
        else foreach (var name in new[] { "normal", "hover", "disabled", "pressed" }) face.AddThemeStyleboxOverride(name, Ui.Box(color, radius, 4, border, border is null ? 0 : width));
        if (pressed is not null) face.Pressed += pressed;
        return face;
    }

    /// <summary>단추 안을 꽉 채우는 그림이나 글 (누르기는 단추가 받는다).</summary>
    protected static T Fill<T>(Control parent, T child, int margin = 0) where T : Control
    {
        parent.AddChild(child);
        child.MouseFilter = MouseFilterEnum.Ignore;
        child.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, margin);
        return child;
    }

    /// <summary>안쪽 그림과 글이 누르기와 밀기를 가로채지 않게.</summary>
    protected static void Quiet(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child is Control control) control.MouseFilter = MouseFilterEnum.Ignore;
            Quiet(child);
        }
    }

    /// <summary>새로 놓인 것이 톡 튀어나온다.</summary>
    protected static void Pop(Control control, float from = 0.5f)
    {
        control.PivotOffset = control.CustomMinimumSize / 2;
        control.TreeEntered += Start;
        if (control.IsInsideTree()) Start();
        void Start()
        {
            control.Scale = Vector2.One * from;
            control.CreateTween().TweenProperty(control, "scale", Vector2.One, 0.22).From(Vector2.One * from).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
        }
    }

    // ───────── 확인용 (Scenario) ─────────

    /// <summary>보이는 단추들 가운데 이 번호(또는 글)로 시작하는 것.</summary>
    protected List<Button> Buttons(string id) => GetTree().CurrentScene.FindChildren("*", "Button", owned: false).Cast<Button>()
        .Where(b => !b.Disabled && b.IsVisibleInTree() && (b.HasMeta("id") ? b.GetMeta("id").AsString() : b.Text).StartsWith(id, StringComparison.Ordinal)).ToList();

    /// <summary>단추를 진짜 입력으로 누른다: 화면 위치를 눌렀다 떼므로 가려진 단추는 눌리지 않는다. 차례로 하나씩 (앞의 것이 화면을 바꾼 뒤 찾는다).</summary>
    protected bool Press(string id)
    {
        if (_taps.Count == 0 && Buttons(id).Count == 0) return false;
        Enqueue(() => Buttons(id) is { Count: > 0 } found ? found[Random.Shared.Next(found.Count)] : null, null);
        return true;
    }

    protected void Tap(Control board, Vector2 at) => Enqueue(() => board, at);

    private void Enqueue(Func<Control?> find, Vector2? at)
    {
        _taps.Enqueue((find, at));
        if (_taps.Count == 1) Ui.Run(TapAsync);
    }

    private async Task TapAsync()
    {
        while (_taps.TryPeek(out var tap))
        {
            await Frames(2);
            if (!IsInsideTree()) return;
            if (tap.Find() is { } control)
            {
                for (var up = control.GetParent(); up is not null; up = up.GetParent()) if (up is ScrollContainer scroll) scroll.EnsureControlVisible(control);
                await Frames(2);
                if (IsInstanceValid(control) && control.IsInsideTree())
                {
                    var at = control.GetViewport().GetFinalTransform() * control.GetGlobalTransformWithCanvas() * (tap.At ?? control.Size / 2);
                    foreach (var pressed in new[] { true, false })
                    {
                        var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = at, GlobalPosition = at, ButtonMask = pressed ? MouseButtonMask.Left : 0 };
                        if (DisplayServer.GetName() == "headless") GetTree().Root.PushInput(press); // 창이 없으면 입력이 창까지 오지 않는다
                        else Input.ParseInputEvent(press);
                        await Frames(2);
                        if (!IsInsideTree()) return;
                    }
                }
            }

            _taps.Dequeue();
        }
    }

    private async Task Frames(int count)
    {
        for (var i = 0; i < count; i++) await ToSignal(Engine.GetMainLoop(), SceneTree.SignalName.ProcessFrame);
    }
}
