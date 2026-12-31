namespace Neo.Board.Games;

public sealed class GoState : DuelState
{
    /// <summary>줄 수: 9 · 13 · 19.</summary>
    public int Size = 19;

    /// <summary>행 × 줄 수 + 열. b 흑 · w 백 · 점은 빈자리.</summary>
    public string Board = "";

    /// <summary>size(줄 수 고르기) · play · count(집 세기)</summary>
    public string Phase = "size";

    /// <summary>패: 지금 바로 되따낼 수 없는 자리 (없으면 -1).</summary>
    public int Ko = -1;

    /// <summary>이어서 쉰 횟수.</summary>
    public int Passes;

    public int Count;

    /// <summary>따낸 돌: [흑이 따낸 백돌, 백이 따낸 흑돌].</summary>
    public int[] Captured = [0, 0];

    /// <summary>집을 셀 때 죽은 돌로 표시한 자리들.</summary>
    public List<int> Dead = [];

    /// <summary>집 세기에 동의한 자리들.</summary>
    public bool[] Agreed = [false, false];
}

/// <summary>바둑돌이 놓이고 따이는 규칙.</summary>
public static class GoBoard
{
    public static IEnumerable<int> Near(int at, int size)
    {
        if (at >= size) yield return at - size;
        if (at < size * (size - 1)) yield return at + size;
        if (at % size > 0) yield return at - 1;
        if (at % size < size - 1) yield return at + 1;
    }

    /// <summary><paramref name="at"/> 에서 <paramref name="through"/> 만 밟아 이어진 자리들과, 거기에 닿은 다른 자리들.</summary>
    public static (List<int> Group, HashSet<int> Edge) Spread(ReadOnlySpan<char> board, int size, int at, string through)
    {
        var group = new List<int> { at };
        var seen = new HashSet<int> { at };
        var edge = new HashSet<int>();
        for (var i = 0; i < group.Count; i++)
        {
            foreach (var next in Near(group[i], size))
            {
                if (!through.Contains(board[next])) edge.Add(next);
                else if (seen.Add(next)) group.Add(next);
            }
        }

        return (group, edge);
    }

    /// <summary>이 자리의 돌이 이어진 무리와 그 숨구멍 수.</summary>
    public static (List<int> Stones, int Liberties) Chain(ReadOnlySpan<char> board, int size, int at)
    {
        var stones = new List<int> { at };
        var seen = new bool[board.Length];
        seen[at] = true;
        var free = 0;
        for (var i = 0; i < stones.Count; i++)
        {
            foreach (var next in Near(stones[i], size))
            {
                if (seen[next]) continue;
                seen[next] = true;
                if (board[next] == '.') free++;
                else if (board[next] == board[at]) stones.Add(next);
            }
        }

        return (stones, free);
    }

    /// <summary>돌을 놓은 판. 놓을 수 없으면 까닭.</summary>
    public static (string? Board, int Taken, int Ko, string? Error) Place(string board, int size, int at, char stone, int ko)
    {
        if (at < 0 || at >= board.Length || board[at] != '.') return (null, 0, -1, "빈자리에 두세요.");
        if (at == ko) return (null, 0, -1, "패입니다. 다른 곳에 한 번 둔 뒤에 따낼 수 있습니다.");
        var next = board.ToCharArray();
        next[at] = stone;
        var taken = new List<int>();
        foreach (var near in Near(at, size))
        {
            if (next[near] == '.' || next[near] == stone) continue;
            var (stones, liberties) = Chain(next, size, near);
            if (liberties > 0) continue;
            taken.AddRange(stones);
            foreach (var dead in stones) next[dead] = '.';
        }

        var (own, free) = Chain(next, size, at);
        if (free == 0) return (null, 0, -1, "숨구멍이 없는 자리에는 둘 수 없습니다.");
        return (new string(next), taken.Count, taken.Count == 1 && own.Count == 1 && free == 1 ? taken[0] : -1, null);
    }

    /// <summary>자리마다 누구 집인지 (b · w · 점). 죽은 돌은 들어낸 것으로 본다.</summary>
    public static string Territory(string board, int size, IReadOnlyCollection<int> dead)
    {
        var left = board.ToCharArray();
        foreach (var at in dead) left[at] = '.';
        var owner = new char[left.Length];
        Array.Fill(owner, '.');
        var seen = new bool[left.Length];
        for (var at = 0; at < left.Length; at++)
        {
            if (left[at] != '.' || seen[at]) continue;
            var (group, edge) = Spread(left, size, at, ".");
            var colors = edge.Select(e => left[e]).Distinct().ToList();
            foreach (var cell in group)
            {
                seen[cell] = true;
                if (colors.Count == 1) owner[cell] = colors[0];
            }
        }

        return new string(owner);
    }
}

