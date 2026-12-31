namespace Neo.Board.Games;

public sealed class LadderRide
{
    public int Entry;
    public long At;
}

public sealed class LadderDrawState : LuckyDrawState
{
    /// <summary>아래에 놓인 결과, 왼쪽부터.</summary>
    public string[] Prizes = [];

    /// <summary>가로대: (층, 왼쪽 세로줄). 위층부터.</summary>
    public int[][] Rungs = [];

    public List<LadderRide> Rides = [];
}

/// <summary>
/// 사다리 타기: 이름과 결과를 적으면 서버가 사다리를 놓고, 한 명씩(또는 한꺼번에) 내려간다.
/// 가로대는 아무렇게나 놓고 아래 결과의 자리를 고르게 섞으므로, 누구에게나 모든 결과의 확률이 같다.
/// </summary>
public sealed class LadderDraw : LuckyDraw<LadderDrawState>
{
    public const int Levels = 12;
    private static readonly LadderDrawRules Rules = BoardRules.Current.LadderDraw;

    public override GameInfo Info { get; } = new("ladder-draw", BoardText.Get("ladder_draw.name"), BoardText.Get("ladder_draw.summary"), 1, MostEntries, false);

    protected override IReadOnlyList<int> Turn(LadderDrawState s)
        => s.StartedAt == 0 ? base.Turn(s) : [.. Enumerable.Range(0, s.Players).Where(i => !s.Away[i] && Enumerable.Range(0, s.Entries.Length).Any(e => CanRide(s, i, e)))];

    /// <summary>내 이름은 내가, 나머지(와 자리를 비운 사람)는 준비한 사람이 출발시킨다.</summary>
    private static bool CanRide(LadderDrawState s, int seat, int entry)
    {
        if (s.Rides.Any(r => r.Entry == entry)) return false;
        return seat == Leader(s) || s.Entries[entry] == s.Names[seat];
    }

    protected override string? Configure(LadderDrawState s, GameAction a)
    {
        var prizes = a.Texts("prizes").Select(p => Label(p, BoardText.Get("ladder_draw.pass"))).ToArray();
        if (prizes.Length != a.Texts("names").Length) return BoardText.Get("ladder_draw.counts_differ");
        if (prizes.Contains(null)) return BoardText.Get("ladder_draw.prize_length", TextLength);
        s.Prizes = prizes!;
        return null;
    }

    protected override void Begin(LadderDrawState s, GameContext ctx)
    {
        var columns = s.Entries.Length;
        if (s.Prizes.Length != columns) s.Prizes = [.. Enumerable.Range(0, columns).Select(i => i == 0 ? BoardText.Get("common.win") : BoardText.Get("ladder_draw.pass"))];
        s.Prizes = [.. ctx.Rng.Shuffled(s.Prizes)];
        var rungs = new List<int[]>();
        for (var level = 0; level < Levels; level++)
            for (var c = ctx.Rng.Next(2); c < columns - 1; c++)
            {
                if (ctx.Rng.Next(100) >= Rules.RungPercent) continue;
                rungs.Add([level, c]);
                c++;   // 같은 층에서 이웃한 가로대가 이어지지 않게
            }

        // 옆 줄로 한 번도 갈 수 없는 자리는 없게
        for (var c = 0; c < columns - 1; c++)
        {
            if (rungs.Any(r => r[1] == c)) continue;
            var free = Enumerable.Range(0, Levels).Where(l => !rungs.Any(r => r[0] == l && Math.Abs(r[1] - c) <= 1)).ToList();
            if (free.Count > 0) rungs.Add([ctx.Rng.Pick(free), c]);
        }

        s.Rungs = [.. rungs.OrderBy(r => r[0]).ThenBy(r => r[1])];
    }

