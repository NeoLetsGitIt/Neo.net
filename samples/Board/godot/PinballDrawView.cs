using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>핀볼 제비뽑기: 서버가 계산해 준 공의 길을 시각에 맞춰 그린다. 자리 단위는 판 너비의 1/100.</summary>
public partial class PinballDrawView : DrawView
{
    private static readonly StyleBoxFlat Slot = Ui.Box(Ui.Lilac, 20, 0);
    private static readonly StyleBoxFlat NewsBox = Ui.Box(Ui.Accent, 38, 0);
    private static readonly StyleBoxFlat GoalSlot = Ui.Box(Ui.Lilac, 20, 0, Ui.Gold, 5);
    private static readonly StyleBoxFlat Landed = Ui.Box(Colors.White, 20, 0, Ui.Edge, 3);
    private static readonly StyleBoxFlat HitSlot = Ui.Box(Ui.Sun, 20, 0, Ui.Gold, 5);
    private static readonly StyleBoxFlat Rim = MakeRim(new Color("ff9ccb"), 9);
    private static readonly StyleBoxFlat SlowRim = MakeRim(Ui.Gold, 15);

    private PinballDrawState? _s;
    private Control? _slots;
    private Label? _count;
    private Button? _less;
    private Button? _more;
    private float _camera;
    private int _landed;
    private int _changes;
    private Vector2[] _places = [];
    private List<int> _ranks = [];
    private int _tick;

    protected override (List<string> Entries, DrawLimits Limits, int Leader, double StartedAt) Head => (_s!.Entries, _s.Limits, _s.Leader, _s.StartedAt);

    protected override bool Prizes => false;

    /// <summary>공이 떨어지기 시작한 뒤의 시간 (밀리초). 세는 동안은 음수.</summary>
    private double Elapsed => Over ? double.MaxValue : Session.Now - _s!.DropAt;

    private static StyleBoxFlat MakeRim(Color color, int width)
    {
        var rim = Ui.Box(Colors.Transparent, 26, 0, color, width);
        rim.DrawCenter = false;
        return rim;
    }

    protected override void Read(Play play, bool first) => _s = BoardSession.View(play, BoardJsonContext.Default.PinballDrawState);

    protected override void Options(VBoxContainer form)
    {
        var order = form.Add(new HBoxContainer());
        var buttons = new List<Button>();
        void Pick(bool last)
        {
            Written.Last = last;
            for (var i = 0; i < 2; i++) Ui.Paint(buttons[i], last == (i == 1) ? Ui.Accent : Colors.White, last == (i == 1) ? Colors.White : Ui.Ink);
        }

        foreach (var last in new[] { false, true })
        {
            buttons.Add(order.Add(Ui.Button(last ? Texts.Get("pinball_draw.last_wins") : Texts.Get("pinball_draw.first_wins"), () => Pick(last), size: 25)));
            buttons[^1].SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }

        Pick(Written.Last);
        var row = form.Add(new HBoxContainer());
        void Change(int by)
        {
            Written.Count += by;
            Changed();
        }

        _less = row.Add(Ui.Button("  −  ", () => Change(-1), plain: true));
        _count = row.Add(Ui.Text("", 30, center: true));
        _more = row.Add(Ui.Button("  +  ", () => Change(1), plain: true));
        var prize = form.Add(Ui.Input(Texts.Get("pinball_draw.prize_input_native"), Written.Prize, Head.Limits.Text));
        prize.TextChanged += text => Written.Prize = text;
        Changed();
    }

    protected override void Changed()
    {
        if (_count is null || !IsInstanceValid(_count)) return;
        Written.Count = Math.Clamp(Written.Count, 1, Written.Lines.Count - 1);
        _count.Text = Texts.Get("pinball_draw.count", Written.Count);
        _less!.Disabled = Written.Count <= 1;
        _more!.Disabled = Written.Count >= Written.Lines.Count - 1;
    }

    protected override Task<bool> StartAsync() => SendStart(("last", Written.Last), ("count", Written.Count), ("prize", Written.Prize));

    protected override void Auto() => AutoSetup();

