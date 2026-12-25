namespace Neo.Board.Games;

/// <summary>개발 카드: 보석 색 0–4 (다이아 · 사파이어 · 에메랄드 · 루비 · 오닉스).</summary>
public sealed record GemCard(int Id, int Tier, int Points, int Bonus, int[] Cost);

public sealed class GemMerchantState : GameState
{
    public List<int>[] Decks = [];

    /// <summary>[단계][칸] 펼친 카드 (빈 칸은 -1).</summary>
    public int[][] Market = [];

    public List<int> Nobles = [];

    /// <summary>색 0–4 와 황금(5).</summary>
    public int[] Bank = [];

    public int[][] Gems = [];
    public List<int>[] Cards = [];
    public List<int>[] Reserved = [];

    /// <summary>더미에서 몰래 예약한 카드 — 남에게는 단계만 보인다.</summary>
    public List<int> Secret = [];

    public List<int>[] Visits = [];
    public int Turn;
    public int First;

    /// <summary>토큰이 10개를 넘어 돌려놓는 중.</summary>
    public bool Returning;

    public bool LastRound;
}

/// <summary>보석 상인: 보석을 모아 카드를 사고, 산 카드가 다음 카드를 싸게 만든다. 15점이 나온 라운드까지 두고 가장 높은 점수가 이긴다. 카드 구성은 새로 짠 것이다.</summary>
public sealed class GemMerchant : BoardGame<GemMerchantState>
{
    public const int Gold = 5;
    public const int GoalPoints = 15;

    // 색을 한 칸씩 돌려 다섯 장씩 만든다: [점수, 비용(보너스 색에서 1 · 2 · 3 · 4칸 떨어진 색, 같은 색)]
    private static readonly int[][][] Patterns =
    [
        [[0, 1, 1, 1, 1, 0], [0, 2, 1, 1, 0, 0], [0, 0, 3, 0, 0, 0], [0, 2, 0, 2, 0, 0], [0, 1, 0, 0, 2, 1], [0, 0, 1, 3, 1, 0], [0, 2, 2, 0, 1, 0], [1, 0, 0, 0, 4, 0]],
        [[1, 3, 2, 2, 0, 0], [1, 0, 3, 0, 3, 2], [2, 0, 0, 5, 0, 0], [2, 1, 4, 0, 2, 0], [2, 5, 0, 3, 0, 0], [3, 0, 0, 0, 0, 6]],
        [[3, 3, 3, 5, 3, 0], [4, 0, 7, 0, 0, 0], [4, 3, 6, 0, 0, 3], [5, 0, 7, 0, 0, 3]],
    ];

    public static IReadOnlyList<GemCard> AllCards { get; } = Build();

    /// <summary>귀족(각 3점)이 찾아오는 조건: 색별 카드 수.</summary>
    public static IReadOnlyList<int[]> AllNobles { get; } =
    [
        [4, 4, 0, 0, 0], [0, 4, 4, 0, 0], [0, 0, 4, 4, 0], [0, 0, 0, 4, 4], [4, 0, 0, 0, 4],
        [3, 3, 3, 0, 0], [0, 3, 3, 3, 0], [0, 0, 3, 3, 3], [3, 0, 0, 3, 3], [3, 3, 0, 0, 3],
    ];

    private static readonly string[] GemNames = ["다이아", "사파이어", "에메랄드", "루비", "오닉스", "황금"];

    public override GameInfo Info { get; } = new("gem-merchant", "보석 상인", "보석으로 카드를 사고, 카드로 더 비싼 카드를 사는 엔진을 키우세요.", 2, 4, false);

    protected override int TurnSeconds => 90;

    private static List<GemCard> Build()
    {
        var cards = new List<GemCard>();
        for (var tier = 0; tier < 3; tier++)
        {
            foreach (var p in Patterns[tier])
            {
                for (var color = 0; color < 5; color++)
                {
                    var cost = new int[5];
                    for (var i = 0; i < 5; i++) cost[(color + 1 + i) % 5] = p[1 + i];
                    cards.Add(new GemCard(cards.Count, tier, p[0], color, cost));
                }
            }
        }

        return cards;
    }

