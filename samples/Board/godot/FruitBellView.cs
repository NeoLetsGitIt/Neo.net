using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>과일 종치기: 카드는 뒤집히며 나오고, 종은 누르는 순간(손을 뗄 때가 아니라) 보낸다.</summary>
public partial class FruitBellView : GameView
{
    private static readonly string[] Fruits =
    {
        "<path d='M0 9 C-11 2 -9 -8 0 -6 C9 -8 11 2 0 9 Z' fill='#d93a45'/><path d='M-5 -7 L0 -4 L5 -7 L2 -10 L0 -8 L-2 -10 Z' fill='#3f9b4b'/><path d='M-3 -1 v1 M3 -1 v1 M0 3 v1' stroke='#ffe08a' stroke-width='1.3'/>",
        "<path d='M-9 -5 C-7 6 3 10 10 3 C5 4 -2 2 -5 -7 Z' fill='#f2c230' stroke='#b88a10' stroke-width='0.8'/><path d='M-9 -5 L-7.5 -9 L-5 -7 Z' fill='#7a5a18'/>",
        "<circle r='8' cy='1' fill='#7446b0'/><path d='M0 -6 C2 -2 2 4 0 8' stroke='#55308a' stroke-width='1.2' fill='none'/><path d='M0 -7 C2 -12 7 -11 8 -9 C5 -7 2 -6 0 -7 Z' fill='#3f9b4b'/>",
        "<circle r='8.5' fill='#5fae3a'/><circle r='6.5' fill='#d9f0b4'/><path d='M0 -6 V6 M-5.5 -3 L5.5 3 M-5.5 3 L5.5 -3' stroke='#5fae3a' stroke-width='1.3'/>",
    };

    private static readonly (int X, int Y)[][] Spots =
    {
        new[] { (30, 45) },
        new[] { (30, 26), (30, 64) },
        new[] { (30, 20), (30, 45), (30, 70) },
        new[] { (18, 26), (42, 26), (18, 64), (42, 64) },
        new[] { (17, 22), (43, 22), (30, 45), (17, 68), (43, 68) },
    };

    private readonly List<(PanelContainer Panel, TextureRect Card, Label Count)> _seats = new();
    private Label _message = null!;
    private Button _flip = null!;
    private Button _bell = null!;
    private TextureRect _bellPicture = null!;
    private GridContainer _grid = null!;
    private FruitBellState? _state;
    private bool _alive;
    private bool _mine;
    private double _nextAuto;

