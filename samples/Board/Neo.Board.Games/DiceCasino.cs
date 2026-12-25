namespace Neo.Board.Games;

public sealed class DiceCasinoState : GameState
{
    public int Round = 1;
    public int First;
    public int Turn;
    public List<int> Bills = [];

    /// <summary>카지노 1–6 의 지폐 (큰 것부터, 만 단위).</summary>
    public List<int>[] Casinos = [];

    /// <summary>[카지노][자리] 놓인 주사위 수.</summary>
    public int[][] Dice = [];

    public int[] Left = [];
    public int[]? Rolled;
    public List<int>[] Money = [];

    /// <summary>지난 라운드에 받은 것: [카지노, 자리, 금액].</summary>
    public List<int[]> Paid = [];
}

/// <summary>주사위 카지노: 굴려서 나온 눈 하나를 골라 그 눈을 모두 해당 카지노에. 동수는 서로 지워지고, 많은 순서로 큰 지폐를 가져간다. 4라운드.</summary>
public sealed class DiceCasino : BoardGame<DiceCasinoState>
{
    public const int Rounds = 4;
    public const int DicePerPlayer = 8;

    public override GameInfo Info { get; } = new("dice-casino", "주사위 카지노", "주사위를 카지노에 걸어 큰 지폐를 노리세요. 동수가 되면 둘 다 빈손!", 2, 5, false);

    protected override int TurnSeconds => 40;

    protected override IReadOnlyList<int> Turn(DiceCasinoState s) => [s.Turn];

    protected override void Setup(DiceCasinoState s, GameContext ctx)
    {
        (int Value, int Count)[] bills = [(1, 6), (2, 8), (3, 8), (4, 6), (5, 6), (6, 5), (7, 5), (8, 5), (9, 5)];
        s.Bills = ctx.Rng.Shuffled(bills.SelectMany(b => Enumerable.Repeat(b.Value, b.Count)));
        s.Money = [.. s.Names.Select(_ => new List<int>())];
        s.First = s.Turn = ctx.Rng.Next(s.Players);
        Deal(s);
    }

    private static void Deal(DiceCasinoState s)
    {
        s.Casinos = [.. Enumerable.Range(0, 6).Select(_ =>
        {
            var bills = new List<int>();
            while (bills.Sum() < 5 && s.Bills.Count > 0) bills.Add(s.Bills.Pop());
            return bills.OrderDescending().ToList();
        })];
        s.Dice = [.. Enumerable.Range(0, 6).Select(_ => new int[s.Players])];
        s.Left = [.. Enumerable.Repeat(DicePerPlayer, s.Players)];
        s.Rolled = null;
    }

    protected override string? Play(DiceCasinoState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return "내 차례가 아닙니다.";
        switch (a.Type)
        {
            case "roll":
                if (s.Rolled is not null) return "이미 굴렸습니다. 눈을 고르세요.";
                s.Rolled = [.. Enumerable.Range(0, s.Left[seat]).Select(_ => ctx.Rng.Next(1, 7)).Order()];
                return null;
            case "place":
                var value = a.Need("value");
                if (s.Rolled is null) return "먼저 주사위를 굴리세요.";
                if (!s.Rolled.Contains(value)) return "나오지 않은 눈입니다.";
                Place(s, seat, value);
                return null;
            default: return "알 수 없는 행동입니다.";
        }
    }

    private static void Place(DiceCasinoState s, int seat, int value)
    {
        var count = s.Rolled!.Count(d => d == value);
        s.Dice[value - 1][seat] += count;
        s.Left[seat] -= count;
        s.Rolled = null;
        s.Say($"{s.Names[seat]} → {value}번 카지노에 {count}개");

        if (s.Left.Any(n => n > 0))
        {
            do s.Turn = (s.Turn + 1) % s.Players; while (s.Left[s.Turn] == 0);
            return;
        }

        PayOut(s);
        if (s.Round == Rounds)
        {
            var scores = s.Money.Select(m => m.Sum()).ToArray();
            var best = Enumerable.Range(0, s.Players).Max(i => (scores[i], s.Money[i].Count));
            s.Finish(scores, [.. Enumerable.Range(0, s.Players).Where(i => (scores[i], s.Money[i].Count) == best)]);
            return;
        }

        s.Round++;
        s.First = s.Turn = (s.First + 1) % s.Players;
        Deal(s);
        s.Say($"{s.Round}라운드 시작");
    }

    private static void PayOut(DiceCasinoState s)
    {
        s.Paid = [];
        for (var c = 0; c < 6; c++)
        {
            var winners = Payees(s.Dice[c]);
            for (var i = 0; i < Math.Min(winners.Count, s.Casinos[c].Count); i++)
            {
                s.Money[winners[i]].Add(s.Casinos[c][i]);
                s.Paid.Add([c + 1, winners[i], s.Casinos[c][i]]);
                s.Say($"{c + 1}번 카지노: {s.Names[winners[i]]} +{s.Casinos[c][i]}만");
            }
        }
    }

    /// <summary>주사위 수가 겹치지 않는 자리들을 많은 순서로.</summary>
    public static List<int> Payees(int[] dice)
        => [.. Enumerable.Range(0, dice.Length).Where(i => dice[i] > 0 && dice.Count(d => d == dice[i]) == 1).OrderByDescending(i => dice[i])];

    protected override void Auto(DiceCasinoState s, int seat, GameContext ctx)
    {
        if (s.Rolled is null) { s.Rolled = [.. Enumerable.Range(0, s.Left[seat]).Select(_ => ctx.Rng.Next(1, 7)).Order()]; return; }
        var value = s.Rolled.Distinct().MaxBy(v => s.Casinos[v - 1].FirstOrDefault() * 2 + s.Rolled.Count(d => d == v) + (s.Dice[v - 1][seat] > 0 ? 2 : 0));
        Place(s, seat, value);
    }

    protected override object Show(DiceCasinoState s, int seat) => new
    {
        round = s.Round,
        rounds = Rounds,
        turn = s.Turn,
        casinos = s.Casinos,
        dice = s.Dice,
        left = s.Left,
        rolled = s.Rolled,
        money = s.Money.Select(m => m.Sum()),
        paid = s.Paid,
    };
}
