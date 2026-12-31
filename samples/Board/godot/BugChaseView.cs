using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>벌레 몰이: 벌레 위치는 서버가 준 출발 시각으로 프레임마다 계산하고, 식기는 누르는 순간 돌린다.</summary>
public partial class BugChaseView : TableView
{
    private const float Cell = 48;

    private static readonly string[] Tools = { Texts.Get("bug_chase.fork"), Texts.Get("bug_chase.knife"), Texts.Get("bug_chase.spoon"), Texts.Get("bug_chase.any_tool") };
    private static readonly (int Col, int Row)[] Corners = { (0, 0), (7, 7), (7, 0), (0, 7) }; // 서버의 자리 순서와 같다

    // 매 프레임 그리므로 모양은 한 번만 만든다
    private static readonly StyleBoxFlat Frame = Ui.Lift(Ui.Box(new Color("eeb06c"), 24, 0), new Color("c98344"), 7);
    private static readonly StyleBoxFlat Cloth = Ui.Box(new Color("fff6e4"), 14, 0);
    private static readonly Color Check = new("ffe7c2");

    private readonly List<float> _angles = new();
    private Control _board = null!;
    private BugChaseState? _s;
    private float _heading;
    private double _caughtAt = -10000;

    protected override Control MakeBoard()
    {
        _board = new Control { TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Stop };
        _board.Draw += Paint;
        _board.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press) Touch(press.Position);
        };
        return _board;
    }

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.BugChaseState);
        for (var i = _angles.Count; i < _s.Pieces.Count; i++) _angles.Add(_s.Pieces[i][3] * 90);
        if (before is null) return;
        if (_s.Caught.Sum() != before.Caught.Sum())
        {
            _caughtAt = Session.Now;
            Sfx.Bell(true, _s.LastCatch == You);
        }
        else if (Enumerable.Range(0, _s.Pieces.Count).Any(i => _s.Pieces[i][3] != before.Pieces[i][3])) Sfx.Flip();
    }

    protected override void Build()
    {
        People(i => $"{_s!.Caught[i]} / {_s.Goal}");
        var note = Bottom.Add(Panel(Mine ? Ui.Sun : Ui.Lilac, 30, 14, Mine ? Ui.Gold : Ui.Lilac, 4)).Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center, CustomMinimumSize = new Vector2(0, 70) });
        if (Over) return;
        note.Add(Ui.Picture(GameArt.Get(_s!.Die == 3 ? "star" : $"tool-{_s.Die}"), 130, 64));
        note.Add(Ui.Text(Texts.Get("bug_chase.turn_tool", Mine ? Texts.Get("bug_chase.my_turn") : Texts.Get("common.turn_of", Who(_s.Turn)), Tools[_s.Die]), 31, Mine ? Ui.Bad : Ui.Ink, wrap: false));
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is null) return;
        for (var i = 0; i < _angles.Count; i++) _angles[i] = Mathf.MoveToward(_angles[i], _s.Pieces[i][3] * 90, (float)delta * 540);
        _board.QueueRedraw();
    }

    protected override void Auto()
    {
        var able = Enumerable.Range(0, _s!.Pieces.Count).Where(CanTurn).ToList();
        var piece = _s.Pieces[able[Random.Shared.Next(able.Count)]];
        var (scale, origin) = Layout();
        Tap(_board, origin + new Vector2(piece[1], piece[0]) * Cell * scale);
    }

    private bool CanTurn(int piece) => Mine && (_s!.Die == 3 || _s.Die == _s.Pieces[piece][2]);

    private (float Scale, Vector2 Origin) Layout()
    {
        var scale = Math.Min(_board.Size.X, _board.Size.Y) / (Cell * 8 + 16);
        return (scale, _board.Size / 2 - Vector2.One * Cell * 4 * scale);
    }

    private void Touch(Vector2 at)
    {
        if (_s is null || Busy) return;
        var (scale, origin) = Layout();
        var spot = (at - origin) / scale;
        var near = Enumerable.Range(0, _s.Pieces.Count).Where(CanTurn)
            .Select(i => (Index: i, Far: spot.DistanceTo(new Vector2(_s.Pieces[i][1], _s.Pieces[i][0]) * Cell))).Where(p => p.Far < 34).OrderBy(p => p.Far).ToList();
        if (near.Count > 0) Ui.Run(() => Send("rotate", ("piece", near[0].Index)));
    }

    private void Paint()
    {
        if (_s is null) return;
        var (scale, origin) = Layout();
        void At(Vector2 at, float degrees = 0, float zoom = 1) => _board.DrawSetTransform(origin + at * scale, Mathf.DegToRad(degrees), Vector2.One * scale * zoom);

        At(Vector2.Zero);
        var side = Cell * 8;
        _board.DrawStyleBox(Frame, new Rect2(-8, -8, side + 16, side + 14));
        _board.DrawStyleBox(Cloth, new Rect2(0, 0, side, side));
        for (var i = 0; i < 64; i++)
        {
            if ((i / 8 + i) % 2 == 0) _board.DrawRect(new Rect2(i % 8 * Cell, i / 8 * Cell, Cell, Cell), Check);
        }

        for (var i = 0; i < Corners.Length; i++)
        {
            var corner = new Vector2(Corners[i].Col, Corners[i].Row) * Cell;
            if (i >= Room.Players.Count)
            {
                _board.DrawRect(new Rect2(corner, Cell, Cell), new Color("eeb06c"));
                continue;
            }

            var glow = _s.LastCatch == i && Session.Now - _caughtAt < 900 ? (float)Math.Abs(Math.Sin((Session.Now - _caughtAt) / 90)) * 0.6f : 0;
            _board.DrawStyleBox(Ui.Box(Ui.Seat(i).Lightened(glow), 14, 0), new Rect2(corner + Vector2.One * 3, 42, 42));
            _board.DrawCircle(corner + Vector2.One * 24, 18, Colors.White, antialiased: true);
            _board.DrawTextureRect(Ui.Animal(i, glow > 0 ? "happy" : "idle"), new Rect2(corner + Vector2.One * 8, 32, 32), false);
        }

        var pulse = 21 + (float)Math.Sin(Session.Now / 130) * 2;
        for (var i = 0; i < _s.Pieces.Count; i++)
        {
            var piece = _s.Pieces[i];
            At(new Vector2(piece[1], piece[0]) * Cell);
            if (CanTurn(i))
            {
                _board.DrawCircle(Vector2.Zero, pulse, new Color(Ui.Gold, 0.45f));
                _board.DrawArc(Vector2.Zero, pulse, 0, Mathf.Tau, 32, Ui.Accent, 2, true);
            }

            At(new Vector2(piece[1], piece[0]) * Cell, _angles[i]);
            _board.DrawTextureRect(GameArt.Get($"tool-{piece[2]}", pixels: 480), new Rect2(-48, -18, 96, 36), false);
            _board.DrawCircle(Vector2.Zero, 5.5f, Colors.White, antialiased: true);
            _board.DrawCircle(Vector2.Zero, 4, new Color("ffc02e"), antialiased: true);
        }

        var (from, to) = (new Vector2(_s.Bug[3], _s.Bug[2]), new Vector2(_s.Bug[1], _s.Bug[0]));
        var t = (float)Math.Clamp((Session.Now - _s.MovedAt) / _s.StepMs, 0, 1);
        var moving = from != to;
        if (moving) _heading = Mathf.LerpAngle(_heading, (to - from).Angle() + Mathf.Pi / 2, 0.25f);
        At((from.Lerp(to, t) + Vector2.One * 0.5f) * Cell, Mathf.RadToDeg(_heading) + (moving ? (float)Math.Sin(Session.Now / 45) * 9 : 0));
        _board.DrawTextureRect(GameArt.Get("bug"), new Rect2(-23, -29, 46, 51.3f), false);
        _board.DrawSetTransform(Vector2.Zero);
    }
}
