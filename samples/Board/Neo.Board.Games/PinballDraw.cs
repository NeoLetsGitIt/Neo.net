namespace Neo.Board.Games;

public sealed class PinballDrawState : LuckyDrawState
{
    /// <summary>먼저 도착한 공이 뽑히면 true, 늦게 도착한 공이면 false.</summary>
    public bool First = true;

    public int Count = 1;
    public string Prize = "당첨";
    public PinballCourse? Course;

    /// <summary>공마다 <see cref="PinballCourse.FrameMs"/> 간격의 자리: x, y, x, y … (0.1 단위). 바닥을 지나면 끝난다.</summary>
    public int[][] Paths = [];

    /// <summary>도착한 순서대로의 목록 번호.</summary>
    public int[] Order = [];

    /// <summary>도착 시각 (시작부터 밀리초), 목록 번호 순서.</summary>
    public int[] Arrivals = [];
}

/// <summary>
/// 핀볼 제비뽑기: 이름마다 공 하나가 핀 사이로 떨어지고, 먼저(또는 늦게) 도착한 공이 뽑힌다.
/// 서버가 공의 움직임을 처음부터 끝까지 계산해 보내므로 모든 화면이 같다. 어느 공이 누구 것인지는 계산이 끝난 뒤에 제비로 정한다 —
/// 출발 자리나 코스의 치우침과 상관없이 모두의 확률이 똑같다.
/// </summary>
public sealed class PinballDraw : LuckyDraw<PinballDrawState>
{
    /// <summary>시작을 누르고 공이 떨어지기까지.</summary>
    public const int CountdownMs = 3000;

    /// <summary>마지막 공이 들어온 뒤 결과 창까지.</summary>
    private const int LingerMs = 1500;

    public override GameInfo Info { get; } = new("pinball-draw", "핀볼 제비뽑기", "내 공이 핀 사이로 통통! 먼저 들어온 공이 뽑힙니다.", 1, MostEntries, false);

    protected override string? Configure(PinballDrawState s, GameAction a)
    {
        var names = a.Texts("names").Length;
        var count = a.Need("count");
        if (count < 1 || count >= names) return $"뽑을 수는 1~{names - 1}명입니다.";
        if (Label(a.Text("prize"), "당첨") is not { } prize) return $"상품이나 벌칙은 {TextLength}자까지 적을 수 있습니다.";
        (s.First, s.Count, s.Prize) = (!a.Flag("last"), count, prize);
        return null;
    }

    protected override void Begin(PinballDrawState s, GameContext ctx)
    {
        var course = PinballCourse.Create(ctx.Rng);
        var run = course.Run(s.Entries.Length, ctx.Rng);
        var balls = ctx.Rng.Shuffled(Enumerable.Range(0, s.Entries.Length));   // balls[목록 번호] = 공 번호
        s.Course = course;
        s.Paths = [.. balls.Select(b => run.Paths[b])];
        s.Arrivals = [.. balls.Select(b => run.Arrivals[b])];
        s.Order = [.. Enumerable.Range(0, balls.Count).OrderBy(i => s.Arrivals[i])];
    }

    private static long EndAt(PinballDrawState s) => s.StartedAt + CountdownMs + s.Arrivals.Max() + LingerMs;

    private static bool Hit(PinballDrawState s, int rank) => s.First ? rank < s.Count : rank >= s.Order.Length - s.Count;

    protected override long? NextTickCore(PinballDrawState s) => s.StartedAt == 0 ? base.NextTickCore(s) : EndAt(s);

    protected override void TickCore(PinballDrawState s, GameContext ctx)
    {
        base.TickCore(s, ctx);
        if (s.StartedAt == 0 || ctx.Now < EndAt(s)) return;
        var ranks = s.Names.Select(n => Array.FindIndex(s.Order, e => s.Entries[e] == n)).ToArray();
        End(s, [.. ranks.Select(r => r + 1)], [.. Enumerable.Range(0, s.Players).Where(i => ranks[i] >= 0 && Hit(s, ranks[i]))]);
        Changed(s, ctx);
    }

    protected override IReadOnlyList<DrawOutcome> Outcome(PinballDrawState s)
        => [.. s.Order.Select((e, rank) => new DrawOutcome(e, s.Entries[e], Hit(s, rank) ? s.Prize : $"{rank + 1}등", Hit(s, rank)))
            .OrderByDescending(o => o.Hit)];

    protected override object Show(PinballDrawState s, int seat) => new
    {
        entries = s.Entries,
        leader = Leader(s),
        startedAt = s.StartedAt,
        first = s.First,
        count = s.Count,
        prize = s.Prize,
        dropAt = s.StartedAt == 0 ? 0 : s.StartedAt + CountdownMs,
        frameMs = PinballCourse.FrameMs,
        width = PinballCourse.Width,
        height = s.Course?.Height ?? 0,
        ball = PinballCourse.Ball,
        pins = s.Course?.Pins ?? [],
        walls = s.Course?.Walls ?? [],
        spinners = s.Course?.Spinners ?? [],
        paths = s.Paths,
        arrivals = s.Arrivals,
        order = s.Order,
        outcome = s.Result is null ? null : Outcome(s),
    };
}