/// <summary>
/// 바둑. 집과 따낸 돌을 세고 백에게 덤 6집 반을 준다. 둘이 이어서 쉬면 죽은 돌을 눌러 표시하고, 둘 다 동의하면 끝난다.
/// 죽은 돌에 뜻이 다르면 이어서 두어 가린다.
/// </summary>
public sealed class Go : Duel<GoState>
{
    private static readonly double Komi = BoardRules.Current.Go.Komi;
    public static readonly int[] Sizes = [9, 13, 19];

    public override GameInfo Info { get; } = new("go", "바둑", "돌로 둘러싸 상대보다 넓은 집을 지으세요. 9줄 · 13줄 · 19줄.", 2, 2, false);

    protected override bool CanDraw => false;   // 덤이 반집이라 비기지 않는다

    /// <summary>끝없이 두지는 않게.</summary>
    private static int Most(GoState s) => s.Size * s.Size * 3;

    private static char Stone(GoState s, int seat) => seat == s.First ? 'b' : 'w';

    protected override void Setup(GoState s, GameContext ctx)
    {
        base.Setup(s, ctx);
        Clear(s, s.Size);
    }

    private static void Clear(GoState s, int size)
    {
        s.Size = size;
        s.Board = new string('.', size * size);
    }

    protected override IReadOnlyList<int> Turn(GoState s) => s.Phase switch
    {
        "size" => [Math.Max(0, Array.IndexOf(s.Away, false))],
        "count" => [.. Enumerable.Range(0, 2).Where(i => !s.Agreed[i])],
        _ => [s.Turn],
    };

    protected override string? Move(GoState s, int seat, GameAction a, GameContext ctx)
    {
        switch (a.Type, s.Phase)
        {
            case ("size", "size"):
                if (!Turn(s).Contains(seat)) return "상대가 줄 수를 고르고 있습니다.";
                var size = a.Need("size");
                if (!Sizes.Contains(size)) return "9줄, 13줄, 19줄 중에서 고르세요.";
                Begin(s, size);
                return null;
            case (_, "size"): return "먼저 줄 수를 고르세요.";
            case ("place" or "pass", "play"):
                if (s.Turn != seat) return "내 차례가 아닙니다.";
                if (a.Type == "pass") { Pass(s); return null; }
                return Put(s, a.Need("at"));
            case ("dead", "count"):
                var at = a.Need("at");
                if (at < 0 || at >= s.Board.Length || s.Board[at] == '.') return "죽은 돌을 고르세요.";
                // 상대 돌에 막힐 때까지, 같은 색 돌은 함께 죽거나 산다
                var region = GoBoard.Spread(s.Board, s.Size, at, "." + s.Board[at]).Group.Where(i => s.Board[i] == s.Board[at]).ToList();
                if (!s.Dead.Remove(at)) s.Dead = [.. s.Dead.Union(region)];
                else s.Dead = [.. s.Dead.Except(region)];
                s.Agreed = [false, false];
                return null;
            case ("agree", "count"):
                if (s.Agreed[seat]) return "상대가 동의하기를 기다리는 중입니다.";
                Agree(s, seat);
                return null;
            case ("resume", "count"):
                if (s.Count >= Most(s)) return "더 둘 수 없습니다. 집을 세어 주세요.";
                s.Say($"{s.Names[seat]} — 이어서 두기로 했습니다.");
                (s.Phase, s.Passes, s.Turn, s.Dead, s.Agreed) = ("play", 0, 1 - seat, [], [false, false]);
                return null;
            default: return s.Phase == "count" ? "집을 세는 중입니다." : "알 수 없는 행동입니다.";
        }
    }

    private static void Begin(GoState s, int size)
    {
        Clear(s, size);
        s.Phase = "play";
        s.Say($"{size}줄 바둑 — {s.Names[s.First]}님이 흑으로 먼저 둡니다. 백에게 덤 {Math.Floor(Komi)}집{(Komi % 1 == 0 ? "" : " 반")}.");
    }

    private static string? Put(GoState s, int at)
    {
        var black = Stone(s, s.Turn) == 'b';
        var (board, taken, ko, error) = GoBoard.Place(s.Board, s.Size, at, black ? 'b' : 'w', s.Ko);
        if (error is not null) return error;
        s.Board = board!;
        s.Ko = ko;
        s.Captured[black ? 0 : 1] += taken;
        s.Last = [at];
        s.Passes = 0;
        if (taken > 0) s.Say($"{s.Names[s.Turn]} — 돌 {taken}개를 따냈습니다.");
        Next(s);
        return null;
    }

