namespace Neo.Board.Games;

public sealed class TileRummyState : GameState
{
    /// <summary>바닥의 세트들. 타일 번호 0–103 = 색(26장씩 · 4색) × 숫자 1–13 두 벌, 104 · 105 = 조커.</summary>
    public List<List<int>> Table = [];

    public List<int>[] Hands = [];
    public List<int> Pool = [];

    /// <summary>첫 등록(내 패만으로 30 이상)을 했는가.</summary>
    public bool[] Opened = [];

    public int Turn;
    public int Passes;

    /// <summary>방금 바닥에 나온 타일 (화면 강조).</summary>
    public List<int> Fresh = [];
}

/// <summary>
/// 타일 러미: 같은 숫자 다른 색 3–4장(그룹) 또는 같은 색 연속 3장 이상(런)을 내려놓는다. 등록한 뒤에는 바닥을 마음대로 재배치할 수 있다.
/// 클라이언트는 차례가 끝난 바닥 전체를 보내고, 서버는 "바닥에 있던 타일이 모두 남았고, 늘어난 타일은 내 패이며, 모든 세트가 유효한가"를 본다.
/// </summary>
public sealed class TileRummy : BoardGame<TileRummyState>
{
    private static readonly TileRummyRules Rules = BoardRules.Current.TileRummy;

    public override GameInfo Info { get; } = new("tile-rummy", BoardText.Get("tile_rummy.name"), BoardText.Get("tile_rummy.summary"), 2, 4, false);

    public static bool IsJoker(int tile) => tile >= 104;
    public static int Number(int tile) => tile % 13 + 1;
    public static int Color(int tile) => tile / 26;

    protected override IReadOnlyList<int> Turn(TileRummyState s) => [s.Turn];

    protected override void Setup(TileRummyState s, GameContext ctx)
    {
        s.Pool = ctx.Rng.Shuffled(Enumerable.Range(0, 106));
        s.Hands = [.. s.Names.Select(_ => Enumerable.Range(0, Rules.HandSize).Select(_ => s.Pool.Pop()).ToList())];
        s.Opened = new bool[s.Players];
        s.Turn = ctx.Rng.Next(s.Players);
    }

    /// <summary>유효한 세트면 놓을 순서와 합계(조커는 대신하는 숫자로), 아니면 null.</summary>
    public static (List<int> Tiles, int Value)? Arrange(IReadOnlyList<int> tiles)
    {
        if (tiles.Count is < 3 or > 13) return null;
        var jokers = tiles.Where(IsJoker).ToList();
        var plain = tiles.Where(t => !IsJoker(t)).ToList();
        if (plain.Count == 0) return null;

        var run = Run(tiles, plain, jokers);
        var group = tiles.Count <= 4 && plain.All(t => Number(t) == Number(plain[0])) && plain.Select(Color).Distinct().Count() == plain.Count
            ? (Tiles: tiles.ToList(), Value: Number(plain[0]) * tiles.Count)
            : ((List<int> Tiles, int Value)?)null;
        return run is null || group?.Value > run.Value.Value ? group : run;
    }

    private static (List<int> Tiles, int Value)? Run(IReadOnlyList<int> tiles, List<int> plain, List<int> jokers)
    {
        if (plain.Any(t => Color(t) != Color(plain[0]))) return null;

        // 보낸 순서가 이미 연속이면 조커 자리를 그대로 존중한다
        var anchor = Enumerable.Range(0, tiles.Count).First(i => !IsJoker(tiles[i]));
        var start = Number(tiles[anchor]) - anchor;
        if (start >= 1 && start + tiles.Count - 1 <= 13 && Enumerable.Range(0, tiles.Count).All(i => IsJoker(tiles[i]) || Number(tiles[i]) == start + i))
            return (tiles.ToList(), Sum(start, tiles.Count));

        var sorted = plain.OrderBy(Number).ToList();
        if (sorted.Zip(sorted.Skip(1)).Any(p => Number(p.First) == Number(p.Second))) return null;
        int low = Number(sorted[0]), high = Number(sorted[^1]);
        var spare = jokers.Count - (high - low + 1 - sorted.Count);
        if (spare < 0) return null;
        var up = Math.Min(spare, 13 - high);
        low -= spare - up;
        if (low < 1) return null;

        var free = new Queue<int>(jokers);
        var ordered = Enumerable.Range(low, tiles.Count).Select(n => sorted.FirstOrDefault(t => Number(t) == n, -1) is var t and >= 0 ? t : free.Dequeue()).ToList();
        return (ordered, Sum(low, tiles.Count));
    }

    private static int Sum(int first, int count) => count * (2 * first + count - 1) / 2;

    public static int HandPoints(IEnumerable<int> hand) => hand.Sum(t => IsJoker(t) ? Rules.JokerPoints : Number(t));