    /// <summary>한 줄이 지나는 길: (층, 세로줄)이 바뀌는 곳마다 [세로줄, 층]. 층 −1 은 맨 위, <see cref="Levels"/> 는 맨 아래.</summary>
    public static List<int[]> Path(int[][] rungs, int column)
    {
        List<int[]> path = [[column, -1]];
        foreach (var rung in rungs)
        {
            if (rung[1] != column && rung[1] != column - 1) continue;
            path.Add([column, rung[0]]);
            column = rung[1] == column ? column + 1 : column - 1;
            path.Add([column, rung[0]]);
        }

        path.Add([column, Levels]);
        return path;
    }

    protected override string? Play(LadderDrawState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type != "go" || s.StartedAt == 0) return base.Play(s, seat, a, ctx);
        if (a.Int("entry") is not { } entry)
        {
            if (seat != Leader(s)) return BoardText.Get("ladder_draw.only_leader");
            RideAll(s, ctx);
            return null;
        }

        if (entry < 0 || entry >= s.Entries.Length) return BoardText.Get("ladder_draw.choose_name");
        if (!CanRide(s, seat, entry)) return BoardText.Get("ladder_draw.cannot_ride");
        s.Rides.Add(new LadderRide { Entry = entry, At = ctx.Now });
        return null;
    }

    private static void RideAll(LadderDrawState s, GameContext ctx)
        => s.Rides.AddRange(Enumerable.Range(0, s.Entries.Length).Where(e => s.Rides.All(r => r.Entry != e)).ToList().Select(e => new LadderRide { Entry = e, At = ctx.Now }));

    private static bool AllGone(LadderDrawState s) => s.Rides.Count == s.Entries.Length;

    private static long EndAt(LadderDrawState s) => s.Rides.Max(r => r.At) + Rules.RideMs + Rules.LingerMs;

    protected override long? NextTickCore(LadderDrawState s) => s.StartedAt != 0 && AllGone(s) ? EndAt(s) : s.Deadline;

    protected override void TickCore(LadderDrawState s, GameContext ctx)
    {
        if (s.StartedAt == 0) { base.TickCore(s, ctx); return; }
        if (!AllGone(s))
        {
            if (ctx.Now < s.Deadline) return;
            RideAll(s, ctx);
        }
        else if (ctx.Now >= EndAt(s)) End(s, new int[s.Players], []);
        else return;
        Changed(s, ctx);
    }

    protected override void Changed(LadderDrawState s, GameContext ctx)
    {
        base.Changed(s, ctx);
        if (s.Result is null && s.StartedAt != 0 && !AllGone(s)) s.Deadline = ctx.Now + Rules.PickSeconds * 1000L;
    }

    /// <summary>걸리지 않은 것으로 치는 결과 (문구 파일의 이 두 낱말과 똑같이 적었을 때).</summary>
    private static bool IsMiss(string prize) => prize == BoardText.Get("ladder_draw.pass") || prize == BoardText.Get("ladder_draw.miss");

    protected override IReadOnlyList<DrawOutcome> Outcome(LadderDrawState s)
        => [.. s.Entries.Select((name, e) => (e, name, prize: s.Prizes[Path(s.Rungs, e)[^1][0]])).Select(o => new DrawOutcome(o.e, o.name, o.prize, !IsMiss(o.prize)))
            .OrderByDescending(o => o.Hit)];

    protected override object Show(LadderDrawState s, int seat) => new
    {
        entries = s.Entries,
        limits = Limits,
        leader = Leader(s),
        startedAt = s.StartedAt,
        levels = Levels,
        rideMs = Rules.RideMs,
        prizes = s.Prizes,

        // 첫 사람이 출발하기 전에는 가로대를 보내지 않는다 (화면에서는 구름이 가린다)
        rungs = s.Rides.Count > 0 ? s.Rungs : null,
        rides = s.Rides.Select(r => new { entry = r.Entry, at = r.At, path = Path(s.Rungs, r.Entry) }),
        mine = s.StartedAt == 0 || seat < 0 ? [] : Enumerable.Range(0, s.Entries.Length).Where(e => CanRide(s, seat, e)),
        outcome = s.Result is null ? null : Outcome(s),
    };
}