/// <summary>공이 지나갈 길과 그 움직임. 자리 단위는 판 너비의 1/100.</summary>
public sealed class PinballCourse
{
    public const double Width = 100;
    public const double Ball = 3.8;
    public const int FrameMs = 40;

    private const double Step = 1 / 250.0;
    private const double Gravity = 90;
    private const double MostSpeed = 100;
    private const double Section = 62;

    /// <summary>이 시간이 지나도 안 들어온 공은 장애물을 통과해 떨어진다 — 끼여도 반드시 끝난다.</summary>
    private const double GiveUp = 26;

    public double Height;

    /// <summary>x, y, 반지름, 종류(0 핀 · 1 통통 버섯).</summary>
    public double[][] Pins = [];

    /// <summary>x1, y1, x2, y2.</summary>
    public double[][] Walls = [];

    /// <summary>x, y, 반 길이, 1초에 도는 각도. 시작 각도는 0(가로).</summary>
    public double[][] Spinners = [];

    public static PinballCourse Create(Random rng)
    {
        var (pins, walls, spinners) = (new List<double[]>(), new List<double[]>(), new List<double[]>());
        var top = 30.0;
        Rows(top, 5);
        top += Section;
        foreach (var section in rng.Shuffled<Action<double>>([Bumpers, Ramps, Mill, y => Rows(y, 5)]).Take(3))
        {
            section(top);
            top += Section;
        }

        // 마지막 깔때기: 좁은 구멍 앞에서 풍차가 순서를 뒤섞는다
        walls.Add([0, top, 36, top + 26]);
        walls.Add([100, top, 64, top + 26]);
        spinners.Add([50, top + 14, 10, rng.Next(2) == 0 ? 110 : -110]);
        return new PinballCourse { Pins = [.. pins], Walls = [.. walls], Spinners = [.. spinners], Height = top + 44 };

        void Rows(double y, int rows)
        {
            for (var r = 0; r < rows; r++)
                for (var x = r % 2 == 0 ? 12.0 : 21.5; x <= 88; x += 19)
                    pins.Add([Math.Round(x + rng.NextDouble() * 3 - 1.5, 1), y + r * 11.5, 1.5, 0]);
        }

        void Bumpers(double y)
        {
            foreach (var (x, dy) in new[] { (25.0, 6.0), (75.0, 6.0), (50.0, 22.0), (22.0, 38.0), (78.0, 38.0) }) pins.Add([x, y + dy, 6.5, 1]);
            foreach (var x in new[] { 50.0, 5.0, 95.0 }) pins.Add([x, y + (x == 50 ? 44 : 22), 1.5, 0]);
        }

        void Ramps(double y)
        {
            walls.Add([0, y, 66, y + 12]);
            walls.Add([100, y + 20, 34, y + 32]);
            pins.Add([84, y + 8, 1.5, 0]);
            pins.Add([16, y + 28, 1.5, 0]);
            pins.Add([12, y + 46, 1.5, 0]);
            pins.Add([32, y + 48, 1.5, 0]);
            pins.Add([54, y + 46, 1.5, 0]);
            pins.Add([76, y + 48, 1.5, 0]);
        }

        void Mill(double y)
        {
            spinners.Add([26, y + 14, 15, 100]);
            spinners.Add([74, y + 14, 15, -100]);
            spinners.Add([50, y + 38, 15, rng.Next(2) == 0 ? 120 : -120]);
            pins.Add([14, y + 40, 1.5, 0]);
            pins.Add([86, y + 40, 1.5, 0]);
        }
    }