    private static void Pass(GoState s)
    {
        s.Say($"{s.Names[s.Turn]} — 한 수 쉼");
        s.Passes++;
        s.Ko = -1;
        s.Last = [];
        Next(s);
    }

    private static void Next(GoState s)
    {
        s.Turn = 1 - s.Turn;
        s.Count++;
        if (s.Passes < 2 && s.Count < Most(s)) return;
        s.Phase = "count";
        s.Agreed = [false, false];
        s.Say("집 세기 — 죽은 돌을 눌러 표시하고 둘 다 동의하면 끝납니다.");
    }

    /// <summary>[흑, 백] 집 + 따낸 돌 (백은 덤 포함).</summary>
    public static double[] Score(GoState s)
    {
        var owner = GoBoard.Territory(s.Board, s.Size, s.Dead);
        double Side(char own, char other, int captured) => owner.Count(c => c == own) + captured + s.Dead.Count(i => s.Board[i] == other);
        return [Side('b', 'w', s.Captured[0]), Side('w', 'b', s.Captured[1]) + Komi];
    }

    private static void Agree(GoState s, int seat)
    {
        s.Agreed[seat] = true;
        if (!s.Agreed.All(a => a)) { s.Say($"{s.Names[seat]} — 집 세기에 동의했습니다."); return; }
        var score = Score(s);
        Win(s, score[0] > score[1] ? s.First : 1 - s.First, FormattableString.Invariant($"흑 {score[0]}집 · 백 {score[1]}집, {Math.Abs(score[0] - score[1])}집 차이"));
    }

    protected override void Auto(GoState s, int seat, GameContext ctx)
    {
        if (s.Phase == "size") { Begin(s, s.Size); return; }
        if (s.Phase == "count") { Agree(s, seat); return; }
        var stone = Stone(s, seat);
        var free = ctx.Rng.Shuffled(Enumerable.Range(0, s.Board.Length).Where(i => s.Board[i] == '.'));
        // 위험한 돌의 숨구멍과, 아무 데나 몇 곳 가운데서 고른다
        var hot = Enumerable.Range(0, s.Board.Length).Where(i => s.Board[i] != '.' && GoBoard.Near(i, s.Size).Count(n => s.Board[n] == '.') == 1)
            .SelectMany(i => GoBoard.Near(i, s.Size).Where(n => s.Board[n] == '.')).Distinct().Take(12);
        double? Worth(int at)
        {
            if (Eye(s, at, stone)) return null;
            var (board, taken, _, error) = GoBoard.Place(s.Board, s.Size, at, stone, s.Ko);
            if (error is not null) return null;
            var (stones, liberties) = GoBoard.Chain(board, s.Size, at);
            var saved = liberties > 1 && GoBoard.Near(at, s.Size).Any(n => s.Board[n] == stone && GoBoard.Chain(s.Board, s.Size, n).Liberties == 1);
            int row = at / s.Size, column = at % s.Size, edge = Math.Min(Math.Min(row, s.Size - 1 - row), Math.Min(column, s.Size - 1 - column));
            return taken * 4 + (saved ? 5 : 0) - (liberties == 1 ? 3 + stones.Count : 0) + (edge is 2 or 3 ? 1 : edge == 0 ? -1 : 0);
        }

        var choices = hot.Concat(free.Take(20)).Distinct().Select(at => (At: at, Worth: Worth(at))).Where(c => c.Worth is not null).ToList();
        if (choices.Count == 0) choices = [.. free.Select(at => (At: at, Worth: Worth(at))).Where(c => c.Worth is not null).Take(1)];
        if (choices.Count == 0 || (s.Passes == 1 && choices.All(c => c.Worth < 4))) { Pass(s); return; }
        Put(s, Best(choices, c => c.Worth!.Value, ctx.Rng).At);
    }

    /// <summary>내 돌로 둘러싸인 한 칸 — 메우면 손해다.</summary>
    private static bool Eye(GoState s, int at, char stone)
        => GoBoard.Near(at, s.Size).All(n => s.Board[n] == stone) && GoBoard.Near(at, s.Size).All(n => GoBoard.Chain(s.Board, s.Size, n).Liberties > 1);

    protected override object Show(GoState s, int seat)
    {
        var counting = s.Phase == "count";
        return new
        {
            size = s.Size,
            board = s.Board,
            black = s.First,
            turn = s.Turn,
            phase = s.Phase,
            ko = s.Ko,
            last = s.Last,
            captured = s.Captured,
            dead = s.Dead,
            agreed = s.Agreed,
            territory = counting ? GoBoard.Territory(s.Board, s.Size, s.Dead) : null,
            score = counting ? Score(s) : null,
            count = s.Count,
            ending = s.Ending,
        };
    }
}
