using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>사다리 타기: 서버가 준 길을 출발 시각에 맞춰 내려간다.</summary>
public partial class LadderDrawView : DrawView
{
    private const float Top0 = 158; // 이름과 동물이 놓이는 높이
    private const float Foot = 112; // 결과 칸

    private static readonly StyleBoxFlat Empty = Ui.Box(Colors.White, 20, 0, new Color("ecdff0"), 4);
    private static readonly StyleBoxFlat Cloud = Ui.Box(Colors.White, 60, 0);

    private LadderDrawState? _s;
    private int _arrived;
    private bool _still;

    protected override (List<string> Entries, DrawLimits Limits, int Leader, double StartedAt) Head => (_s!.Entries, _s.Limits, _s.Leader, _s.StartedAt);

    protected override bool Prizes => true;

    protected override void Read(Play play, bool first)
    {
        _s = BoardSession.View(play, BoardJsonContext.Default.LadderDrawState);
        _still = false;
    }

    protected override Task<bool> StartAsync() => SendStart(("prizes", TextList(Written.Lines.Select(l => l.Prize))));

    protected override void Scene(VBoxContainer holder) => _arrived = _s!.Rides.Count(Done);

    protected override void Buttons()
    {
        if (_s!.Mine.Count == 0 || Over)
        {
            Hint(Over ? Texts.Get("ladder_draw.all_arrived") : _s.Rides.Count == _s.Entries.Count ? Texts.Get("ladder_draw.riding") : Texts.Get("ladder_draw.waiting"));
            return;
        }

        if (_s.Leader == You) Bottom.Add(Ui.Button(Texts.Get("ladder_draw.ride_all"), async () => { await Send("go"); }, size: 38)).CustomMinimumSize = new Vector2(0, 100);
        Hint(_s.Leader == You ? Texts.Get("ladder_draw.hint_tap_animal") : Texts.Get("ladder_draw.hint_tap_mine"));
    }

    protected override void Auto()
    {
        if (!Running) AutoSetup();
        else if (Session.Now < _s!.StartedAt + 2000) return;
        else if (_s.Rides.Count == 0) Tap(Canvas, new Vector2(Gap * (_s.Mine[0] + 0.5f), 96));
        else if (_s.Leader == You && Session.Now > _s.Rides.Max(r => r.At) + 3500) Press(Texts.Get("ladder_draw.ride_all"));
    }

    protected override void Touch(Vector2 at)
    {
        var entry = (int)(at.X / Gap);
        if (at.Y < Top0 + 10 && _s!.Mine.Contains(entry) && !Busy) Ui.Run(() => Send("go", ("entry", entry)));
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is null || !Running || _still) return;
        var arrived = _s.Rides.Count(Done);
        if (arrived > _arrived) Sfx.Coin();
        _still = arrived == _s.Rides.Count; // 움직이는 것이 없으면 쉰다
        _arrived = arrived;
        Canvas.QueueRedraw();
    }

    private bool Done(LadderRide ride) => Over || Session.Now >= ride.At + _s!.RideMs;

    private float Gap => Canvas.Size.X / _s!.Entries.Count;

    private Vector2 On(int column, int level) => new(Gap * (column + 0.5f), Top0 + (Canvas.Size.Y - Foot - 34 - Top0) * (level + 1) / (_s!.Levels + 1));

    /// <summary>지금까지 지나온 꺾은선. 마지막 점이 지금 자리다.</summary>
    private List<Vector2> Trail(LadderRide ride)
    {
        var points = ride.Path.Select(p => On(p[0], p[1])).ToList();
        if (Done(ride)) return points;
        var left = points.Zip(points.Skip(1), (a, b) => a.DistanceTo(b)).Sum() * (float)Math.Clamp((Session.Now - ride.At) / _s!.RideMs, 0, 1);
        var passed = new List<Vector2> { points[0] };
        for (var i = 1; i < points.Count; i++)
        {
            var length = points[i - 1].DistanceTo(points[i]);
            if (left < length)
            {
                passed.Add(points[i - 1].Lerp(points[i], left / length));
                break;
            }

            passed.Add(points[i]);
            left -= length;
        }

        return passed;
    }

    protected override void Paint()
    {
        if (_s is not { } s) return;
        var n = s.Entries.Count;
        var radius = Math.Min(48, Gap / 2 - 5);
        var letters = (int)Math.Clamp(Gap / 3.4f, 19, 30);
        void Pole(Vector2 from, Vector2 to)
        {
            Bar(Canvas, from + new Vector2(2, 3), to + new Vector2(2, 3), 19, Bark);
            Bar(Canvas, from, to, 13, Wood);
        }

        for (var c = 0; c < n; c++) Pole(On(c, -1), On(c, s.Levels));
        foreach (var rung in s.Rungs ?? new List<List<int>>()) Pole(On(rung[1], rung[0]), On(rung[1] + 1, rung[0]));
        if (s.Rungs is null)
        {
            var (top, bottom) = (On(0, 0).Y, On(0, s.Levels - 1).Y);
            Canvas.DrawStyleBox(Cloud, new Rect2(4, top, Canvas.Size.X - 8, bottom - top));
            for (var i = 0; i < 3; i++) Canvas.DrawTextureRect(GameArt.Get("cloud"), new Rect2(Canvas.Size.X * (i / 3f) - 12, top - 74, Canvas.Size.X / 3 + 24, 150), false);
            var middle = new Vector2(Canvas.Size.X / 2, (top + bottom) / 2);
            Canvas.DrawTextureRect(Ui.Animal(0, "sleep"), new Rect2(middle - new Vector2(95, 130), Vector2.One * 190), false);
            Write(Canvas, Texts.Get("ladder_draw.hint_clouds"), middle + new Vector2(0, 100), 32, Ui.Ink);
        }

        var trails = s.Rides.Select(r => (Ride: r, Points: Trail(r))).ToList();
        foreach (var (ride, points) in trails)
        {
            var color = new Color(Ui.Seat(ride.Entry), 0.9f);
            if (points.Count > 1) Canvas.DrawPolyline(points.ToArray(), color, 12, true);
        }

        for (var c = 0; c < n; c++)
        {
            var winner = s.Rides.Where(Done).FirstOrDefault(r => r.Path[^1][0] == c);
            var box = new Rect2(Gap * c + 4, Canvas.Size.Y - Foot + 4, Gap - 8, Foot - 12);
            Canvas.DrawStyleBox(winner is null ? Empty : Ui.Box(Ui.Seat(winner.Entry), 20, 0), box);
            Write(Canvas, s.Prizes[c], box.GetCenter(), letters, winner is null ? Ui.Ink : Colors.White, Gap - 16, 3);
        }

        for (var e = 0; e < n; e++)
        {
            var seat = new Vector2(Gap * (e + 0.5f), 96);
            Write(Canvas, NameOf(e), new Vector2(seat.X, 24), letters, e == MyEntry ? Ui.Bad : Ui.Ink, Gap - 6);
            if (s.Rides.Any(r => r.Entry == e))
            {
                Canvas.DrawCircle(seat, radius * 0.9f, new Color(Ui.Seat(e), 0.25f), antialiased: true);
                continue;
            }

            if (s.Mine.Contains(e) && !Over) Canvas.DrawCircle(seat, radius + 5, Ui.Gold, antialiased: true);
            Ball(Canvas, e, seat, radius);
        }

        foreach (var (ride, points) in trails) Ball(Canvas, ride.Entry, points[^1], radius * 0.86f, Done(ride) ? "happy" : "idle");
    }
}
