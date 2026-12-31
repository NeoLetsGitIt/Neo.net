namespace Neo.Board.Games;

public sealed class FruitBellState : GameState
{
    /// <summary>엎어 둔 카드 (과일 0–3 × 10 + 개수 1–5). 맨 뒤가 맨 위.</summary>
    public List<int>[] Decks = [];

    /// <summary>앞에 펼친 카드.</summary>
    public List<int>[] Piles = [];

    public bool[] Out = [];
    public int Turn;
    public long FlippedAt;

    /// <summary>이 시각까지의 종은 조금 늦은 것으로 보고 벌칙 없이 넘긴다.</summary>
    public long RingGraceUntil;

    /// <summary>마지막 종: 누른 자리 · 성공 여부 · 얻은(잃은) 장수 · 순번.</summary>
    public int LastRinger = -1;
    public bool LastRight;
    public int LastCards;
    public int Rings;
}

/// <summary>
/// 과일 종치기: 차례로 한 장씩 뒤집다가 펼쳐진 맨 위 카드들에서 같은 과일이 정확히 5개면 누구나 종을 친다.
/// 순서는 서버에 닿은 순서 — 방마다 한 번에 하나씩 처리하므로 동시에 눌러도 한 사람만 이긴다.
/// </summary>
public sealed class FruitBell : BoardGame<FruitBellState>
{
    private static readonly FruitBellRules Rules = BoardRules.Current.FruitBell;

    public override GameInfo Info { get; } = new("fruit-bell", BoardText.Get("fruit_bell.name"), BoardText.Get("fruit_bell.summary"), 2, 6, true);

    protected override IReadOnlyList<int> Turn(FruitBellState s) => [s.Turn];

    protected override void Setup(FruitBellState s, GameContext ctx)
    {
        int[] counts = [1, 1, 1, 1, 1, 2, 2, 2, 3, 3, 3, 4, 4, 5];
        var cards = ctx.Rng.Shuffled(Enumerable.Range(0, 4).SelectMany(f => counts.Select(n => f * 10 + n)));
        s.Decks = [.. s.Names.Select((_, i) => cards.Where((_, c) => c % s.Players == i).ToList())];
        s.Piles = [.. s.Names.Select(_ => new List<int>())];
        s.Out = new bool[s.Players];
        s.Turn = ctx.Rng.Next(s.Players);
    }

    public static bool ShouldRing(FruitBellState s)
        => s.Piles.Where(p => p.Count > 0).Select(p => p[^1]).GroupBy(c => c / 10).Any(g => g.Sum(c => c % 10) == 5);

    protected override string? Play(FruitBellState s, int seat, GameAction a, GameContext ctx)
    {
        switch (a.Type)
        {
            case "flip":
                if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
                if (ctx.Now < s.FlippedAt + Rules.FlipGapMs) return BoardText.Get("fruit_bell.slow_down");
                Flip(s, seat, ctx);
                return null;
            case "ring":
                if (s.Out[seat]) return BoardText.Get("fruit_bell.out_already");
                if (ctx.Now < s.RingGraceUntil) return BoardText.Get("fruit_bell.too_late");
                Ring(s, seat, ctx);
                return null;
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private static void Flip(FruitBellState s, int seat, GameContext ctx)
    {
        s.Piles[seat].Add(s.Decks[seat].Pop());
        s.FlippedAt = ctx.Now;
        Next(s);
    }

    private static void Ring(FruitBellState s, int seat, GameContext ctx)
    {
        s.LastRinger = seat;
        s.Rings++;
        s.LastRight = ShouldRing(s);
        if (s.LastRight)
        {
            var won = ctx.Rng.Shuffled(s.Piles.SelectMany(p => p));
            foreach (var pile in s.Piles) pile.Clear();
            s.Decks[seat].InsertRange(0, won);
            s.LastCards = won.Count;
            s.RingGraceUntil = ctx.Now + Rules.LateRingMs;
            s.FlippedAt = ctx.Now;
            s.Say(BoardText.Get("fruit_bell.ring_right", s.Names[seat], won.Count));

            // 셋 이상으로 시작해 둘만 남았으면 이 종이 마지막
            if (s.Players > 2 && s.Out.Count(o => !o) == 2) { End(s); return; }
            s.Turn = seat;
            return;
        }

        var others = Enumerable.Range(0, s.Players).Where(i => i != seat && !s.Out[i]).ToList();
        s.LastCards = 0;
        foreach (var other in others.TakeWhile(_ => s.Decks[seat].Count > 0))
        {
            s.Decks[other].Insert(0, s.Decks[seat].Pop());
            s.LastCards++;
        }

        s.Say(BoardText.Get("fruit_bell.ring_wrong", s.Names[seat], s.LastCards));
        if (s.Turn == seat && s.Decks[seat].Count == 0) Next(s);
    }

    private static void Next(FruitBellState s)
    {
        for (var i = 0; i < s.Players; i++)
        {
            s.Turn = (s.Turn + 1) % s.Players;
            if (s.Out[s.Turn]) continue;
            if (s.Decks[s.Turn].Count > 0) break;
            s.Out[s.Turn] = true;
            s.Say(BoardText.Get("fruit_bell.out_no_cards", s.Names[s.Turn]));
        }

        if (s.Out.Count(o => !o) <= 1 || s.Decks[s.Turn].Count == 0) End(s);
    }

    private static void End(FruitBellState s)
    {
        var scores = Enumerable.Range(0, s.Players).Select(i => s.Out[i] ? 0 : s.Decks[i].Count + s.Piles[i].Count).ToArray();
        s.FinishByScore(scores);
    }

    protected override void Auto(FruitBellState s, int seat, GameContext ctx) => Flip(s, seat, ctx);

    protected override void Changed(FruitBellState s, GameContext ctx)
    {
        var deadline = s.Deadline;
        base.Changed(s, ctx);

        // 종은 차례와 상관없다 — 틀린 종으로 뒤집기 제한 시간이 늘어나지 않게
        if (s.Result is null && deadline > ctx.Now && s.FlippedAt != ctx.Now && !s.LastRight) s.Deadline = deadline;
    }

    protected override object Show(FruitBellState s, int seat) => new
    {
        tops = s.Piles.Select(p => p.Count > 0 ? p[^1] : (int?)null),
        piles = s.Piles.Select(p => p.Count),
        decks = s.Decks.Select(d => d.Count),
        @out = s.Out,
        turn = s.Turn,
        lastRinger = s.LastRinger,
        lastRight = s.LastRight,
        lastCards = s.LastCards,
        rings = s.Rings,
        flipReadyAt = s.FlippedAt + Rules.FlipGapMs,
    };
}
