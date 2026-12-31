using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>과일 종치기: 카드는 뒤집히며 나오고, 종은 누르는 순간(손을 뗄 때가 아니라) 보낸다.</summary>
public partial class FruitBellView : GameView
{
    private static readonly Color[] Backs = { new("ffe3e6"), new("fff4c2"), new("ece0ff"), new("e6f7c8") };

    private static readonly (int X, int Y)[][] Spots =
    {
        new[] { (30, 45) },
        new[] { (30, 26), (30, 64) },
        new[] { (30, 20), (30, 45), (30, 70) },
        new[] { (18, 26), (42, 26), (18, 64), (42, 64) },
        new[] { (17, 22), (43, 22), (30, 45), (17, 68), (43, 68) },
    };

    private readonly List<(PanelContainer Panel, Control Card, Label Count, TextureRect Face)> _seats = new();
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
        _flip = row.Add(Ui.Button(Texts.Get("fruit_bell.flip"), () => Ui.Run(() => Session.ActAsync("flip")), size: 32));
        _flip.CustomMinimumSize = new Vector2(250, 250);
        _bell = row.Add(new Button { SizeFlagsHorizontal = SizeFlags.ExpandFill, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 250), TooltipText = Texts.Get("fruit_bell.bell") });
        Ui.Style(_bell, new Color("ffecc4"), 120, 20, new Color("ffdc9c"), 6, gray: false);
        _bellPicture = _bell.Add(Ui.Picture(GameArt.Get("bell-happy", pixels: 420), 0, 0));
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
            var (panel, card, count, face) = _seats[i];
            var now = next.Turn == i && play.Result is null;
            panel.AddThemeStyleboxOverride("panel", Ui.Box(now ? Ui.Sun : Ui.Lilac, 30, 12, now ? Ui.Gold : Ui.Lilac, 4));
            panel.Modulate = new Color(1, 1, 1, next.Out[i] ? 0.45f : 1);
            face.Texture = Ui.Animal(i, next.Out[i] ? "sleep" : next.LastRinger == i ? next.LastRight ? "happy" : "sad" : "idle");
            count.Text = Texts.Get("fruit_bell.player_line", next.Out[i] ? Texts.Get("fruit_bell.out") : Texts.Get("common.pile", next.Decks[i]), next.Piles[i]);
            if (before is not null && before.Tops[i] == next.Tops[i] && before.Piles[i] == next.Piles[i]) continue;
            Card(card, next.Tops[i]);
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
            _bellPicture.Texture = GameArt.Get(next.LastRight ? "bell-happy" : "bell-idle", pixels: 420);
            _message.Text = $"{room.Players[next.LastRinger].Name}: " + (next.LastRight ? Texts.Get("fruit_bell.right_mark", next.LastCards) : Texts.Get("fruit_bell.wrong_mark", next.LastCards));
            _message.AddThemeColorOverride("font_color", next.LastRight ? Ui.Good : Ui.Bad);
        }
        else if (before is null || before.Turn != next.Turn)
        {
            _message.Text = play.Result is not null ? "" : mine ? Texts.Get("fruit_bell.hint_flip") : Texts.Get("fruit_bell.hint_ring_native");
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
        Ui.Run(() => Session.ActAsync("ring"));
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
            var head = box.Add(new HBoxContainer());
            head.AddThemeConstantOverride("separation", 8);
            var avatar = head.Add(Ui.Avatar(i, size: 46));
            var name = head.Add(Ui.Text(i == room.You ? Texts.Get("common.me") : room.Players[i].Name, 24, wrap: false));
            name.ClipText = true;
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var picture = box.Add(new Control { CustomMinimumSize = card, SizeFlagsHorizontal = SizeFlags.ShrinkCenter, MouseFilter = MouseFilterEnum.Ignore });
            var count = box.Add(Ui.Text("", 20, Ui.Soft, center: true, wrap: false));
            _seats.Add((panel, picture, count, avatar.GetChild<TextureRect>(0)));
        }
    }

    /// <summary>카드 한 장: 과일마다 다른 바탕색에 얼굴 있는 과일을 개수만큼.</summary>
    private static void Card(Control place, int? card)
    {
        place.Clear();
        var sheet = place.Add(new Panel { MouseFilter = MouseFilterEnum.Ignore });
        sheet.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        if (card is not { } value)
        {
            sheet.AddThemeStyleboxOverride("panel", Ui.Box(new Color(Colors.White, 0.45f), 24, 0, Ui.Edge, 3));
            return;
        }

        sheet.AddThemeStyleboxOverride("panel", Ui.Lift(Ui.Box(Backs[value / 10], 24, 0, Colors.White, 7), new Color("e8cfae")));
        var spots = Spots[value % 10 - 1];
        var unit = place.CustomMinimumSize / new Vector2(60, 90);
        var size = (spots.Length switch { 1 => 44, < 4 => 28, _ => 25 }) * Math.Min(unit.X, unit.Y);
        foreach (var (x, y) in spots)
        {
            var fruit = sheet.Add(Ui.Picture(GameArt.Get($"fruit-{value / 10}"), size, size));
            (fruit.Position, fruit.Size) = (new Vector2(x, y) * unit - Vector2.One * size / 2, Vector2.One * size);
        }
    }
}
