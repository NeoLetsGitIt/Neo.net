namespace Neo.Board.Games;

/// <summary>공이 지나갈 길. 자리 단위는 판 너비의 1/100. 위에서부터 핀 → 뒤섞은 네 구간 → 문이 달린 그릇 → 마지막 질주.</summary>
public sealed class PinballCourse
{
    public const double Width = 100;
    public const double Ball = 3.8;
    private const double Section = 58;

    public double Height;

    /// <summary>x, y, 반지름, 종류(0 핀 · 1 통통 버섯 · 2 꿀단지: 공 하나를 잠깐 붙잡는다).</summary>
    public double[][] Pins = [];

    /// <summary>x1, y1, x2, y2.</summary>
    public double[][] Walls = [];

    /// <summary>x, y, 반 길이, 1초에 도는 각도. 시작 각도는 0(가로).</summary>
    public double[][] Spinners = [];

    /// <summary>x1, x2, y. 공이 모일 때까지 닫혀 있는 문.</summary>
    public double[] Door = [];

    public static PinballCourse Create(Random rng)
    {
        var (pins, walls, spinners) = (new List<double[]>(), new List<double[]>(), new List<double[]>());
        var top = 28.0;
        Rows(top, 3);
        top += 38;
        foreach (var section in rng.Shuffled<Action<double>>([Bumpers, Ramps, Mill, Honey, y => Rows(y, 5)]).Take(4))
        {
            section(top);
            top += Section;
        }

        // 그릇: 문이 열릴 때까지 모두 모여 풍차에 뒤섞인다. 여기까지의 순위는 다시 처음부터다
        walls.Add([0, top, 31, top + 24]);
        walls.Add([100, top, 69, top + 24]);
        spinners.Add([50, top + 11, 11, rng.Next(2) == 0 ? 230 : -230]);
        double[] door = [31, 69, top + 24];
        top += 38;

        // 마지막 질주: 버섯이 앞선 공을 되튕긴다
        foreach (var (x, dy) in new[] { (50.0, 4.0), (27.0, 16.0), (73.0, 16.0), (50.0, 30.0), (12.0, 32.0), (88.0, 32.0) }) pins.Add([x + Math.Round(rng.NextDouble() * 4 - 2, 1), top + dy, 5.5, 1]);
        return new PinballCourse { Pins = [.. pins], Walls = [.. walls], Spinners = [.. spinners], Door = door, Height = top + 58 };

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
            walls.Add([0, y, 64, y + 14]);
            walls.Add([100, y + 20, 36, y + 34]);
            pins.Add([84, y + 8, 5, 2]);
            pins.Add([14, y + 34, 5, 2]);
            foreach (var x in new[] { 34.0, 56.0, 78.0 }) pins.Add([x, y + 48, 1.5, 0]);
        }

        void Mill(double y)
        {
            spinners.Add([26, y + 14, 15, 160]);
            spinners.Add([74, y + 14, 15, -160]);
            spinners.Add([50, y + 38, 15, rng.Next(2) == 0 ? 190 : -190]);
            pins.Add([14, y + 40, 4.5, 1]);
            pins.Add([86, y + 40, 4.5, 1]);
        }

        void Honey(double y)
        {
            foreach (var (x, dy) in new[] { (50.0, 6.0), (20.0, 18.0), (80.0, 18.0), (36.0, 36.0), (64.0, 36.0) }) pins.Add([x, y + dy, 5, 2]);
            foreach (var (x, dy) in new[] { (28.0, 4.0), (72.0, 4.0), (50.0, 24.0), (10.0, 38.0), (90.0, 38.0) }) pins.Add([x, y + dy, 1.5, 0]);
        }
    }
}

/// <summary>공마다 겪은 일: 로켓을 탔거나(Rocket) 꿀단지에 붙잡힌 때. 시각은 초.</summary>
public sealed record PinballMoment(int Ball, bool Rocket, double From, double To);

/// <summary>
/// 코스 하나에서 벌어진 경주 한 판. 앞선 공은 무겁게, 뒤처진 공은 가볍게 떨어지고, 맨 뒤의 공은 가끔 로켓을 타서 순서가 자꾸 뒤집힌다.
/// 공은 모두 똑같이 다루고, 어느 공이 누구 것인지는 이 계산이 끝난 뒤에 정한다.
/// </summary>
public sealed class PinballRun
{
    /// <summary>자취를 남기는 간격 (초).</summary>
    public const double Trace = 0.008;