    protected override IReadOnlyList<int> Turn(GemMerchantState s) => [s.Turn];

    protected override void Setup(GemMerchantState s, GameContext ctx)
    {
        s.Decks = [.. Enumerable.Range(0, 3).Select(t => ctx.Rng.Shuffled(AllCards.Where(c => c.Tier == t).Select(c => c.Id)))];
        s.Market = [.. s.Decks.Select(d => Enumerable.Range(0, 4).Select(_ => d.Pop()).ToArray())];
        s.Nobles = [.. ctx.Rng.Shuffled(Enumerable.Range(0, AllNobles.Count)).Take(s.Players + 1)];
        var each = s.Players switch { 2 => 4, 3 => 5, _ => 7 };
        s.Bank = [each, each, each, each, each, 5];
        s.Gems = [.. s.Names.Select(_ => new int[6])];
        s.Cards = [.. s.Names.Select(_ => new List<int>())];
        s.Reserved = [.. s.Names.Select(_ => new List<int>())];
        s.Visits = [.. s.Names.Select(_ => new List<int>())];
        s.First = s.Turn = ctx.Rng.Next(s.Players);
    }

    public static int[] Bonuses(GemMerchantState s, int seat)
    {
        var bonus = new int[5];
        foreach (var id in s.Cards[seat]) bonus[AllCards[id].Bonus]++;
        return bonus;
    }

    public static int Score(GemMerchantState s, int seat) => s.Cards[seat].Sum(id => AllCards[id].Points) + s.Visits[seat].Count * 3;

    /// <summary>낼 토큰 (모자란 색은 황금으로). 살 수 없으면 null.</summary>
    public static int[]? Payment(GemMerchantState s, int seat, int cardId)
    {
        var bonus = Bonuses(s, seat);
        var pay = new int[6];
        for (var c = 0; c < 5; c++)
        {
            var need = Math.Max(0, AllCards[cardId].Cost[c] - bonus[c]);
            pay[c] = Math.Min(need, s.Gems[seat][c]);
            pay[Gold] += need - pay[c];
        }

        return pay[Gold] <= s.Gems[seat][Gold] ? pay : null;
    }

    protected override string? Play(GemMerchantState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return "내 차례가 아닙니다.";
        if (s.Returning)
        {
            if (a.Type != "return") return "토큰을 10개까지 돌려놓으세요.";
            var back = a.Ints("gems");
            if (back.Length != 6 || back.Any(n => n < 0) || back.Where((n, i) => n > s.Gems[seat][i]).Any()) return "가진 토큰만 돌려놓을 수 있습니다.";
            if (s.Gems[seat].Sum() - back.Sum() != 10) return "정확히 10개가 남아야 합니다.";
            Move(s.Gems[seat], s.Bank, back);
            s.Returning = false;
            EndTurn(s, seat);
            return null;
        }

        switch (a.Type)
        {
            case "take":
                var colors = a.Ints("colors");
                if (TakeError(s, colors) is { } error) return error;
                Take(s, seat, colors);
                return null;
            case "reserve":
                if (s.Reserved[seat].Count >= 3) return "예약은 세 장까지입니다.";
                if (a.Int("card") is { } wanted)
                {
                    if (!s.Market.Any(row => row.Contains(wanted)) || wanted < 0) return "펼쳐진 카드가 아닙니다.";
                    Reserve(s, seat, wanted);
                    return null;
                }

                var tier = a.Need("tier");
                if (tier is < 0 or > 2 || s.Decks[tier].Count == 0) return "그 더미는 비었습니다.";
                var drawn = s.Decks[tier].Pop();
                s.Secret.Add(drawn);
                Reserve(s, seat, drawn);
                return null;
            case "buy":
                var id = a.Need("card");
                if (id < 0 || (!s.Reserved[seat].Contains(id) && !s.Market.Any(row => row.Contains(id)))) return "살 수 있는 카드가 아닙니다.";
                if (Payment(s, seat, id) is not { } pay) return "보석이 모자랍니다.";
                Buy(s, seat, id, pay);
                return null;
            case "pass":
                if (CanAct(s, seat)) return "할 수 있는 행동이 있으면 넘길 수 없습니다.";
                s.Say($"{s.Names[seat]} — 넘기기");
                EndTurn(s, seat);
                return null;
            default: return "알 수 없는 행동입니다.";
        }
    }

