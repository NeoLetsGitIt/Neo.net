namespace Neo.Board.Games;

public sealed class PinballDrawState : LuckyDrawState
{
    /// <summary>먼저 도착한 공이 뽑히면 true, 늦게 도착한 공이면 false.</summary>
    public bool First = true;

    public int Count = 1;
    public string Prize = BoardText.Get("common.win");
    public PinballCourse? Course;

    /// <summary>공마다 <see cref="PinballDraw.FrameMs"/> 간격의 자리: x, y, x, y … (0.1 단위). 바닥을 지나면 끝난다.</summary>
    public int[][] Paths = [];

    /// <summary>도착한 순서대로의 목록 번호.</summary>
    public int[] Order = [];

    /// <summary>도착 시각 (시작부터 밀리초), 목록 번호 순서.</summary>
    public int[] Arrivals = [];

    /// <summary>목록 번호, 종류(1 로켓 · 0 꿀단지), 시작과 끝 (밀리초).</summary>
    public int[][] Moments = [];

    /// <summary>노리는 자리의 주인이 바뀐 때 (밀리초)와 새 주인의 목록 번호.</summary>
    public int[][] Changes = [];

    /// <summary>문이 열린 때 (밀리초).</summary>
    public int DoorAt;

    /// <summary>승부가 갈리는 순간의 느린 화면: 시작과 끝 (밀리초).</summary>
    public int[] Slow = [0, 0];
}

/// <summary>
/// 핀볼 제비뽑기: 이름마다 공 하나가 엎치락뒤치락 떨어지고, 먼저(또는 늦게) 도착한 공이 뽑힌다.
/// 여러 판을 미리 굴려 가장 볼만한 판을 고른다.
/// 서버가 공의 움직임을 처음부터 끝까지 계산해 보내므로 모든 화면이 같다. 어느 공이 누구 것인지는 계산이 끝난 뒤에 제비로 정한다 —
/// 출발 자리나 코스의 치우침과 상관없이 모두의 확률이 똑같다.
/// </summary>
public sealed class PinballDraw : LuckyDraw<PinballDrawState>
{
    /// <summary>시작을 누르고 공이 떨어지기까지.</summary>
    public static readonly int CountdownMs = BoardRules.Current.PinballDraw.CountdownMs;

    /// <summary>마지막 공이 들어온 뒤 결과 창까지.</summary>
    private static readonly int LingerMs = BoardRules.Current.PinballDraw.LingerMs;

    public const int FrameMs = 40;

    /// <summary>느린 화면의 빠르기.</summary>
    private static readonly double SlowRate = BoardRules.Current.PinballDraw.SlowRate;

    /// <summary>미리 굴려 보는 판 수.</summary>
    private const int Tries = 8;

    public override GameInfo Info { get; } = new("pinball-draw", BoardText.Get("pinball_draw.name"), BoardText.Get("pinball_draw.summary"), 1, MostEntries, false);

    protected override string? Configure(PinballDrawState s, GameAction a)
    {
        var names = a.Texts("names").Length;
        var count = a.Need("count");
        if (count < 1 || count >= names) return BoardText.Get("pinball_draw.count_range", names - 1);
        if (Label(a.Text("prize"), BoardText.Get("common.win")) is not { } prize) return BoardText.Get("pinball_draw.prize_length", TextLength);
        (s.First, s.Count, s.Prize) = (!a.Flag("last"), count, prize);
        return null;
    }

    protected override void Begin(PinballDrawState s, GameContext ctx)
    {
        var line = s.First ? s.Count - 1 : s.Entries.Length - s.Count - 1;   // 이 순위와 다음 순위 사이에서 승부가 갈린다
        var (course, run) = Enumerable.Range(0, Tries).Select(_ =>
        {
            var c = PinballCourse.Create(ctx.Rng);
            return (Course: c, Run: new PinballRun(c, s.Entries.Length, line + 2, ctx.Rng));
        }).MaxBy(r => r.Run.Thrill(s.First, line));

        // 뽑히는 공과 아닌 공이 갈리는 순간을 느리게 보인다. 화면의 시각과 경주의 시각이 여기서 달라진다
        var sorted = run.Arrivals.Order().ToArray();
        var from = Math.Max(0, sorted[line] - 0.6);
        var to = Math.Min(sorted[line + 1], sorted[line] + 0.5) + 0.1;
        double Shown(double time) => time + (Math.Clamp(time, from, to) - from) * (1 / SlowRate - 1);
        double Raced(double shown) => shown < from ? shown : shown < Shown(to) ? from + (shown - from) * SlowRate : shown - (Shown(to) - to);
        int Ms(double time) => (int)Math.Round(Shown(time) * 1000);

        var entries = Enumerable.Range(0, s.Entries.Length).ToArray();
        var balls = ctx.Rng.Shuffled(entries);   // balls[목록 번호] = 공 번호
        int EntryOf(int ball) => balls.IndexOf(ball);
        s.Course = course;
        s.Order = [.. entries.OrderBy(e => run.Arrivals[balls[e]])];
        s.Arrivals = new int[entries.Length];
        for (var (rank, before) = (0, 0); rank < s.Order.Length; rank++) before = s.Arrivals[s.Order[rank]] = Math.Max(before + 1, Ms(run.Arrivals[balls[s.Order[rank]]]));
        s.Paths = [.. balls.Select((b, e) =>
        {
            var path = new List<int>();
            for (var frame = 0; path.Count == 0 || (frame - 1) * FrameMs <= s.Arrivals[e]; frame++)
            {
                var (x, y) = run.At(b, Raced(frame * FrameMs / 1000.0));
                path.Add((int)Math.Round(x * 10));
                path.Add((int)Math.Round(y * 10));
            }

            return path.ToArray();
        })];
        s.Moments = [.. run.Moments.Select(m => new[] { EntryOf(m.Ball), m.Rocket ? 1 : 0, Ms(m.From), Ms(m.To) })];
        s.Changes = [.. run.Changes(s.First).Select(c => new[] { Ms(c.Time), EntryOf(c.Ball) })];
        s.DoorAt = Ms(run.DoorAt);
        s.Slow = [Ms(from), Ms(to)];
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
        => [.. s.Order.Select((e, rank) => new DrawOutcome(e, s.Entries[e], Hit(s, rank) ? s.Prize : BoardText.Get("pinball_draw.rank", rank + 1), Hit(s, rank)))
            .OrderByDescending(o => o.Hit)];

    protected override object Show(PinballDrawState s, int seat) => new
    {
        entries = s.Entries,
        limits = Limits,
        leader = Leader(s),
        startedAt = s.StartedAt,
        first = s.First,
        count = s.Count,
        prize = s.Prize,
        dropAt = s.StartedAt == 0 ? 0 : s.StartedAt + CountdownMs,
        frameMs = FrameMs,
        width = PinballCourse.Width,
        height = s.Course?.Height ?? 0,
        ball = PinballCourse.Ball,
        pins = s.Course?.Pins ?? [],
        walls = s.Course?.Walls ?? [],
        spinners = s.Course?.Spinners ?? [],
        door = s.Course?.Door ?? [0, 0, 0],
        doorAt = s.DoorAt,
        slow = s.Slow,
        slowRate = SlowRate,
        moments = s.Moments,
        changes = s.Changes,
        paths = s.Paths,
        arrivals = s.Arrivals,
        order = s.Order,
        outcome = s.Result is null ? null : Outcome(s),
    };
}