    private const double Step = 0.004;
    private const double Gravity = 175;
    private const double MostSpeed = 155;
    private const double RocketSpeed = 185;

    /// <summary>이 시간이 지나도 안 들어온 공은 장애물을 통과해 떨어진다 — 끼여도 반드시 끝난다.</summary>
    private const double GiveUp = 24;

    /// <summary>공마다 <see cref="Trace"/> 간격의 자리.</summary>
    public readonly List<(double X, double Y)>[] Tracks;

    /// <summary>도착 시각 (초).</summary>
    public readonly double[] Arrivals;

    public readonly List<PinballMoment> Moments = [];

    /// <summary>문이 열린 시각 (초).</summary>
    public double DoorAt { get; private set; } = double.MaxValue;

    /// <param name="decided">이만큼 들어오면 승부가 갈린 것 — 남은 공은 장애물을 지나 얼른 내려온다.</param>
    public PinballRun(PinballCourse course, int balls, int decided, Random rng)
    {
        const double ball = PinballCourse.Ball;
        var lanes = rng.Shuffled(Enumerable.Range(0, balls));
        var (x, y) = (new double[balls], new double[balls]);
        var (vx, vy) = (new double[balls], new double[balls]);
        var rocket = new double[balls];               // 로켓이 꺼지는 시각
        var held = new (int Pin, double Until)[balls]; // 붙잡힌 꿀단지
        var tasted = new HashSet<(int, int)>();
        Tracks = new List<(double, double)>[balls];
        Arrivals = new double[balls];
        for (var i = 0; i < balls; i++)
        {
            x[i] = 50 + (lanes[i] - (balls - 1) / 2.0) * 8.8 + rng.NextDouble() - 0.5;
            y[i] = 12 + rng.NextDouble() * 2;
            vx[i] = rng.NextDouble() * 30 - 15;
            Tracks[i] = [];
            held[i] = (-1, 0);
        }

        var doorY = course.Door[2];
        var gathered = double.MaxValue;
        var nextRocket = 1.3 + rng.NextDouble();
        var lastRocket = false;
        var every = (int)Math.Round(Trace / Step);
        for (var step = 0; Tracks.Any(p => p.Count == 0 || p[^1].Y < course.Height + ball); step++)
        {
            var time = step * Step;
            var ghost = time > GiveUp || Arrivals.Count(a => a > 0) >= decided;
            var open = time >= DoorAt;
            if (!open && DoorAt == double.MaxValue)
            {
                // 첫 공이 그릇에 들어오고 나서 모두 모이거나 2.2초가 지나면 0.6초 뒤에 연다
                if (gathered == double.MaxValue && y.Max() > doorY - 14) gathered = time;
                if (y.Min() > doorY - 34 || time > gathered + 2.2 || ghost) DoorAt = time + 0.6;
            }

            var racing = Enumerable.Range(0, balls).Where(i => Arrivals[i] == 0).ToArray();
            var middle = racing.Length == 0 ? 0 : racing.Average(i => y[i]);
            if (open && !lastRocket && time > DoorAt + 0.45 && racing.Length > 1) (lastRocket, nextRocket) = (true, rng.Next(5) < 3 ? time : double.MaxValue);
            if (time >= nextRocket && racing.Length > 1)
            {
                nextRocket = open ? double.MaxValue : time + 1.4 + rng.NextDouble() * 0.8;
                var behind = racing.OrderBy(i => y[i]).ToArray();
                var pick = behind[behind.Length > 3 && rng.Next(3) == 0 ? 1 : 0];
                var floor = open ? course.Height : doorY - 26;
                if (y[behind[^1]] - y[pick] > (open ? 3 : 7) && y[pick] < floor - 25)
                {
                    rocket[pick] = time + (open ? 0.18 : 0.45);
                    held[pick] = (-1, 0);
                    Moments.Add(new PinballMoment(pick, true, time, rocket[pick]));
                }
            }

            for (var i = 0; i < balls; i++)
            {
                if (step % every == 0) Tracks[i].Add((Math.Clamp(x[i], ball, PinballCourse.Width - ball), y[i]));
                if (y[i] > course.Height + 30) continue;
                if (held[i].Pin >= 0 && !ghost)
                {
                    if (time < held[i].Until) continue;
                    (held[i], vx[i], vy[i]) = ((-1, 0), rng.NextDouble() * 40 - 20, 10);
                }

                var flying = time < rocket[i];
                if (flying && !open && y[i] > doorY - 26) rocket[i] = 0;
                var wind = Math.Clamp(1 + (middle - y[i]) / 70, 0.55, 1.7);
                if (Arrivals[i] != 0) wind = 1;
                (vx[i], vy[i]) = flying ? (vx[i] * 0.98, RocketSpeed) : (vx[i], vy[i] + Gravity * wind * Step);
                var most = flying ? RocketSpeed : MostSpeed * Math.Min(1.15, wind);
                var speed = Math.Sqrt(vx[i] * vx[i] + vy[i] * vy[i]);
                if (speed > most) (vx[i], vy[i]) = (vx[i] * most / speed, vy[i] * most / speed);
                x[i] += vx[i] * Step;
                y[i] += vy[i] * Step;
                if (Arrivals[i] == 0 && y[i] >= course.Height) Arrivals[i] = time + Step;

                if (x[i] < ball) (x[i], vx[i]) = (ball, Math.Abs(vx[i]) * 0.6);
                if (x[i] > PinballCourse.Width - ball) (x[i], vx[i]) = (PinballCourse.Width - ball, -Math.Abs(vx[i]) * 0.6);
                if (ghost || flying || Arrivals[i] != 0) continue;

                for (var n = 0; n < course.Pins.Length; n++)
                {
                    var p = course.Pins[n];
                    if (Math.Abs(p[1] - y[i]) >= p[2] + ball || Math.Abs(p[0] - x[i]) >= p[2] + ball) continue;
                    if (p[3] != 2) Hit(i, p[0], p[1], p[2], p[3] > 0 ? 1 : 0.5, p[3] > 0 ? 75 : 0, 0, 0);
                    else if (!tasted.Contains((i, n)) && held.All(h => h.Pin != n) && Math.Pow(p[0] - x[i], 2) + Math.Pow(p[1] - y[i], 2) < p[2] * p[2])
                    {
                        tasted.Add((i, n));
                        held[i] = (n, time + 0.8);
                        (x[i], y[i], vx[i], vy[i]) = (p[0], p[1], 0, 0);
                        Moments.Add(new PinballMoment(i, false, time, held[i].Until));
                    }
                }

                if (held[i].Pin >= 0) continue;
                foreach (var w in course.Walls)
                    if (y[i] > w[1] - 7 && y[i] < w[3] + 7) Segment(i, w[0], w[1], w[2], w[3], 0.35, 0, 0, 0);
                if (!open && Math.Abs(y[i] - doorY) < 7) Segment(i, course.Door[0], doorY, course.Door[1], doorY, 0.3, 0, 0, 0);
                foreach (var s in course.Spinners)
                {
                    if (Math.Abs(s[1] - y[i]) > s[2] + 7) continue;
                    var a = s[3] * time * Math.PI / 180;
                    var (cx, cy) = (Math.Cos(a) * s[2], Math.Sin(a) * s[2]);
                    Segment(i, s[0] - cx, s[1] - cy, s[0] + cx, s[1] + cy, 0.25, s[0], s[1], s[3] * Math.PI / 180);
                }

                for (var j = 0; j < balls; j++)
                {
                    if (j == i || Arrivals[j] != 0 || held[j].Pin >= 0 || time < rocket[j]) continue;
                    var (dx, dy) = (x[i] - x[j], y[i] - y[j]);
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= ball * 2 || d < 1e-6) continue;
                    (dx, dy) = (dx / d, dy / d);
                    var push = (ball * 2 - d) / 2;
                    (x[i], y[i], x[j], y[j]) = (x[i] + dx * push, y[i] + dy * push, x[j] - dx * push, y[j] - dy * push);
                    var along = (vx[i] - vx[j]) * dx + (vy[i] - vy[j]) * dy;
                    if (along >= 0) continue;
                    var impulse = along * 0.9;
                    (vx[i], vy[i], vx[j], vy[j]) = (vx[i] - dx * impulse, vy[i] - dy * impulse, vx[j] + dx * impulse, vy[j] + dy * impulse);
                }
            }
        }