    private static bool CanAct(GemMerchantState s, int seat)
        => s.Bank.Take(5).Any(n => n > 0) || (s.Reserved[seat].Count < 3 && (s.Market.Any(r => r.Any(c => c >= 0)) || s.Decks.Any(d => d.Count > 0)))
           || s.Reserved[seat].Concat(s.Market.SelectMany(r => r)).Any(c => c >= 0 && Payment(s, seat, c) is not null);

    private static string? TakeError(GemMerchantState s, int[] colors)
    {
        if (colors.Any(c => c is < 0 or > 4)) return "황금은 예약할 때만 받습니다.";
        if (colors.Length == 2 && colors[0] == colors[1]) return s.Bank[colors[0]] >= 4 ? null : "같은 색 두 개는 네 개 이상 남았을 때만 가져갈 수 있습니다.";
        if (colors.Length is < 1 or > 3 || colors.Distinct().Count() != colors.Length) return "서로 다른 색 세 개, 또는 같은 색 두 개를 고르세요.";
        if (colors.Any(c => s.Bank[c] == 0)) return "은행에 없는 보석입니다.";
        return colors.Length < Math.Min(3, s.Bank.Take(5).Count(n => n > 0)) ? "서로 다른 색 세 개를 고르세요." : null;
    }

    private static void Move(int[] from, int[] to, int[] amount)
    {
        for (var i = 0; i < 6; i++) { from[i] -= amount[i]; to[i] += amount[i]; }
    }

    private static void Take(GemMerchantState s, int seat, int[] colors)
    {
        var amount = new int[6];
        foreach (var c in colors) amount[c]++;
        Move(s.Bank, s.Gems[seat], amount);
        s.Say($"{s.Names[seat]} — {string.Join(" · ", colors.Select(c => GemNames[c]))} 가져가기");
        AfterTokens(s, seat);
    }

    private static void Reserve(GemMerchantState s, int seat, int card)
    {
        Refill(s, card);
        s.Reserved[seat].Add(card);
        if (s.Bank[Gold] > 0) { s.Bank[Gold]--; s.Gems[seat][Gold]++; }
        s.Say($"{s.Names[seat]} — {AllCards[card].Tier + 1}단계 카드 예약");
        AfterTokens(s, seat);
    }

    private static void AfterTokens(GemMerchantState s, int seat)
    {
        if (s.Gems[seat].Sum() > 10) s.Returning = true;
        else EndTurn(s, seat);
    }

    private static void Refill(GemMerchantState s, int card)
    {
        for (var t = 0; t < 3; t++)
        {
            var at = Array.IndexOf(s.Market[t], card);
            if (at >= 0) s.Market[t][at] = s.Decks[t].Count > 0 ? s.Decks[t].Pop() : -1;
        }
    }

    private static void Buy(GemMerchantState s, int seat, int id, int[] pay)
    {
        Move(s.Gems[seat], s.Bank, pay);
        if (!s.Reserved[seat].Remove(id)) Refill(s, id);
        s.Cards[seat].Add(id);
        s.Say($"{s.Names[seat]} — {GemNames[AllCards[id].Bonus]} 카드 구입{(AllCards[id].Points > 0 ? $" (+{AllCards[id].Points}점)" : "")}");
        EndTurn(s, seat);
    }

