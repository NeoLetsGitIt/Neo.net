using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>벌레 몰이: 벌레 위치는 서버가 준 출발 시각으로 프레임마다 계산하고, 식기는 누르는 순간 돌린다.</summary>
public partial class BugChaseView : TableView
{
    private const float Cell = 48;

    private static readonly string[] Tools = { "포크", "나이프", "숟가락", "아무 식기나" };
    private static readonly (int Col, int Row)[] Corners = { (0, 0), (7, 7), (7, 0), (0, 7) }; // 서버의 자리 순서와 같다

    private static readonly string[] Shapes =
    {
        "<g fill='#c9d1d8' stroke='#6d7780'><rect x='-44' y='-3' width='58' height='6' rx='3'/><path d='M12 -8 H42 V-5 H22 V-1.500 H42 V1.500 H22 V5 H42 V8 H12 Q6 0 12 -8 Z'/></g>",
        "<g stroke='#6d7780'><rect x='-44' y='-4' width='38' height='8' rx='4' fill='#8a5a3a'/><path d='M-6 -4 H34 Q44 -3 44 3 Q30 6 -6 4 Z' fill='#dfe5ea'/></g>",
        "<g fill='#d9c08a' stroke='#8d7440'><rect x='-44' y='-3' width='62' height='6' rx='3'/><ellipse cx='29' cy='0' rx='15' ry='9'/><ellipse cx='30' cy='0' rx='10' ry='5' fill='#c4a868' stroke='none'/></g>",
    };

    private readonly List<float> _angles = new();
    private Control _board = null!;
    private BugChaseState? _s;
    private float _heading;
    private double _caughtAt = -10000;

    protected override Control MakeBoard()
    {
        _board = new Control { MouseFilter = MouseFilterEnum.Stop };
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
        var text = Bottom.Add(Ui.Text(Over ? "" : $"{(Mine ? "내 차례" : Who(_s!.Turn) + "님 차례")}: {Tools[_s!.Die]} 돌리기", 36, Mine ? Ui.Gold : Ui.Soft, center: true));
        text.CustomMinimumSize = new Vector2(0, 90);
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
        _board.DrawStyleBox(Ui.Box(new Color("a9743f"), 14, 0), new Rect2(-7, -7, side + 14, side + 14));
        _board.DrawRect(new Rect2(0, 0, side, side), new Color("f4e7cd"));
        for (var i = 0; i < 64; i++)
        {
            if ((i / 8 + i) % 2 == 0) _board.DrawRect(new Rect2(i % 8 * Cell, i / 8 * Cell, Cell, Cell), new Color("ecdcb9"));
        }

        for (var i = 0; i < Corners.Length; i++)
        {
            var corner = new Vector2(Corners[i].Col, Corners[i].Row) * Cell;
            if (i >= Room.Players.Count)
            {
                _board.DrawRect(new Rect2(corner, Cell, Cell), new Color("a9743f"));
                continue;
            }

            var glow = _s.LastCatch == i && Session.Now - _caughtAt < 900 ? (float)Math.Abs(Math.Sin((Session.Now - _caughtAt) / 90)) * 0.6f : 0;
            _board.DrawStyleBox(Ui.Box(Ui.Seat(i).Lightened(glow), 9, 0), new Rect2(corner + Vector2.One * 3, 42, 42));
            _board.DrawArc(corner + Vector2.One * 24, 12, 0, Mathf.Tau, 24, Colors.White, i == You ? 5 : 2, true);
            if (i == You) _board.DrawCircle(corner + Vector2.One * 24, 5, Colors.White);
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
            _board.DrawTextureRect(Ui.Svg("-46 -18 92 36", Shapes[piece[2]], 5), new Rect2(-46, -18, 92, 36), false);
            _board.DrawCircle(Vector2.Zero, 4, new Color("5b4630"));
        }

        var (from, to) = (new Vector2(_s.Bug[3], _s.Bug[2]), new Vector2(_s.Bug[1], _s.Bug[0]));
        var t = (float)Math.Clamp((Session.Now - _s.MovedAt) / _s.StepMs, 0, 1);
        var moving = from != to;
        if (moving) _heading = Mathf.LerpAngle(_heading, (to - from).Angle() + Mathf.Pi / 2, 0.25f);
        At((from.Lerp(to, t) + Vector2.One * 0.5f) * Cell, Mathf.RadToDeg(_heading) + (moving ? (float)Math.Sin(Session.Now / 45) * 9 : 0));
        _board.DrawTextureRect(Ui.Svg("-20 -26 40 46",
            "<path d='M-7 -6 l-8 -5 M-8 1 h-9 M-7 7 l-8 6 M7 -6 l8 -5 M8 1 h9 M7 7 l8 6 M-3 -14 l-4 -8 M3 -14 l4 -8' stroke='#4a2c12' stroke-width='2' fill='none'/><ellipse rx='9' ry='14' fill='#8a4f1d'/><path d='M0 -8 V13' stroke='#4a2c12'/><circle cy='-12' r='5.500' fill='#4a2c12'/>", 6),
            new Rect2(-20, -26, 40, 46), false);
        _board.DrawSetTransform(Vector2.Zero);
    }
}