    /// <summary>공을 떨어뜨려 바닥을 지날 때까지 계산한다.</summary>
    public (int[][] Paths, int[] Arrivals) Run(int balls, Random rng)
    {
        var lanes = rng.Shuffled(Enumerable.Range(0, balls));
        var (x, y) = (new double[balls], new double[balls]);
        var (vx, vy) = (new double[balls], new double[balls]);
        var paths = new List<int>[balls];
        var arrivals = new int[balls];
        for (var i = 0; i < balls; i++)
        {
            x[i] = 50 + (lanes[i] - (balls - 1) / 2.0) * 8.8 + rng.NextDouble() - 0.5;
            y[i] = 12 + rng.NextDouble() * 2;
            vx[i] = rng.NextDouble() * 16 - 8;
            paths[i] = [];
        }

        var perFrame = (int)Math.Round(FrameMs / 1000.0 / Step);
        for (var step = 0; paths.Any(p => p.Count == 0 || p[^1] < Height * 10); step++)
        {
            var time = step * Step;
            var ghost = time > GiveUp;
            for (var i = 0; i < balls; i++)
            {
                if (step % perFrame == 0 && (arrivals[i] == 0 || paths[i][^1] < (Height + Ball) * 10))
                {
                    paths[i].Add((int)Math.Round(Math.Clamp(x[i], Ball, Width - Ball) * 10));
                    paths[i].Add((int)Math.Round(y[i] * 10));
                }

                if (arrivals[i] != 0 && y[i] > Height + 20) continue;
                vy[i] += Gravity * Step;
                var speed = Math.Sqrt(vx[i] * vx[i] + vy[i] * vy[i]);
                if (speed > MostSpeed) (vx[i], vy[i]) = (vx[i] * MostSpeed / speed, vy[i] * MostSpeed / speed);
                x[i] += vx[i] * Step;
                y[i] += vy[i] * Step;
                if (arrivals[i] == 0 && y[i] >= Height) arrivals[i] = Math.Max(1, (int)(time * 1000) + 1);

                if (x[i] < Ball) (x[i], vx[i]) = (Ball, Math.Abs(vx[i]) * 0.6);
                if (x[i] > Width - Ball) (x[i], vx[i]) = (Width - Ball, -Math.Abs(vx[i]) * 0.6);
                if (ghost || arrivals[i] != 0) continue;

                foreach (var p in Pins)
                    if (Math.Abs(p[1] - y[i]) < p[2] + Ball) Hit(i, p[0], p[1], p[2], p[3] > 0 ? 1.0 : 0.5, 0, 0);
                foreach (var w in Walls)
                    if (y[i] > w[1] - 7 && y[i] < w[3] + 7) Segment(i, w[0], w[1], w[2], w[3], 0.35, 0, 0, 0);
                foreach (var s in Spinners)
                {
                    if (Math.Abs(s[1] - y[i]) > s[2] + 7) continue;
                    var a = s[3] * time * Math.PI / 180;
                    var (cx, cy) = (Math.Cos(a) * s[2], Math.Sin(a) * s[2]);
                    Segment(i, s[0] - cx, s[1] - cy, s[0] + cx, s[1] + cy, 0.25, s[0], s[1], s[3] * Math.PI / 180);
                }

                for (var j = 0; j < balls; j++)
                {
                    if (j == i || arrivals[j] != 0) continue;
                    var (dx, dy) = (x[i] - x[j], y[i] - y[j]);
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= Ball * 2 || d < 1e-6) continue;
                    (dx, dy) = (dx / d, dy / d);
                    var push = (Ball * 2 - d) / 2;
                    (x[i], y[i], x[j], y[j]) = (x[i] + dx * push, y[i] + dy * push, x[j] - dx * push, y[j] - dy * push);
                    var along = (vx[i] - vx[j]) * dx + (vy[i] - vy[j]) * dy;
                    if (along >= 0) continue;
                    var impulse = along * 0.85;
                    (vx[i], vy[i], vx[j], vy[j]) = (vx[i] - dx * impulse, vy[i] - dy * impulse, vx[j] + dx * impulse, vy[j] + dy * impulse);
                }
            }
        }

        return ([.. paths.Select(p => p.ToArray())], arrivals);

        // 점(원의 중심)에 부딪힘. (ux, uy) 는 부딪힌 곳이 움직이는 속도
        void Hit(int i, double px, double py, double r, double bounce, double ux, double uy)
        {
            var (dx, dy) = (x[i] - px, y[i] - py);
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d >= r + Ball) return;
            if (d < 1e-6) (dx, dy, d) = (0, -1, 1);
            (dx, dy) = (dx / d, dy / d);
            (x[i], y[i]) = (px + dx * (r + Ball), py + dy * (r + Ball));
            var along = (vx[i] - ux) * dx + (vy[i] - uy) * dy;
            if (along >= 0) return;
            (vx[i], vy[i]) = (vx[i] - (1 + bounce) * along * dx, vy[i] - (1 + bounce) * along * dy);
            if (r > 0) vx[i] += (rng.NextDouble() - 0.5) * 6;   // 핀 꼭대기에 얹혀 서지 않게
        }

        void Segment(int i, double x1, double y1, double x2, double y2, double bounce, double cx, double cy, double turn)
        {
            var (ex, ey) = (x2 - x1, y2 - y1);
            var t = Math.Clamp(((x[i] - x1) * ex + (y[i] - y1) * ey) / (ex * ex + ey * ey), 0, 1);
            var (px, py) = (x1 + ex * t, y1 + ey * t);
            Hit(i, px, py, turn == 0 ? 0.8 : 1.1, bounce, -(py - cy) * turn, (px - cx) * turn);
        }
    }
}