    private static void EndTurn(GemMerchantState s, int seat)
    {
        var bonus = Bonuses(s, seat);
        var noble = s.Nobles.FindIndex(n => AllNobles[n].Zip(bonus).All(p => p.Second >= p.First));
        if (noble >= 0)
        {
            s.Visits[seat].Add(s.Nobles[noble]);
            s.Nobles.RemoveAt(noble);
            s.Say($"{s.Names[seat]} — 귀족 방문! +3점");
        }

        if (!s.LastRound && Score(s, seat) >= GoalPoints)
        {
            s.LastRound = true;
            s.Say($"{s.Names[seat]} {Score(s, seat)}점 — 이번 라운드가 마지막입니다.");
        }

        s.Turn = (s.Turn + 1) % s.Players;
        if (!s.LastRound || s.Turn != s.First) return;

        // 동점이면 카드를 적게 산 쪽
        var scores = Enumerable.Range(0, s.Players).Select(i => Score(s, i)).ToArray();
        var best = Enumerable.Range(0, s.Players).Max(i => (scores[i], -s.Cards[i].Count));
        s.Finish(scores, [.. Enumerable.Range(0, s.Players).Where(i => (scores[i], -s.Cards[i].Count) == best)]);
    }

    protected override void Auto(GemMerchantState s, int seat, GameContext ctx)
    {
        if (s.Returning)
        {
            var back = new int[6];
            while (s.Gems[seat].Sum() - back.Sum() > 10)
                back[Enumerable.Range(0, 5).Where(c => s.Gems[seat][c] > back[c]).MaxBy(c => s.Gems[seat][c] - back[c])]++;
            Move(s.Gems[seat], s.Bank, back);
            s.Returning = false;
            EndTurn(s, seat);
            return;
        }

        var visible = s.Reserved[seat].Concat(s.Market.SelectMany(r => r)).Where(c => c >= 0).ToList();
        var buy = visible.Where(c => Payment(s, seat, c) is not null).OrderByDescending(c => AllCards[c].Points).ThenByDescending(c => AllCards[c].Tier).Cast<int?>().FirstOrDefault();
        if (buy is { } id) { Buy(s, seat, id, Payment(s, seat, id)!); return; }

        // 가장 적게 모자란 카드에 필요한 색부터
        var bonus = Bonuses(s, seat);
        int Missing(int card, int c) => Math.Max(0, AllCards[card].Cost[c] - bonus[c] - s.Gems[seat][c]);
        var goal = visible.Count > 0 ? visible.MinBy(card => Enumerable.Range(0, 5).Sum(c => Missing(card, c))) : -1;
        var available = Enumerable.Range(0, 5).Where(c => s.Bank[c] > 0).OrderByDescending(c => goal < 0 ? 0 : Missing(goal, c)).ToList();
        if (available.Count > 0 && s.Gems[seat].Sum() < 10) { Take(s, seat, [.. available.Take(3)]); return; }
        if (s.Reserved[seat].Count < 3 && s.Market.SelectMany(r => r).Any(c => c >= 0)) { Reserve(s, seat, ctx.Rng.Pick(s.Market.SelectMany(r => r).Where(c => c >= 0).ToList())); return; }
        if (available.Count > 0) { Take(s, seat, [.. available.Take(3)]); return; }
        s.Say($"{s.Names[seat]} — 넘기기");
        EndTurn(s, seat);
    }

    protected override object Show(GemMerchantState s, int seat) => new
    {
        market = s.Market.Select(row => row.Select(c => c < 0 ? null : AllCards[c])),
        decks = s.Decks.Select(d => d.Count),
        nobles = s.Nobles.Select(n => new { id = n, need = AllNobles[n] }),
        bank = s.Bank,
        gems = s.Gems,
        bonuses = Enumerable.Range(0, s.Players).Select(i => Bonuses(s, i)),
        scores = Enumerable.Range(0, s.Players).Select(i => Score(s, i)),
        cardCounts = s.Cards.Select(c => c.Count),
        nobleCounts = s.Visits.Select(v => v.Count),
        reserved = s.Reserved.Select((list, p) => list.Select(c => p == seat || !s.Secret.Contains(c) ? (object)AllCards[c] : new { tier = AllCards[c].Tier, hidden = true })),
        buyable = seat < 0 ? [] : s.Reserved[seat].Concat(s.Market.SelectMany(r => r)).Where(c => c >= 0 && Payment(s, seat, c) is not null).ToArray(),
        canPass = seat == s.Turn && !s.Returning && !CanAct(s, seat),
        turn = s.Turn,
        returning = s.Returning,
        lastRound = s.LastRound,
    };
}
