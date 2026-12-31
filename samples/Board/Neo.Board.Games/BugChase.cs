namespace Neo.Board.Games;

/// <summary>돌릴 수 있는 식기: 격자점(R, C)을 중심으로 두 칸 길이의 벽. 0 포크 · 1 나이프 · 2 숟가락.</summary>
public sealed class Cutlery
{
    public int R;
    public int C;
    public int Kind;
    public bool Vertical;
}

public sealed class BugChaseState : GameState
{
    public Cutlery[] Pieces = [];
    public int BugR = 3;
    public int BugC = 3;
    public int FromR = 3;
    public int FromC = 3;
    public long MovedAt;
    public int[] Caught = [];
    public int Turn;

    /// <summary>주사위: 0–2 식기 종류, 3 아무거나.</summary>
    public int Die;

    public int LastCatch = -1;
    public int LastPiece = -1;
}

/// <summary>
/// 벌레 몰이: 8×8 식탁 위의 벌레가 스스로 기어다닌다. 차례마다 주사위가 가리키는 식기 하나를 90도 돌려 벌레를 내 모서리 함정으로 몬다. 먼저 5번 잡으면 이긴다.
/// 식기는 체스판처럼 한 칸 건너 놓여 있어 서로 겹치지 않고, 어떻게 돌려도 모서리 함정의 입구 하나는 열려 있다.
/// </summary>
public sealed class BugChase : BoardGame<BugChaseState>
{
    public const int Size = 8;
    private static readonly BugChaseRules Rules = BoardRules.Current.BugChase;

    private static readonly (int R, int C)[] Traps = [(0, 0), (7, 7), (0, 7), (7, 0)];

    public override GameInfo Info { get; } = new("bug-chase", BoardText.Get("bug_chase.name"), BoardText.Get("bug_chase.summary"), 2, 4, true);

    protected override IReadOnlyList<int> Turn(BugChaseState s) => [s.Turn];

    protected override void Setup(BugChaseState s, GameContext ctx)
    {
        var points = (from r in Enumerable.Range(1, Size - 1) from c in Enumerable.Range(1, Size - 1) where (r + c) % 2 == 0 && (r, c) != (4, 4) select (r, c)).ToList();
        var kinds = ctx.Rng.Shuffled(points.Select((_, i) => i % 3));
        s.Pieces = [.. points.Select((p, i) => new Cutlery { R = p.r, C = p.c, Kind = kinds[i], Vertical = ctx.Rng.Next(2) == 0 })];
        s.Caught = new int[s.Players];
        s.Turn = ctx.Rng.Next(s.Players);
        s.Die = Roll(ctx);
        Center(s, ctx);
    }

    private static int Roll(GameContext ctx) => Math.Min(3, ctx.Rng.Next(7) / 2);

    private static void Center(BugChaseState s, GameContext ctx)
    {
        s.BugR = s.FromR = ctx.Rng.Next(3, 5);
        s.BugC = s.FromC = ctx.Rng.Next(3, 5);
        s.MovedAt = ctx.Now + 700;
    }

    /// <summary>이웃한 두 칸 사이에 식기가 있는가.</summary>
    public static bool Blocked(BugChaseState s, int r, int c, int dr, int dc)
    {
        // 옆 칸으로: x = max(c, c+dc) 세로선의 r..r+1 구간 / 위아래로: y = max(r, r+dr) 가로선의 c..c+1 구간
        var line = dc != 0 ? Math.Max(c, c + dc) : Math.Max(r, r + dr);
        return dc != 0
            ? s.Pieces.Any(p => p.Vertical && p.C == line && (p.R == r || p.R == r + 1))
            : s.Pieces.Any(p => !p.Vertical && p.R == line && (p.C == c || p.C == c + 1));
    }

    protected override string? Play(BugChaseState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        if (a.Type != "rotate") return BoardText.Get("common.unknown_action");
        var piece = a.Need("piece");
        if (piece < 0 || piece >= s.Pieces.Length) return BoardText.Get("bug_chase.choose_tool");
        if (s.Die != 3 && s.Pieces[piece].Kind != s.Die) return BoardText.Get("bug_chase.wrong_tool");
        Rotate(s, piece, ctx);
        return null;
    }

    private static void Rotate(BugChaseState s, int piece, GameContext ctx)
    {
        s.Pieces[piece].Vertical = !s.Pieces[piece].Vertical;
        s.LastPiece = piece;
        s.Turn = (s.Turn + 1) % s.Players;
        s.Die = Roll(ctx);
    }

    protected override void Auto(BugChaseState s, int seat, GameContext ctx)
        => Rotate(s, ctx.Rng.Pick(Enumerable.Range(0, s.Pieces.Length).Where(i => s.Die == 3 || s.Pieces[i].Kind == s.Die).ToList()), ctx);

    protected override long? NextTickCore(BugChaseState s) => Math.Min(base.NextTickCore(s) ?? long.MaxValue, s.MovedAt + Rules.StepMs);

    protected override void TickCore(BugChaseState s, GameContext ctx)
    {
        base.TickCore(s, ctx);
        if (s.Result is not null || ctx.Now < s.MovedAt + Rules.StepMs) return;
        Step(s, ctx);
        s.Version++;
    }

    private static void Step(BugChaseState s, GameContext ctx)
    {
        var (dr, dc) = (s.BugR - s.FromR, s.BugC - s.FromC);
        (int R, int C)[] directions = [(-1, 0), (0, 1), (1, 0), (0, -1)];
        var open = directions.Where(d =>
        {
            var (r, c) = (s.BugR + d.R, s.BugC + d.C);
            var trap = Array.IndexOf(Traps, (r, c));
            return r is >= 0 and < Size && c is >= 0 and < Size && trap < s.Players && !Blocked(s, s.BugR, s.BugC, d.R, d.C);
        }).ToList();
        s.MovedAt = ctx.Now;
        if (open.Count == 0) { (s.FromR, s.FromC) = (s.BugR, s.BugC); return; }   // 갇혔다 — 누가 돌려 줄 때까지

        var ahead = open.Where(d => d != (-dr, -dc)).ToList();
        var go = ahead.Count == 0 ? open[0] : ahead.Contains((dr, dc)) && ctx.Rng.Next(100) < Rules.StraightPercent ? (dr, dc) : ctx.Rng.Pick(ahead);
        (s.FromR, s.FromC) = (s.BugR, s.BugC);
        (s.BugR, s.BugC) = (s.BugR + go.Item1, s.BugC + go.Item2);

        var caught = Array.IndexOf(Traps, (s.BugR, s.BugC));
        if (caught < 0) return;
        s.Caught[caught]++;
        s.LastCatch = caught;
        s.Say(BoardText.Get("bug_chase.caught", s.Names[caught], s.Caught[caught], Rules.Goal));
        if (s.Caught[caught] >= Rules.Goal) s.Finish([.. s.Caught], [caught]);
        else Center(s, ctx);
    }

    protected override object Show(BugChaseState s, int seat) => new
    {
        pieces = s.Pieces.Select(p => new[] { p.R, p.C, p.Kind, p.Vertical ? 1 : 0 }),
        bug = new[] { s.BugR, s.BugC, s.FromR, s.FromC },
        movedAt = s.MovedAt,
        stepMs = Rules.StepMs,
        caught = s.Caught,
        goal = Rules.Goal,
        turn = s.Turn,
        die = s.Die,
        lastCatch = s.LastCatch,
        lastPiece = s.LastPiece,
    };
}
