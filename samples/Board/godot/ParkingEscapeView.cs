using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>주차장 탈출: 차를 끌어 밀고, 빨간 차를 오른쪽 문으로 내보낸다.</summary>
public partial class ParkingEscapeView : RaceView
{
    /// <summary>At: 맨 앞 칸. Back · Ahead: 뒤로 · 앞으로 밀 수 있는 칸 수. 순서가 서버의 차 번호다.</summary>
    private sealed record Car(int At, int Length, bool Across, int Back, int Ahead)
    {
        public Vector2 Way => Across ? Vector2.Right : Vector2.Down;

        public Rect2 Box => new(new Vector2(At % 6, At / 6) * 100, Across ? new Vector2(Length * 100, 100) : new Vector2(100, Length * 100));
    }

    private ParkingEscapeState _s = null!;
    private List<Car> _cars = new();
    private int _held = -1;
    private float _by;

    protected override Rect2 Area => _s.Level < 0 ? default : new(-20, -20, 680, 648);

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.ParkingEscapeState);
        if (before is null || before.Board != _s.Board)
        {
            _cars = Cars(_s.Board);
            (_held, _by) = (-1, 0);
        }

        if (first) return;
        if (before!.Stage[You] != _s.Stage[You]) Sfx.Coin();
        else if (before.Board != _s.Board) Sfx.Tap();
    }

    protected override string Moment() => $"{_s.Level}/{Over}";

    private static List<Car> Cars(string board)
    {
        var cars = new List<Car>();
        for (var c = 'A'; board.IndexOf(c) is var at and >= 0; c++)
        {
            var across = at % 6 < 5 && board[at + 1] == c;
            var (step, lane, length) = (across ? 1 : 6, across ? at % 6 : at / 6, board.Count(x => x == c));
            var (back, ahead) = (0, 0);
            while (back < lane && board[at - (back + 1) * step] == '.') back++;
            while (lane + length + ahead < 6 && board[at + (length + ahead) * step] == '.') ahead++;
            cars.Add(new Car(at, length, across, back, ahead));
        }

        return cars;
    }

    protected override void Build()
    {
        Board.QueueRedraw();
        if (_s.Level < 0)
        {
            PickLevel(_s.Leader, Texts.Get("parking_escape.level_easy"), Texts.Get("parking_escape.level_normal"), Texts.Get("parking_escape.level_hard"));
            return;
        }

        People(i => $"{_s.Stage[i]}/{_s.Stages}");
        Clock(_s.Level, _s.StartedAt, _s.Hints);
        if (Over)
        {
            Hint(_s.Ending ?? "");
            return;
        }

        Top.Add(Ui.Text(Texts.Get("parking_escape.stage_line", _s.Stage[You] + 1, _s.Moves, _s.Best), 24, center: true));
        var row = Row();
        Wide(row, Ui.Button(Texts.Get("parking_escape.undo"), () => Send("undo"), plain: true, size: 26)).Disabled = !_s.Undo;
        Wide(row, Ui.Button(Texts.Get("parking_escape.reset"), () => Send("reset"), plain: true, size: 26)).Disabled = _s.Moves == 0;
        if (Solo) Wide(row, Ui.Button(Texts.Get("parking_escape.hint"), () => Send("hint"), plain: true, size: 26));
        Hint(Texts.Get("parking_escape.hint_goal_native"));
    }

    protected override void Auto()
    {
        if (_s.Level < 0) Press("level-0");
        else if (Solo && Random.Shared.Next(3) > 0) Press(Texts.Get("parking_escape.hint"));
        else
        {
            var free = _cars.Where(c => c.Back > 0 != c.Ahead > 0).ToList(); // 한쪽으로만 갈 수 있는 차는 누르면 간다
            if (free.Count > 0) TapBoard(free[Random.Shared.Next(free.Count)].Box.GetCenter());
            else if (Solo) Press(Texts.Get("parking_escape.hint"));
        }
    }

    protected override bool Drag(Vector2 from, Vector2 at, bool done)
    {
        var index = _cars.FindIndex(c => c.Box.HasPoint(from));
        if (index < 0) return false;
        var car = _cars[index];
        _held = index;
        _by = Math.Clamp((at - from).Dot(car.Way) / 100, -car.Back, car.Ahead);
        Board.QueueRedraw();
        if (!done) return true;
        var by = (int)Math.Round(_by);
        // 살짝 누르기만 했으면 한쪽으로만 갈 수 있을 때 끝까지 민다
        if (by == 0 && from.DistanceTo(at) < 10 && car.Back > 0 != car.Ahead > 0) by = car.Ahead > 0 ? car.Ahead : -car.Back;
        _by = by;   // 답이 올 때까지 옮긴 자리에 둔다
        if (by == 0) _held = -1;
        else Ui.Run(async () =>
        {
            if (await Send("move", ("car", index), ("by", by))) return;
            (_held, _by) = (-1, 0);
            Board.QueueRedraw();
        });
        return true;
    }

    protected override void Touch(Vector2 at)
    {
    }

    protected override void Paint()
    {
        Board.DrawStyleBox(Ui.Box(new Color("47536f"), 30), new Rect2(-20, -20, 640, 648));
        Board.DrawStyleBox(Ui.Box(new Color("5d6b8c"), 30), new Rect2(-20, -20, 640, 640));
        Board.DrawStyleBox(Ui.Box(new Color("8b9abd"), 16), new Rect2(-4, -4, 608, 608));
        Board.DrawRect(new Rect2(596, 200, 64, 100), new Color("8b9abd"));
        for (var i = 0; i < 36; i++)
            Board.DrawStyleBox(Ui.Box(new Color(i / 6 == 2 ? "a9b7d6" : "9aa8c9"), 14), new Rect2(i % 6 * 100 + 5, i / 6 * 100 + 5, 90, 90));
        Board.DrawPolyline(new[] { new Vector2(618, 226), new Vector2(642, 250), new Vector2(618, 274) }, new Color("fff3a8"), 12, true);
        for (var i = 0; i < _cars.Count; i++)
        {
            var car = _cars[i];
            var box = car.Box;
            box.Position += i == _held ? car.Way * _by * 100 : Vector2.Zero;
            var art = i == 0 ? GameArt.Get("car-me", pixels: 400) : GameArt.Get($"car-{car.Length}", Ui.Seat(1 + (i - 1) % 9), 400);
            if (car.Across) Board.DrawTextureRect(art, box, false);
            else Upright(art, box);
        }
    }

    /// <summary>가로 그림을 세로 칸에 세워 그린다.</summary>
    private void Upright(Texture2D art, Rect2 box)
    {
        Vector2[] corners = { box.Position + new Vector2(box.Size.X, 0), box.End, box.Position + new Vector2(0, box.Size.Y), box.Position };
        Board.DrawPolygon(corners, new[] { Colors.White }, new Vector2[] { new(0, 0), new(1, 0), new(1, 1), new(0, 1) }, art);
    }
}