    protected override void Scene(VBoxContainer holder)
    {
        (_camera, _tick, _changes, _places) = (0, 0, 0, []);
        _landed = Over ? _s!.Order.Count : _s!.Arrivals.Count(a => a <= Elapsed);
        var goal = Ui.Text(Texts.Get("pinball_draw.result_line", _s.First ? Texts.Get("pinball_draw.first") : Texts.Get("pinball_draw.last"), _s.Count, _s.Prize), 32, Ui.Bad, center: true);
        holder.AddChild(goal);
        holder.MoveChild(goal, 0);
        _slots = holder.Add(new Control { CustomMinimumSize = new Vector2(0, _s.Entries.Count > 5 ? 206 : 100), TextureFilter = TextureFilterEnum.LinearWithMipmaps });
        _slots.Draw += PaintSlots;
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is null || !Running || _slots is null) return;
        var t = Elapsed;
        var view = Canvas.Size.Y / Scaling;
        var most = Math.Max(0, _s.Height + 7 - view);
        var want = Math.Clamp(Target(t) - view * (_s.First ? 0.62f : 0.3f), 0, most);
        var before = _camera;
        _camera = Over ? most : Mathf.Lerp(_camera, want, Math.Min(1, (float)delta * 7));
        var landed = _s.Arrivals.Count(a => a <= t);
        if (landed != _landed)
        {
            _landed = landed;
            if (Hit(landed - 1)) Sfx.Bell(true, _s.Order[landed - 1] == MyEntry);
            else Sfx.Tap();
        }

        var changes = _s.Changes.Count(c => c[0] <= t);
        if (changes > _changes && !Over) Sfx.Turn();
        _changes = changes;