        // 원의 중심에 부딪힘. kick 은 튕겨 나가는 가장 작은 빠르기, (ux, uy) 는 부딪힌 곳이 움직이는 속도
        void Hit(int i, double px, double py, double r, double bounce, double kick, double ux, double uy)
        {
            var (dx, dy) = (x[i] - px, y[i] - py);
            var d = Math.Sqrt(dx * dx + dy * dy);
            if (d >= r + ball) return;
            if (d < 1e-6) (dx, dy, d) = (0, -1, 1);
            (dx, dy) = (dx / d, dy / d);
            (x[i], y[i]) = (px + dx * (r + ball), py + dy * (r + ball));
            var along = (vx[i] - ux) * dx + (vy[i] - uy) * dy;
            if (along >= 0) return;
            var away = Math.Max(-bounce * along, kick) - along;
            (vx[i], vy[i]) = (vx[i] + away * dx, vy[i] + away * dy);
            vx[i] += (rng.NextDouble() - 0.5) * 8;   // 핀 꼭대기에 얹혀 서지 않게
        }

        void Segment(int i, double x1, double y1, double x2, double y2, double bounce, double cx, double cy, double turn)
        {
            var (ex, ey) = (x2 - x1, y2 - y1);
            var t = Math.Clamp(((x[i] - x1) * ex + (y[i] - y1) * ey) / (ex * ex + ey * ey), 0, 1);
            var (px, py) = (x1 + ex * t, y1 + ey * t);
            Hit(i, px, py, turn == 0 ? 0.8 : 1.1, bounce, 0, -(py - cy) * turn, (px - cx) * turn);
        }
    }

    public (double X, double Y) At(int ball, double time)
    {
        var track = Tracks[ball];
        var at = Math.Clamp(time / Trace, 0, track.Count - 1);
        var (a, b, mix) = (track[(int)at], track[Math.Min(track.Count - 1, (int)at + 1)], at - (int)at);
        return (a.X + (b.X - a.X) * mix, a.Y + (b.Y - a.Y) * mix);
    }

    /// <summary>
    /// 노리는 자리(선두, 꼴찌가 뽑히면 꼴찌)의 주인이 바뀐 때들. 살짝 스친 것은 세지 않는다. 그 자리의 주인이 도착으로 정해지면 끝.
    /// </summary>
    public List<(double Time, int Ball)> Changes(bool first)
    {
        var changes = new List<(double, int)>();
        var end = first ? Arrivals.Min() : Arrivals.OrderDescending().ElementAt(1);
        var owner = -1;
        for (var time = 0.6; time < end; time += 0.04)
        {
            var depths = Enumerable.Range(0, Tracks.Length).Select(i => (Ball: i, Y: At(i, time).Y * (first ? 1 : -1))).ToArray();
            var best = depths.MaxBy(d => d.Y);
            if (best.Ball == owner || owner >= 0 && best.Y - depths[owner].Y < 2.5) continue;
            if (owner >= 0) changes.Add((time, best.Ball));
            owner = best.Ball;
        }

        var last = first ? Array.IndexOf(Arrivals, Arrivals.Min()) : Array.IndexOf(Arrivals, Arrivals.Max());
        if (last != owner) changes.Add((end, last));
        return changes;
    }

    /// <summary>얼마나 볼만한가: 자주, 그리고 끝에 가서 뒤집히고, 막판이 아슬아슬할수록 높다.</summary>
    public double Thrill(bool first, int line)
    {
        var changes = Changes(first);
        var sorted = Arrivals.Order().ToArray();
        var gap = sorted[line + 1] - sorted[line];
        var late = changes.Count(c => c.Time > DoorAt);
        return Math.Min(changes.Count, 14) + 3 * Math.Min(late, 4) - 8 * Math.Max(0, gap - 0.35) - (gap < 0.04 ? 4 : 0) - 2 * Math.Max(0, sorted[^1] - 17);
    }
}
