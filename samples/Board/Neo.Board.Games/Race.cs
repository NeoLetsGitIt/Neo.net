namespace Neo.Board.Games;

/// <summary>난이도를 고르고 혼자 풀거나, 같은 문제를 저마다의 판에서 겨루는 퍼즐의 공통 상태.</summary>
public abstract class RaceState : GameState
{
    /// <summary>난이도 0 쉬움 · 1 보통 · 2 어려움. 고르기 전에는 -1.</summary>
    public int Level = -1;

    public long StartedAt;
    public string? Ending;
}

/// <summary>
/// 맨 앞사람이 난이도를 고르면 모두 함께 시작하고, 먼저 다 푼 사람이 이긴다.
/// 컴퓨터가 대신 풀지 않는다 — 폰에서 잠깐 다른 앱을 보고 와도 판이 그대로 있다.
/// </summary>
public abstract class RaceGame<TState> : BoardGame<TState> where TState : RaceState, new()
{
    private static readonly RaceRules Race = BoardRules.Current.Race;
    protected static readonly string[] LevelNames = [BoardText.Get("race.easy"), BoardText.Get("race.normal"), BoardText.Get("race.hard")];

    /// <summary>문제를 만들어 모두의 판에 놓는다 (난이도는 이미 정해졌다).</summary>
    protected abstract void Begin(TState s, GameContext ctx);

    /// <summary>푸는 행동 하나 (난이도를 고른 뒤에만 불린다).</summary>
    protected abstract string? Solve(TState s, int seat, GameAction a, GameContext ctx);

    /// <summary>자리마다 푼 만큼.</summary>
    protected abstract int[] Scores(TState s);

    protected static int Leader(TState s) => Math.Max(0, Array.IndexOf(s.Away, false));

    protected override IReadOnlyList<int> Turn(TState s) => s.Level < 0 ? [Leader(s)] : [.. Enumerable.Range(0, s.Players)];

    protected override string? Play(TState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type != "level") return s.Level < 0 ? BoardText.Get("race.level_first") : Solve(s, seat, a, ctx);
        if (s.Level >= 0) return BoardText.Get("common.already_started");
        if (seat != Leader(s)) return BoardText.Get("race.choosing_level", s.Names[Leader(s)]);
        var level = a.Need("level");
        if (level is < 0 or > 2) return BoardText.Get("race.choose_level");
        Start(s, level, ctx);
        return null;
    }

    private void Start(TState s, int level, GameContext ctx)
    {
        s.Level = level;
        s.StartedAt = ctx.Now;
        Begin(s, ctx);
    }

    /// <summary>한 사람이 다 풀었다.</summary>
    protected void Solved(TState s, int seat, GameContext ctx, string more = "")
    {
        var seconds = (ctx.Now - s.StartedAt) / 1000;
        s.Ending = BoardText.Get("race.solved", s.Names[seat], seconds / 60, seconds % 60, more);
        s.Say(s.Ending);
        s.Finish(Scores(s), [seat]);
    }

    /// <summary>시간이 다 됐을 때만 온다: 난이도를 고르지 않았으면 보통으로 시작하고, 풀던 판이면 끝낸다.</summary>
    protected override void Auto(TState s, int seat, GameContext ctx)
    {
        if (s.Level < 0) { Start(s, 1, ctx); return; }
        s.Ending = Race.LimitMinutes == 60 ? BoardText.Get("race.hour_over") : BoardText.Get("race.minutes_over", Race.LimitMinutes);
        s.Say(s.Ending);
        if (s.Players > 1) s.FinishByScore(Scores(s));
        else s.Result = new GameResult(Scores(s), []);
    }

    protected override void TickCore(TState s, GameContext ctx)
    {
        if (ctx.Now < s.Deadline) return;
        Auto(s, 0, ctx);
        Changed(s, ctx);
    }

    protected override long? NextTickCore(TState s) => s.Deadline;

    protected override void Changed(TState s, GameContext ctx)
    {
        base.Changed(s, ctx);
        if (s.Result is null) s.Deadline = s.Level < 0 ? ctx.Now + Race.SetupMinutes * 60_000L : s.StartedAt + Race.LimitMinutes * 60_000L;
    }
}
