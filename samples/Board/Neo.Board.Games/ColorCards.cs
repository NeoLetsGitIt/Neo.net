namespace Neo.Board.Games;

/// <summary>색깔 카드. 카드 = 색(r y g b, 만능은 w) + 값(0–9 · S 건너뛰기 · R 뒤집기 · D 두 장), 만능은 "w" · "wD"(네 장).</summary>
public sealed class ColorCardsState : GameState
{
    public List<string>[] Hands = [];
    public List<string> Deck = [];
    public List<string> Discard = [];
    public char Color;
    public int Turn;
    public int Dir = 1;

    /// <summary>방금 뽑은 카드 — 이것만 바로 낼 수 있다.</summary>
    public string? Drawn;

    public bool[] Called = [];

    /// <summary>한 장 남기고 외치지 않은 자리 (없으면 -1). 다음 사람이 행동하기 전에 잡을 수 있다.</summary>
    public int Forgot = -1;
}

public sealed class ColorCards : BoardGame<ColorCardsState>
{
    private const string Colors = "rygb";

    public override GameInfo Info { get; } = new("color-cards", BoardText.Get("color_cards.name"), BoardText.Get("color_cards.summary"), 2, 10, false);

    private static readonly ColorCardsRules Rules = BoardRules.Current.ColorCards;

    protected override IReadOnlyList<int> Turn(ColorCardsState s) => [s.Turn];

    protected override void Setup(ColorCardsState s, GameContext ctx)
    {
        var cards = new List<string>();
        foreach (var c in Colors)
        {
            cards.Add($"{c}0");
            foreach (var v in "123456789SRD") cards.AddRange([$"{c}{v}", $"{c}{v}"]);
        }

        for (var i = 0; i < 4; i++) cards.AddRange(["w", "wD"]);
        s.Deck = ctx.Rng.Shuffled(cards);
        s.Hands = [.. s.Names.Select(_ => Enumerable.Range(0, Rules.HandSize).Select(_ => s.Deck.Pop()).ToList())];
        s.Called = new bool[s.Players];

        // 첫 카드는 숫자가 나올 때까지
        var first = s.Deck.FindLastIndex(c => c.Length == 2 && char.IsDigit(c[1]));
        s.Discard.Add(s.Deck[first]);
        s.Deck.RemoveAt(first);
        s.Color = s.Discard[0][0];
        s.Turn = ctx.Rng.Next(s.Players);
    }

    public static bool Fits(ColorCardsState s, string card)
        => card[0] == 'w' || card[0] == s.Color || (s.Discard[^1].Length == 2 && s.Discard[^1][0] != 'w' && s.Discard[^1][1] == card[1]);

    /// <summary>네 장 만능은 지금 색의 카드가 손에 없을 때만.</summary>
    public static bool CanPlay(ColorCardsState s, int seat, string card)
        => s.Hands[seat].Contains(card) && (s.Drawn is null || s.Drawn == card) && Fits(s, card)
           && (card != "wD" || !s.Hands[seat].Any(c => c[0] == s.Color));