    protected override string? Play(TileRummyState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        switch (a.Type)
        {
            case "draw": Draw(s, seat); return null;
            case "play": return Submit(s, seat, a.IntLists("sets"));
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private static string? Submit(TileRummyState s, int seat, List<int[]> sets)
    {
        var all = sets.SelectMany(x => x).ToList();
        if (all.Distinct().Count() != all.Count) return BoardText.Get("tile_rummy.duplicate");
        var before = s.Table.SelectMany(x => x).ToHashSet();
        if (!before.IsSubsetOf(all)) return BoardText.Get("tile_rummy.keep_table");
        var added = all.Where(t => !before.Contains(t)).ToList();
        if (added.Any(t => !s.Hands[seat].Contains(t))) return BoardText.Get("tile_rummy.not_in_hand");
        if (added.Count == 0) return BoardText.Get("tile_rummy.play_one");

        var arranged = sets.Select(x => Arrange(x)).ToList();
        if (arranged.Any(x => x is null)) return BoardText.Get("tile_rummy.incomplete");

        if (!s.Opened[seat])
        {
            var kept = 0;
            var opening = 0;
            for (var i = 0; i < sets.Count; i++)
            {
                if (sets[i].All(t => !before.Contains(t))) opening += arranged[i]!.Value.Value;
                else if (s.Table.Any(t => t.Count == sets[i].Length && t.ToHashSet().SetEquals(sets[i]))) kept++;
            }

            if (kept != s.Table.Count) return BoardText.Get("tile_rummy.meld_first");
            if (opening < Rules.FirstMeld) return BoardText.Get("tile_rummy.meld_too_low", Rules.FirstMeld, opening);
        }

        Commit(s, seat, [.. arranged.Select(x => x!.Value.Tiles)], added);
        return null;
    }

    private static void Commit(TileRummyState s, int seat, List<List<int>> table, List<int> added)
    {
        s.Table = table;
        s.Hands[seat].RemoveAll(added.Contains);
        s.Fresh = added;
        s.Passes = 0;
        s.Say(s.Opened[seat] ? BoardText.Get("tile_rummy.played", s.Names[seat], added.Count) : BoardText.Get("tile_rummy.melded", s.Names[seat], added.Count));
        s.Opened[seat] = true;
        if (s.Hands[seat].Count == 0) Finish(s, seat);
        else s.Turn = (s.Turn + 1) % s.Players;
    }

    private static void Draw(TileRummyState s, int seat)
    {
        s.Fresh = [];
        if (s.Pool.Count > 0)
        {
            s.Hands[seat].Add(s.Pool.Pop());
            s.Say(BoardText.Get("tile_rummy.drew", s.Names[seat]));
        }
        else
        {
            s.Say(BoardText.Get("tile_rummy.passed_empty", s.Names[seat]));
            if (++s.Passes >= s.Players)
            {
                Finish(s, Enumerable.Range(0, s.Players).MinBy(i => HandPoints(s.Hands[i])));
                return;
            }
        }

        s.Turn = (s.Turn + 1) % s.Players;
    }

    /// <summary>이긴 사람은 다른 사람들이 잃은 만큼 얻는다 (더미가 바닥나 끝나면 남은 패의 차이만큼).</summary>
    private static void Finish(TileRummyState s, int winner)
    {
        var points = s.Hands.Select(HandPoints).ToArray();
        var scores = points.Select(p => points[winner] - p).ToArray();
        scores[winner] = -scores.Sum();
        s.Finish(scores, [winner]);
    }

    protected override void Auto(TileRummyState s, int seat, GameContext ctx)
    {
        var rest = s.Hands[seat].ToList();
        var sets = new List<List<int>>();
        while (FindSet(rest) is { } set)
        {
            sets.Add(set);
            rest.RemoveAll(set.Contains);
        }

        if (!s.Opened[seat] && sets.Sum(x => Arrange(x)!.Value.Value) < Rules.FirstMeld) { Draw(s, seat); return; }

        var table = s.Table.Select(x => x.ToList()).Concat(sets).ToList();
        foreach (var tile in rest.ToList())
        {
            if (!s.Opened[seat]) break;
            for (var i = 0; i < table.Count; i++)
            {
                if (Arrange([.. table[i], tile]) is not { } grown) continue;
                table[i] = grown.Tiles;
                rest.Remove(tile);
                break;
            }
        }

        var added = s.Hands[seat].Except(rest).ToList();
        if (added.Count == 0) Draw(s, seat);
        else Commit(s, seat, table, added);
    }

    /// <summary>패에서 가장 긴 런이나 그룹 하나 (조커는 남겨 둔다).</summary>
    private static List<int>? FindSet(List<int> hand)
    {
        var plain = hand.Where(t => !IsJoker(t)).ToList();
        var best = plain.GroupBy(Number).Select(g => g.DistinctBy(Color).ToList()).Where(g => g.Count >= 3).MaxBy(g => g.Count);
        foreach (var color in plain.GroupBy(Color))
        {
            var run = new List<int>();
            foreach (var tile in color.DistinctBy(Number).OrderBy(Number))
            {
                if (run.Count > 0 && Number(run[^1]) + 1 != Number(tile)) run = [];
                run.Add(tile);
                if (run.Count >= 3 && run.Count > (best?.Count ?? 0)) best = [.. run];
            }
        }

        return best;
    }

    protected override object Show(TileRummyState s, int seat) => new
    {
        table = s.Table,
        hand = seat < 0 ? [] : s.Hands[seat],
        counts = s.Hands.Select(h => h.Count),
        opened = s.Opened,
        firstMeld = Rules.FirstMeld,
        pool = s.Pool.Count,
        turn = s.Turn,
        fresh = s.Fresh,
        hands = s.Result is null ? null : s.Hands,
    };
}
