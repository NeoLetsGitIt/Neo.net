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
    /// <summary>토큰 여섯 가지 가운데 황금의 번호.</summary>
    public const int Gold = 5;
    private static GemMerchantRules Rules => BoardRules.Current.GemMerchant;

    private static readonly Derived<IReadOnlyList<GemCard>> CardsNow = new(Build);
    public static IReadOnlyList<GemCard> AllCards => CardsNow.Value;

    /// <summary>귀족(각 3점)이 찾아오는 조건: 색별 카드 수.</summary>
    public static IReadOnlyList<int[]> AllNobles => Rules.Nobles;

    private static string[] GemNames => [BoardText.Get("gem_merchant.diamond"), BoardText.Get("gem_merchant.sapphire"), BoardText.Get("gem_merchant.emerald"), BoardText.Get("gem_merchant.ruby"), BoardText.Get("gem_merchant.onyx"), BoardText.Get("gem_merchant.gold")];

    public override GameInfo Info => new("gem-merchant", BoardText.Get("gem_merchant.name"), BoardText.Get("gem_merchant.summary"), 2, 4, false);

    private static List<GemCard> Build()
    {
        var cards = new List<GemCard>();
        for (var tier = 0; tier < 3; tier++)
        {
            foreach (var p in Rules.Cards[tier])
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
        var each = Rules.Gems[s.Players];
        s.Bank = [each, each, each, each, each, Rules.Gold];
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

    public static int Score(GemMerchantState s, int seat) => s.Cards[seat].Sum(id => AllCards[id].Points) + s.Visits[seat].Count * Rules.NoblePoints;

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
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        if (s.Returning)
        {
            if (a.Type != "return") return BoardText.Get("gem_merchant.return_down_to", Rules.MostTokens);
            var back = a.Ints("gems");
            if (back.Length != 6 || back.Any(n => n < 0) || back.Where((n, i) => n > s.Gems[seat][i]).Any()) return BoardText.Get("gem_merchant.only_own_tokens");
            if (s.Gems[seat].Sum() - back.Sum() != Rules.MostTokens) return BoardText.Get("gem_merchant.must_remain", Rules.MostTokens);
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
                if (s.Reserved[seat].Count >= Rules.MostReserved) return BoardText.Get("gem_merchant.most_reserved", Rules.MostReserved);
                if (a.Int("card") is { } wanted)
                {
                    if (!s.Market.Any(row => row.Contains(wanted)) || wanted < 0) return BoardText.Get("gem_merchant.not_open");
                    Reserve(s, seat, wanted);
                    return null;
                }

                var tier = a.Need("tier");
                if (tier is < 0 or > 2 || s.Decks[tier].Count == 0) return BoardText.Get("gem_merchant.pile_empty");
                var drawn = s.Decks[tier].Pop();
                s.Secret.Add(drawn);
                Reserve(s, seat, drawn);
                return null;
            case "buy":
                var id = a.Need("card");
                if (id < 0 || (!s.Reserved[seat].Contains(id) && !s.Market.Any(row => row.Contains(id)))) return BoardText.Get("gem_merchant.cannot_buy");
                if (Payment(s, seat, id) is not { } pay) return BoardText.Get("gem_merchant.too_few_gems");
                Buy(s, seat, id, pay);
                return null;
            case "pass":
                if (CanAct(s, seat)) return BoardText.Get("gem_merchant.cannot_pass");
                s.Say(BoardText.Get("gem_merchant.passed", s.Names[seat]));
                EndTurn(s, seat);
                return null;
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private static bool CanAct(GemMerchantState s, int seat)
        => s.Bank.Take(5).Any(n => n > 0) || (s.Reserved[seat].Count < Rules.MostReserved && (s.Market.Any(r => r.Any(c => c >= 0)) || s.Decks.Any(d => d.Count > 0)))
           || s.Reserved[seat].Concat(s.Market.SelectMany(r => r)).Any(c => c >= 0 && Payment(s, seat, c) is not null);

    private static string? TakeError(GemMerchantState s, int[] colors)
    {
        if (colors.Any(c => c is < 0 or > 4)) return BoardText.Get("gem_merchant.gold_only_reserve");
        if (colors.Length == 2 && colors[0] == colors[1]) return s.Bank[colors[0]] >= Rules.PairNeeds ? null : BoardText.Get("gem_merchant.pair_needs", Rules.PairNeeds);
        if (colors.Length is < 1 or > 3 || colors.Distinct().Count() != colors.Length) return BoardText.Get("gem_merchant.choose_three_or_pair");
        if (colors.Any(c => s.Bank[c] == 0)) return BoardText.Get("gem_merchant.not_in_bank");
        return colors.Length < Math.Min(3, s.Bank.Take(5).Count(n => n > 0)) ? BoardText.Get("gem_merchant.choose_three") : null;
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
        s.Say(BoardText.Get("gem_merchant.took", s.Names[seat], string.Join(" · ", colors.Select(c => GemNames[c]))));
        AfterTokens(s, seat);
    }

    private static void Reserve(GemMerchantState s, int seat, int card)
    {
        Refill(s, card);
        s.Reserved[seat].Add(card);
        if (s.Bank[Gold] > 0) { s.Bank[Gold]--; s.Gems[seat][Gold]++; }
        s.Say(BoardText.Get("gem_merchant.reserved_card", s.Names[seat], AllCards[card].Tier + 1));
        AfterTokens(s, seat);
    }

    private static void AfterTokens(GemMerchantState s, int seat)
    {
        if (s.Gems[seat].Sum() > Rules.MostTokens) s.Returning = true;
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
        s.Say(BoardText.Get("gem_merchant.bought", s.Names[seat], GemNames[AllCards[id].Bonus], AllCards[id].Points > 0 ? BoardText.Get("gem_merchant.bonus_points", AllCards[id].Points) : ""));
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
            s.Say(BoardText.Get("gem_merchant.noble_visit", s.Names[seat], Rules.NoblePoints));
        }

        if (!s.LastRound && Score(s, seat) >= Rules.GoalPoints)
        {
            s.LastRound = true;
            s.Say(BoardText.Get("gem_merchant.last_round_starts", s.Names[seat], Score(s, seat)));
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
            while (s.Gems[seat].Sum() - back.Sum() > Rules.MostTokens)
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
        if (available.Count > 0 && s.Gems[seat].Sum() < Rules.MostTokens) { Take(s, seat, [.. available.Take(3)]); return; }
        if (s.Reserved[seat].Count < Rules.MostReserved && s.Market.SelectMany(r => r).Any(c => c >= 0)) { Reserve(s, seat, ctx.Rng.Pick(s.Market.SelectMany(r => r).Where(c => c >= 0).ToList())); return; }
        if (available.Count > 0) { Take(s, seat, [.. available.Take(3)]); return; }
        s.Say(BoardText.Get("gem_merchant.passed", s.Names[seat]));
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
        limits = new { tokens = Rules.MostTokens, reserved = Rules.MostReserved, pair = Rules.PairNeeds, noble = Rules.NoblePoints },
    };
}
