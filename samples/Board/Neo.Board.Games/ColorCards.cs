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

    public override GameInfo Info { get; } = new("color-cards", "컬러 원카드", "색이나 숫자를 맞춰 손패를 먼저 털어내세요. 한 장 남으면 외치기!", 2, 10, false);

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
                if (s.Hands[seat].Count > 2) return "카드가 두 장 이하일 때 외칠 수 있습니다.";
                s.Called[seat] = true;
                if (s.Forgot == seat) s.Forgot = -1;
                s.Say($"{s.Names[seat]}: 한 장!");
                return null;
            case "catch":
                if (s.Forgot < 0 || s.Forgot == seat) return "잡을 사람이 없습니다.";
                s.Say($"{s.Names[seat]} — 외치지 않은 {s.Names[s.Forgot]} 적발! 벌칙 {Rules.ForgotCards}장");
                Give(s, s.Forgot, Rules.ForgotCards, ctx);
                s.Forgot = -1;
                return null;
        }

        if (s.Turn != seat) return "내 차례가 아닙니다.";
        switch (a.Type)
        {
            case "play":
                var card = a.Text("card") ?? "";
                if (!CanPlay(s, seat, card)) return card == "wD" ? "지금 색의 카드가 있으면 네 장 만능을 낼 수 없습니다." : "낼 수 없는 카드입니다.";
                var color = card[0] == 'w' ? a.Text("color") : card[..1];
                if (color is not { Length: 1 } || !Colors.Contains(color[0])) return "바꿀 색을 고르세요.";
                PlayCard(s, seat, card, color[0], ctx);
                return null;
            case "draw":
                if (s.Drawn is not null) return "이미 뽑았습니다. 내거나 넘기세요.";
                s.Forgot = -1;
                s.Drawn = Give(s, seat, 1, ctx);
                s.Say($"{s.Names[seat]} — 한 장 뽑기");
                if (s.Drawn is null || !CanPlay(s, seat, s.Drawn)) Next(s, 1);
                return null;
            case "pass":
                if (s.Drawn is null) return "먼저 카드를 뽑으세요.";
                Next(s, 1);
                return null;
            default: return "알 수 없는 행동입니다.";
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

    private static string ColorName(char c) => c switch { 'r' => "빨강", 'y' => "노랑", 'g' => "초록", _ => "파랑" };

    private static string Name(string card) => card switch
    {
        "w" => "만능",
        "wD" => "만능 +4",
        _ => ColorName(card[0]) + " " + card[1] switch { 'S' => "건너뛰기", 'R' => "방향 바꾸기", 'D' => "+2", var n => n.ToString() },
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