    public override void _Ready()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill;
        var center = this.Add(new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill });
        _grid = center.Add(new GridContainer());
        _grid.AddThemeConstantOverride("h_separation", 14);
        _grid.AddThemeConstantOverride("v_separation", 14);
        _message = this.Add(Ui.Text("", 30, Ui.Soft, center: true));
        _message.CustomMinimumSize = new Vector2(0, 84);

        var row = this.Add(new HBoxContainer());
        _flip = row.Add(Ui.Button("카드 뒤집기", () => Ui.Run(() => Session.ActAsync(new GameAction("flip"))), size: 32));
        _flip.CustomMinimumSize = new Vector2(250, 250);
        _bell = row.Add(new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 250), TooltipText = "종" });
        Ui.Paint(_bell, Ui.FeltLight, Ui.Paper);
        _bellPicture = _bell.Add(Ui.Picture(Ui.Svg("0 0 100 80",
            "<path d='M12 62 a38 38 0 0 1 76 0 z' fill='#f0b92f' stroke='#a87b12' stroke-width='2'/><path d='M24 56 a28 28 0 0 1 18 -24' stroke='#ffffff' stroke-opacity='0.6' stroke-width='5' fill='none'/><rect x='6' y='62' width='88' height='11' rx='5' fill='#7a5a18'/><circle cx='50' cy='20' r='7' fill='#7a5a18'/>", 5), 0, 0));
        _bellPicture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, 14);
        _bell.ButtonDown += Ring;
    }

    public override void Show(Room room, Play play)
    {
        var next = BoardSession.View(play, BoardJsonContext.Default.FruitBellState);
        if (_seats.Count == 0) Seat(room);
        var before = _state;
        _state = next;
        _alive = play.Result is null && !next.Out[room.You];
        var mine = _mine = _alive && next.Turn == room.You;
        _flip.Disabled = !CanFlip;
        _bell.Disabled = !_alive;

        for (var i = 0; i < _seats.Count; i++)
        {
            var (panel, card, count) = _seats[i];
            var now = next.Turn == i && play.Result is null;
            panel.AddThemeStyleboxOverride("panel", Ui.Box(Ui.FeltLight, 16, 14, now ? Ui.Gold : Ui.FeltLight, 4));
            panel.Modulate = new Color(1, 1, 1, next.Out[i] ? 0.45f : 1);
            count.Text = (next.Out[i] ? "탈락" : $"더미 {next.Decks[i]}장") + $" · 앞 {next.Piles[i]}장";
            if (before is not null && before.Tops[i] == next.Tops[i] && before.Piles[i] == next.Piles[i]) continue;
            card.Texture = next.Tops[i] is { } top ? Card(top) : null;
            if (next.Tops[i] is null || before is null) continue;
            card.PivotOffset = card.Size / 2;
            card.Scale = new Vector2(0.05f, 1.08f);
            card.CreateTween().TweenProperty(card, "scale", Vector2.One, 0.16).SetTrans(Tween.TransitionType.Back).SetEase(Tween.EaseType.Out);
            Sfx.Flip();
        }

        if (before is not null && next.Rings != before.Rings && next.LastRinger >= 0)
        {
            Sfx.Bell(next.LastRight, next.LastRinger == room.You);
            Shake();
            _message.Text = $"{room.Players[next.LastRinger].Name}: " + (next.LastRight ? $"정답! {next.LastCards}장 획득" : $"땡! 벌칙 {next.LastCards}장");
            _message.AddThemeColorOverride("font_color", next.LastRight ? Ui.Gold : new Color("ffb39e"));
        }
        else if (before is null || before.Turn != next.Turn)
        {
            _message.Text = play.Result is not null ? "" : mine ? "내 차례: 카드를 뒤집으세요" : "같은 과일이 정확히 5개면 종을 치세요";
            _message.AddThemeColorOverride("font_color", Ui.Soft);
        }
    }

    /// <summary>앞 카드가 뒤집힌 직후에는 서버가 받지 않는다 — 그때까지 단추를 잠가 둔다.</summary>
    private bool CanFlip => _mine && Session.Now >= _state!.FlipReadyAt;

    public override void _Process(double delta)
    {
        if (_mine) _flip.Disabled = !CanFlip;
    }

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space }) Ring();
    }

    public override void AutoPlay()
    {
        if (_state is not { } s || !_alive || Session.Now < _nextAuto) return;
        var five = s.Tops.Where(t => t is not null).GroupBy(t => t!.Value / 10).Any(g => g.Sum(t => t!.Value % 10) == 5);
        if (!five && _flip.Disabled) return;
        _nextAuto = Session.Now + 500;
        if (five) _bell.EmitSignal(BaseButton.SignalName.ButtonDown);
        else _flip.EmitSignal(BaseButton.SignalName.Pressed);
    }

    private void Ring()
    {
        if (!_alive) return;
        Shake();
        Ui.Run(() => Session.ActAsync(new GameAction("ring")));
    }

    private void Shake()
    {
        _bellPicture.PivotOffset = _bellPicture.Size / 2;
        var tween = _bellPicture.CreateTween();
        foreach (var angle in new[] { 0.12f, -0.1f, 0.06f, -0.03f, 0f }) tween.TweenProperty(_bellPicture, "rotation", angle, 0.05);
    }

    private void Seat(Room room)
    {
        var many = room.Players.Count > 4;
        var card = room.Players.Count == 2 ? new Vector2(220, 330) : many ? new Vector2(130, 190) : new Vector2(150, 216);
        _grid.Columns = many ? 3 : 2;
        for (var i = 0; i < room.Players.Count; i++)
        {
            var panel = _grid.Add(new PanelContainer { CustomMinimumSize = new Vector2(many ? 212 : 300, 0) });
            var box = panel.Add(new VBoxContainer());
            box.AddThemeConstantOverride("separation", 6);
            var name = box.Add(Ui.Text(room.Players[i].Name + (i == room.You ? " (나)" : ""), 24, Ui.Seat(i).Lightened(0.45f), center: true, wrap: false));
            name.ClipText = true;
            var picture = box.Add(Ui.Picture(null!, card.X, card.Y));
            var count = box.Add(Ui.Text("", 20, Ui.Soft, center: true, wrap: false));
            _seats.Add((panel, picture, count));
        }
    }

    private static Texture2D Card(int card) => Ui.Svg("0 0 60 90",
        "<rect x='1' y='1' width='58' height='88' rx='8' fill='#fffdf6' stroke='#00000033'/>"
        + string.Concat(Spots[card % 10 - 1].Select(s => $"<g transform='translate({s.X} {s.Y}) scale(1.15)'>{Fruits[card / 10]}</g>")), 5);
}