    protected override string? Play(ColorCardsState s, int seat, GameAction a, GameContext ctx)
    {
        switch (a.Type)
        {
            case "call":
                if (s.Hands[seat].Count > 2) return BoardText.Get("color_cards.call_too_early");
                s.Called[seat] = true;
                if (s.Forgot == seat) s.Forgot = -1;
                s.Say(BoardText.Get("color_cards.called", s.Names[seat]));
                return null;
            case "catch":
                if (s.Forgot < 0 || s.Forgot == seat) return BoardText.Get("color_cards.nobody_to_catch");
                s.Say(BoardText.Get("color_cards.caught", s.Names[seat], s.Names[s.Forgot], Rules.ForgotCards));
                Give(s, s.Forgot, Rules.ForgotCards, ctx);
                s.Forgot = -1;
                return null;
        }

        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        switch (a.Type)
        {
            case "play":
                var card = a.Text("card") ?? "";
                if (!CanPlay(s, seat, card)) return card == "wD" ? BoardText.Get("color_cards.wild_four_blocked") : BoardText.Get("color_cards.cannot_play");
                var color = card[0] == 'w' ? a.Text("color") : card[..1];
                if (color is not { Length: 1 } || !Colors.Contains(color[0])) return BoardText.Get("color_cards.choose_color");
                PlayCard(s, seat, card, color[0], ctx);
                return null;
            case "draw":
                if (s.Drawn is not null) return BoardText.Get("color_cards.already_drew");
                s.Forgot = -1;
                s.Drawn = Give(s, seat, 1, ctx);
                s.Say(BoardText.Get("color_cards.drew", s.Names[seat]));
                if (s.Drawn is null || !CanPlay(s, seat, s.Drawn)) Next(s, 1);
                return null;
            case "pass":
                if (s.Drawn is null) return BoardText.Get("color_cards.draw_first");
                Next(s, 1);
                return null;
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private static void PlayCard(ColorCardsState s, int seat, string card, char color, GameContext ctx)
    {
        s.Forgot = -1;
        s.Hands[seat].Remove(card);
        s.Discard.Add(card);
        s.Color = color;
        s.Say($"{s.Names[seat]} → {Name(card)}{(card[0] == 'w' ? $" ({ColorName(color)})" : "")}");

        var steps = 1;
        var next = Seat(s, 1);
        switch (card)
        {
            case "wD": Give(s, next, 4, ctx); steps = 2; break;
            case "w": break;
            default:
                if (card[1] == 'D') { Give(s, next, 2, ctx); steps = 2; }
                else if (card[1] == 'S') steps = 2;
                else if (card[1] == 'R') { s.Dir = -s.Dir; if (s.Players == 2) steps = 2; }
                break;
        }

        if (s.Hands[seat].Count == 0)
        {
            var scores = new int[s.Players];
            scores[seat] = s.Hands.Sum(h => h.Sum(Points));
            s.Finish(scores, [seat]);
            return;
        }

        if (s.Hands[seat].Count == 1 && !s.Called[seat]) s.Forgot = seat;
        Next(s, steps);
    }

    private static int Seat(ColorCardsState s, int steps) => ((s.Turn + s.Dir * steps) % s.Players + s.Players) % s.Players;

    private static void Next(ColorCardsState s, int steps)
    {
        s.Turn = Seat(s, steps);
        s.Drawn = null;
        for (var i = 0; i < s.Players; i++) if (s.Hands[i].Count > 2) s.Called[i] = false;
    }

    private static string? Give(ColorCardsState s, int seat, int count, GameContext ctx)
    {
        string? last = null;
        for (var i = 0; i < count; i++)
        {
            if (s.Deck.Count == 0)
            {
                if (s.Discard.Count <= 1) return last;
                s.Deck = ctx.Rng.Shuffled(s.Discard.Take(s.Discard.Count - 1));
                s.Discard = [s.Discard[^1]];
            }

            s.Hands[seat].Add(last = s.Deck.Pop());
        }

        if (s.Hands[seat].Count > 1) s.Called[seat] = false;
        return last;
    }

    public static int Points(string card) => card[0] == 'w' ? Rules.WildPoints : char.IsDigit(card[1]) ? card[1] - '0' : Rules.ActionPoints;

    private static string ColorName(char c) => c switch { 'r' => BoardText.Get("color_cards.red"), 'y' => BoardText.Get("color_cards.yellow"), 'g' => BoardText.Get("color_cards.green"), _ => BoardText.Get("color_cards.blue") };

    private static string Name(string card) => card switch
    {
        "w" => BoardText.Get("color_cards.wild"),
        "wD" => BoardText.Get("color_cards.wild_four"),
        _ => ColorName(card[0]) + " " + card[1] switch { 'S' => BoardText.Get("color_cards.skip"), 'R' => BoardText.Get("color_cards.reverse"), 'D' => "+2", var n => n.ToString() },
    };

    protected override void Auto(ColorCardsState s, int seat, GameContext ctx)
    {
        var playable = s.Hands[seat].Where(c => CanPlay(s, seat, c)).OrderBy(c => c[0] == 'w').ToList();
        if (playable.Count == 0)
        {
            if (s.Drawn is not null) { Next(s, 1); return; }
            s.Forgot = -1;
            s.Drawn = Give(s, seat, 1, ctx);
            if (s.Drawn is null || !CanPlay(s, seat, s.Drawn)) Next(s, 1);
            return;
        }

        if (s.Hands[seat].Count == 2) s.Called[seat] = true;
        var card = playable[0];
        var color = card[0] != 'w' ? card[0] : s.Hands[seat].Where(c => c[0] != 'w').GroupBy(c => c[0]).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 'r';
        PlayCard(s, seat, card, color, ctx);
    }

    protected override object Show(ColorCardsState s, int seat) => new
    {
        hand = seat < 0 ? [] : s.Hands[seat].OrderBy(c => "rygbw".IndexOf(c[0], StringComparison.Ordinal)).ThenBy(c => c).ToArray(),
        playable = seat == s.Turn ? s.Hands[seat].Distinct().Where(c => CanPlay(s, seat, c)).ToArray() : [],
        counts = s.Hands.Select(h => h.Count),
        top = s.Discard[^1],
        color = s.Color.ToString(),
        deck = s.Deck.Count,
        turn = s.Turn,
        dir = s.Dir,
        drawn = seat == s.Turn ? s.Drawn : null,
        called = s.Called,
        forgot = s.Forgot,
    };
}
