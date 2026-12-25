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
    private static readonly StyleBoxFlat GoalSlot = Ui.Box(Ui.Lilac, 20, 0, Ui.Gold, 5);
    private static readonly StyleBoxFlat Landed = Ui.Box(Colors.White, 20, 0, Ui.Edge, 3);
    private static readonly StyleBoxFlat HitSlot = Ui.Box(Ui.Sun, 20, 0, Ui.Gold, 5);
    private static readonly StyleBoxFlat Rim = MakeRim();

    private PinballDrawState? _s;
    private Control? _slots;
    private Label? _count;
    private Button? _less;
    private Button? _more;
    private float _camera;
    private int _landed;
    private int _tick;

    protected override (List<string>, int, double) Head => (_s!.Entries, _s.Leader, _s.StartedAt);

    protected override bool Prizes => false;

    /// <summary>공이 떨어지기 시작한 뒤의 시간 (밀리초). 세는 동안은 음수.</summary>
    private double Elapsed => Over ? double.MaxValue : Session.Now - _s!.DropAt;

    private static StyleBoxFlat MakeRim()
    {
        var rim = Ui.Box(Colors.Transparent, 26, 0, new Color("ff9ccb"), 9);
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
            buttons.Add(order.Add(Ui.Button(last ? "꼴찌가 뽑힘" : "먼저 온 공이 뽑힘", () => Pick(last), size: 25)));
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
        var prize = form.Add(Ui.Input("상품이나 벌칙 (비우면 ‘당첨’)", Written.Prize, 20));
        prize.TextChanged += text => Written.Prize = text;
        Changed();
    }

    protected override void Changed()
    {
        if (_count is null || !IsInstanceValid(_count)) return;
        Written.Count = Math.Clamp(Written.Count, 1, Written.Lines.Count - 1);
        _count.Text = $"{Written.Count}명 뽑기";
        _less!.Disabled = Written.Count <= 1;
        _more!.Disabled = Written.Count >= Written.Lines.Count - 1;
    }

    protected override Task<bool> StartAsync() => SendStart(("last", Written.Last), ("count", Written.Count), ("prize", Written.Prize));

    protected override void Auto() => AutoSetup();

    protected override void Scene(VBoxContainer holder)
    {
        (_camera, _tick) = (0, 0);
        _landed = Over ? _s!.Order.Count : _s!.Arrivals.Count(a => a <= Elapsed);
        var goal = Ui.Text($"{(_s.First ? "먼저" : "늦게")} 들어온 {_s.Count}명: {_s.Prize}", 32, Ui.Bad, center: true);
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
        var want = Math.Clamp(Target(t) - view * 0.5f, 0, most);
        var before = _camera;
        _camera = Over ? most : Mathf.Lerp(_camera, want, Math.Min(1, (float)delta * 4));
        var landed = _s.Arrivals.Count(a => a <= t);
        if (landed != _landed)
        {
            _landed = landed;
            if (Hit(landed - 1)) Sfx.Bell(true, _s.Order[landed - 1] == MyEntry);
            else Sfx.Tap();
        }

        var tick = (int)Math.Ceiling(-Math.Min(0, t) / 1000);
        if (tick != _tick && tick > 0) Sfx.Tap();
        _tick = tick;
        if (Over && Math.Abs(before - _camera) < 0.01f) return;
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
            Canvas.DrawTextureRect(GameArt.Get(p[3] > 0 ? "mushroom" : "pin"), new Rect2(On(p[0] - r, p[1] - r), Vector2.One * r * 2 * scale), false);
        }

        foreach (var m in s.Spinners)
        {
            if (!Seen(m[1], m[2])) continue;
            var arm = Vector2.FromAngle((float)Mathf.DegToRad((Over ? 0 : Math.Max(0, t)) / 1000 * m[3])) * m[2] * scale;
            var hub = On(m[0], m[1]);
            Bar(Canvas, hub - arm, hub + arm, 2.2f * scale, new Color("7a5ad1"));
            Bar(Canvas, hub - arm, hub + arm, 0.8f * scale, new Color("b9a2f2"));
            Canvas.DrawCircle(hub, 2.4f * scale, Colors.White, antialiased: true);
            Canvas.DrawCircle(hub, 1.9f * scale, Ui.Gold, antialiased: true);
        }

        for (var pass = 0; pass < 2; pass++)
        {
            for (var e = 0; e < s.Entries.Count; e++)
            {
                var at = At(e, t);
                if (s.Arrivals[e] <= t || !Seen(at.Y, 8)) continue;
                if (pass == 0) Ball(Canvas, e, On(at.X, at.Y), s.Ball * scale, e == MyEntry ? "happy" : "idle");
                else Write(Canvas, NameOf(e), On(Math.Clamp(at.X, 9, 91), at.Y - s.Ball - 2.6f), 25, Ui.Seat(e).Darkened(0.15f), outline: Colors.White);
            }
        }

        if (_tick > 0) Write(Canvas, _tick.ToString(), Canvas.Size / 2, 240, Ui.Accent, outline: Colors.White);
        Canvas.DrawStyleBox(Rim, new Rect2(left, 0, s.Width * scale, Canvas.Size.Y));
    }

    private void PaintSlots()
    {
        if (_s is not { } s || _slots is not { } slots) return;
        const int row = 5;
        var cell = new Vector2(slots.Size.X / row, 103);
        for (var rank = 0; rank < s.Order.Count; rank++)
        {
            var inLine = Math.Min(row, s.Order.Count - rank / row * row);
            var from = new Vector2(rank % row * cell.X + (slots.Size.X - inLine * cell.X) / 2, rank / row * cell.Y);
            var there = rank < _landed;
            slots.DrawStyleBox(there ? Hit(rank) ? HitSlot : Landed : Hit(rank) ? GoalSlot : Slot, new Rect2(from + new Vector2(5, 2), cell - new Vector2(10, 7)));
            var middle = from + cell / 2;
            if (!there)
            {
                Write(slots, $"{rank + 1}", middle, 34, Ui.Soft);
                continue;
            }

            var entry = s.Order[rank];
            slots.DrawTextureRect(Ui.Animal(entry, Hit(rank) ? "happy" : "idle"), new Rect2(middle - new Vector2(28, 44), Vector2.One * 56), false);
            Write(slots, NameOf(entry), middle + new Vector2(0, 28), 21, Ui.Ink, cell.X - 20);
        }
    }
}