        var tick = (int)Math.Ceiling(-Math.Min(0, t) / 1000);
        if (tick != _tick && tick > 0) Sfx.Tap();
        _tick = tick;
        var settled = MoveSlots(t, (float)delta);
        if (Over && settled && Math.Abs(before - _camera) < 0.01f) return;
        Canvas.QueueRedraw();
        _slots.QueueRedraw();
    }

    private float Scaling => Math.Max(1, Math.Min(Canvas.Size.X / _s!.Width, Canvas.Size.Y / 105));

    private bool Hit(int rank) => _s!.First ? rank < _s.Count : rank >= _s.Order.Count - _s.Count;

    /// <summary>화면이 따라갈 높이: 먼저 온 공을 뽑으면 맨 앞, 꼴찌를 뽑으면 맨 뒤의 공.</summary>
    private float Target(double t)
    {
        var depths = Enumerable.Range(0, _s!.Entries.Count).Where(e => _s.Arrivals[e] > t).Select(e => At(e, t).Y).ToList();
        return depths.Count == 0 ? _s.Height : _s.First ? depths.Max() : depths.Min();
    }

    /// <summary>지금 순위 (이름 번호). 들어온 공은 도착한 순서, 나머지는 내려간 깊이. 떨리지 않게 0.24초마다만 바뀐다.</summary>
    private List<int> Standing(double t)
    {
        var at = Math.Floor(Math.Min(t, 1e9) / 240) * 240;
        return Enumerable.Range(0, _s!.Entries.Count).OrderByDescending(e => _s.Arrivals[e] <= t ? 1e9 - _s.Arrivals[e] : At(e, at).Y).ToList();
    }

    /// <summary>느린 화면을 뺀 경주의 시각.</summary>
    private double Raced(double t) => t - (Math.Clamp(t, _s!.Slow[0], _s.Slow[1]) - _s.Slow[0]) * (1 - _s.SlowRate);

    private Vector2 At(int entry, double t)
    {
        var path = _s!.Paths[entry];
        var last = path.Count / 2 - 1;
        var frame = Math.Clamp(t / _s.FrameMs, 0, last);
        var i = (int)frame;
        var j = Math.Min(last, i + 1);
        return new Vector2(path[i * 2], path[i * 2 + 1]).Lerp(new Vector2(path[j * 2], path[j * 2 + 1]), (float)(frame - i)) / 10;
    }

    protected override void Paint()
    {
        if (_s is not { } s) return;
        var (scale, t, view) = (Scaling, Elapsed, Canvas.Size.Y / Scaling);
        var left = (Canvas.Size.X - s.Width * scale) / 2;
        Vector2 On(float x, float y) => new(left + x * scale, (y - _camera) * scale);
        bool Seen(float y, float r) => y + r > _camera && y - r < _camera + view;

        Canvas.DrawRect(new Rect2(left, 0, s.Width * scale, Canvas.Size.Y), new Color("fff4fa"));
        for (var y = 0; y < s.Height; y += 24)
        {
            if (Seen(y + 6, 6)) Canvas.DrawRect(new Rect2(On(0, y), new Vector2(s.Width, 12) * scale), new Color("ffe6f3"));
        }

        for (var i = 0; i < 20; i++) Canvas.DrawRect(new Rect2(On(i % 10 * 10 + (i < 10 ? 0 : 5), s.Height + (i < 10 ? 0 : 3)), new Vector2(5, 3) * scale), Ui.Ink);
        foreach (var w in s.Walls)
        {
            if (w[1] > _camera + view || w[3] < _camera - 2) continue;
            Bar(Canvas, On(w[0], w[1] + 0.8f), On(w[2], w[3] + 0.8f), 2.4f * scale, Bark);
            Bar(Canvas, On(w[0], w[1]), On(w[2], w[3]), 1.9f * scale, Wood);
        }

        foreach (var p in s.Pins)
        {
            if (!Seen(p[1], p[2])) continue;
            var r = p[2] * 1.08f;
            Canvas.DrawTextureRect(GameArt.Get(p[3] switch { 1 => "mushroom", 2 => "honey", _ => "pin" }), new Rect2(On(p[0] - r, p[1] - r), Vector2.One * r * 2 * scale), false);
        }

        foreach (var m in s.Spinners)
        {
            if (!Seen(m[1], m[2])) continue;
            var arm = Vector2.FromAngle((float)Mathf.DegToRad((Over ? 0 : Math.Max(0, Raced(t))) / 1000 * m[3])) * m[2] * scale;
            var hub = On(m[0], m[1]);
            Bar(Canvas, hub - arm, hub + arm, 2.2f * scale, new Color("7a5ad1"));
            Bar(Canvas, hub - arm, hub + arm, 0.8f * scale, new Color("b9a2f2"));
            Canvas.DrawCircle(hub, 2.4f * scale, Colors.White, antialiased: true);
            Canvas.DrawCircle(hub, 1.9f * scale, Ui.Gold, antialiased: true);
        }

        var opening = Mathf.DegToRad(85 * (float)Math.Clamp((t - s.DoorAt) / 250, 0, 1));
        var half = (s.Door[1] - s.Door[0]) / 2 - 1;
        foreach (var side in new[] { 0, 1 })
        {
            var hinge = On(s.Door[side], s.Door[2]);
            if (!Seen(s.Door[2], half)) continue;
            var end = hinge + new Vector2(side == 0 ? Mathf.Cos(opening) : -Mathf.Cos(opening), Mathf.Sin(opening)) * half * scale;
            Bar(Canvas, hinge, end, 3 * scale, new Color("b3263f"));
            Bar(Canvas, hinge, end, 1.6f * scale, new Color("ff6f86"));
        }

        for (var pass = 0; pass < 2; pass++)
        {
            for (var e = 0; e < s.Entries.Count; e++)
            {
                var at = At(e, t);
                if (s.Arrivals[e] <= t || !Seen(at.Y, 8)) continue;
                var flying = s.Moments.Any(m => m[1] > 0 && m[0] == e && t >= m[2] && t < m[3] + 120);
                if (pass == 0 && flying) Flame(On(at.X, at.Y - s.Ball), scale, t);
                if (pass == 0) Ball(Canvas, e, On(at.X, at.Y), s.Ball * scale, e == MyEntry ? "happy" : "idle");
                else Write(Canvas, NameOf(e), On(Math.Clamp(at.X, 9, 91), flying ? at.Y + s.Ball + 2.6f : at.Y - s.Ball - 2.6f), 25, Ui.Seat(e).Darkened(0.15f), outline: Colors.White);
            }
        }

        if (_tick > 0) Write(Canvas, _tick.ToString(), Canvas.Size / 2, 240, Ui.Accent, outline: Colors.White);
        var slow = !Over && t >= s.Slow[0] && t < s.Slow[1];
        var change = Over ? null : s.Changes.LastOrDefault(c => c[0] <= t);
        if (change is not null && t - change[0] < 1000) News($"{NameOf((int)change[1])} {(s.First ? Texts.Get("pinball_draw.leading") : Texts.Get("pinball_draw.trailing"))}", (int)change[1], (float)(t - change[0]));
        else if (slow) News(Texts.Get("pinball_draw.decisive"), -1, 1000);
        Canvas.DrawStyleBox(slow ? SlowRim : Rim, new Rect2(left, 0, s.Width * scale, Canvas.Size.Y));
    }

    /// <summary>위에 잠깐 뜨는 소식. entry 가 있으면 그 동물과 함께.</summary>
    private void News(string text, int entry, float age)
    {
        const int size = 40;
        var width = Ui.Font.GetStringSize(text, fontSize: size).X;
        var icon = entry < 0 ? 0 : 66;
        var box = new Vector2(width + icon + 56, 76);
        var from = new Vector2((Canvas.Size.X - box.X) / 2, 22 - 60 * Math.Max(0, 1 - age / 160));
        Canvas.DrawStyleBox(NewsBox, new Rect2(from, box));
        if (entry >= 0) Canvas.DrawTextureRect(Ui.Animal(entry, _s!.First ? "happy" : "sad"), new Rect2(from + new Vector2(22, 8), Vector2.One * 60), false);
        Write(Canvas, text, from + new Vector2(28 + icon + width / 2, box.Y / 2), size, Colors.White);
    }

    private void Flame(Vector2 at, float scale, double t)
    {
        var length = 14 + (float)(t % 90) / 20;
        Canvas.DrawColoredPolygon(new[] { at + new Vector2(-3.2f, 1) * scale, at + new Vector2(-1.8f, -7) * scale, at + new Vector2(0, -length) * scale, at + new Vector2(1.8f, -7) * scale, at + new Vector2(3.2f, 1) * scale }, new Color("ff7a2f"));
        Canvas.DrawColoredPolygon(new[] { at + new Vector2(-1.8f, 1) * scale, at + new Vector2(0, -9) * scale, at + new Vector2(1.8f, 1) * scale }, new Color("ffe14d"));
    }

    private const int SlotRow = 5;
    private const int SlotHeight = 103;

    private Vector2 Place(int rank)
    {
        var (cell, count) = (_slots!.Size.X / SlotRow, _s!.Entries.Count);
        var inLine = Math.Min(SlotRow, count - rank / SlotRow * SlotRow);
        return new Vector2(rank % SlotRow * cell + (_slots.Size.X - inLine * cell) / 2, rank / SlotRow * SlotHeight);
    }

    /// <summary>이름표를 지금 순위의 자리로 민다. 다 움직였으면 true.</summary>
    private bool MoveSlots(double t, float delta)
    {
        _ranks = Standing(t);
        if (_places.Length != _ranks.Count) _places = Enumerable.Range(0, _ranks.Count).Select(e => Place(_ranks.IndexOf(e))).ToArray();
        var settled = true;
        for (var rank = 0; rank < _ranks.Count; rank++)
        {
            var (e, to) = (_ranks[rank], Place(rank));
            settled &= _places[e].DistanceTo(to) < 0.5f;
            _places[e] = _places[e].Lerp(to, Math.Min(1, delta * 14));
        }

        return settled;
    }

    private void PaintSlots()
    {
        if (_s is not { } s || _slots is not { } slots) return;
        var size = new Vector2(slots.Size.X / SlotRow, SlotHeight);
        for (var rank = _ranks.Count - 1; rank >= 0; rank--)
        {
            var entry = _ranks[rank];
            var there = Over || s.Arrivals[entry] <= Elapsed;
            var (from, middle) = (_places[entry], _places[entry] + size / 2);
            slots.DrawStyleBox(Hit(rank) ? there ? HitSlot : GoalSlot : there ? Landed : Slot, new Rect2(from + new Vector2(5, 2), size - new Vector2(10, 7)));
            slots.DrawTextureRect(Ui.Animal(entry, there && Hit(rank) ? "happy" : "idle"), new Rect2(middle - new Vector2(28, 44), Vector2.One * 56), false);
            Write(slots, $"{rank + 1}", from + new Vector2(26, 24), 24, Ui.Soft);
            Write(slots, NameOf(entry), middle + new Vector2(0, 28), 21, Ui.Ink, size.X - 20);
        }
    }
}
