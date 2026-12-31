using System.Numerics;

namespace Neo.Board.Games;

public sealed class SudokuState : RaceState
{
    /// <summary>문제 (빈칸은 0) 와 답. 답은 끝난 뒤에만 보낸다.</summary>
    public string Puzzle = "";
    public string Solution = "";

    /// <summary>자리마다 적은 숫자 81개 (문제의 숫자 포함, 틀린 것도 그대로 둔다).</summary>
    public int[][] Cells = [];

    /// <summary>자리마다 작은 메모: 숫자 n 은 1 &lt;&lt; n.</summary>
    public int[][] Notes = [];

    public int[] Mistakes = [];
    public int[] Hints = [];

    /// <summary>여럿이 겨룰 때 틀리면 이 시각까지 적을 수 없다.</summary>
    public long[] LockedUntil = [];
}

/// <summary>문제 만들기와 풀기. 답이 하나뿐인 문제만 낸다.</summary>
public static class SudokuMaker
{
    /// <summary>칸마다 같은 숫자를 쓸 수 없는 칸 20개 (행 · 열 · 상자).</summary>
    public static readonly int[][] Peers = [.. Enumerable.Range(0, 81).Select(a => Enumerable.Range(0, 81).Where(b => b != a && Share(a, b)).ToArray())];

    private static readonly int[][] Units =
    [
        .. Enumerable.Range(0, 9).Select(r => Enumerable.Range(0, 9).Select(c => r * 9 + c).ToArray()),
        .. Enumerable.Range(0, 9).Select(c => Enumerable.Range(0, 9).Select(r => r * 9 + c).ToArray()),
        .. Enumerable.Range(0, 9).Select(b => Enumerable.Range(0, 9).Select(i => (b / 3 * 3 + i / 3) * 9 + b % 3 * 3 + i % 3).ToArray()),
    ];

    private static bool Share(int a, int b) => a / 9 == b / 9 || a % 9 == b % 9 || (a / 27 == b / 27 && a % 9 / 3 == b % 9 / 3);

    /// <summary>처음에 보여 줄 숫자의 수. 쉬움 · 보통은 "여기에는 이 숫자뿐"이라는 추리만으로 풀린다.</summary>
    private static readonly int[] Givens = BoardRules.Current.Sudoku.Givens;

    public static (string Puzzle, string Solution) Make(int level, Random rng)
    {
        for (var attempt = 0; ; attempt++)
        {
            var solution = new int[81];
            Solve(solution, 1, rng);
            var puzzle = (int[])solution.Clone();
            var left = 81;
            foreach (var cell in rng.Shuffled(Enumerable.Range(0, 41)))
            {
                if (left <= Givens[level]) break;
                var pair = new[] { cell, 80 - cell }.Distinct().ToArray();   // 점대칭으로 지운다
                foreach (var c in pair) puzzle[c] = 0;
                if (level < 2 ? Simple(puzzle) : Solve((int[])puzzle.Clone(), 2) == 1) left -= pair.Length;
                else foreach (var c in pair) puzzle[c] = solution[c];
            }

            if (level == 2 && attempt < 10 && Simple(puzzle)) continue;   // 어려움인데 쉽게 풀리면 다시
            return (string.Concat(puzzle), string.Concat(solution));
        }
    }

    private static int Options(int[] cells, int at)
    {
        var used = 0;
        foreach (var peer in Peers[at]) used |= 1 << cells[peer];
        return ~used & 0x3FE;
    }

    /// <summary>답을 세되 <paramref name="most"/> 개에서 멈춘다. 멈췄을 때 cells 에는 마지막 답이 들어 있다.</summary>
    public static int Solve(int[] cells, int most, Random? rng = null)
    {
        int best = -1, options = 0;
        for (var i = 0; i < 81; i++)
        {
            if (cells[i] != 0) continue;
            var can = Options(cells, i);
            if (best >= 0 && BitOperations.PopCount((uint)can) >= BitOperations.PopCount((uint)options)) continue;
            (best, options) = (i, can);
            if (BitOperations.PopCount((uint)can) <= 1) break;
        }

        if (best < 0) return 1;
        var found = 0;
        var digits = Enumerable.Range(1, 9).Where(n => (options >> n & 1) == 1);
        foreach (var digit in rng is null ? digits : rng.Shuffled(digits))
        {
            cells[best] = digit;
            found += Solve(cells, most - found, rng);
            if (found >= most) return found;
        }

        cells[best] = 0;
        return found;
    }

    /// <summary>한 칸에 하나뿐이거나 한 줄 · 상자에서 한 곳뿐인 숫자만 채워서 끝까지 풀리는지.</summary>
    public static bool Simple(int[] puzzle)
    {
        var cells = (int[])puzzle.Clone();
        for (var moved = true; moved;)
        {
            moved = false;
            for (var i = 0; i < 81; i++)
            {
                if (cells[i] != 0 || Options(cells, i) is var can && BitOperations.PopCount((uint)can) != 1) continue;
                cells[i] = BitOperations.TrailingZeroCount(Options(cells, i));
                moved = true;
            }

            foreach (var unit in Units)
            {
                for (var n = 1; n <= 9; n++)
                {
                    if (unit.Any(i => cells[i] == n)) continue;
                    var places = unit.Where(i => cells[i] == 0 && (Options(cells, i) >> n & 1) == 1).Take(2).ToList();
                    if (places.Count != 1) continue;
                    cells[places[0]] = n;
                    moved = true;
                }
            }
        }

        return !cells.Contains(0);
    }
}

/// <summary>
/// 스도쿠. 혼자 풀거나, 여럿이 같은 문제를 저마다의 판에 풀어 먼저 다 채운 사람이 이긴다.
/// </summary>
public sealed class Sudoku : RaceGame<SudokuState>
{
    private static readonly int PenaltyMs = BoardRules.Current.Sudoku.PenaltySeconds * 1000;

    public override GameInfo Info { get; } = new("sudoku", BoardText.Get("sudoku.name"), BoardText.Get("sudoku.summary"), 1, 6, false);

    protected override void Setup(SudokuState s, GameContext ctx)
    {
        s.Cells = [.. s.Names.Select(_ => new int[81])];
        s.Notes = [.. s.Names.Select(_ => new int[81])];
        s.Mistakes = new int[s.Players];
        s.Hints = new int[s.Players];
        s.LockedUntil = new long[s.Players];
    }

    protected override string? Solve(SudokuState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type is not ("place" or "note" or "clear" or "hint")) return BoardText.Get("common.unknown_action");
        var cell = a.Need("cell");
        if (cell is < 0 or > 80) return BoardText.Get("sudoku.choose_cell");
        var cells = s.Cells[seat];
        if (Right(s, seat, cell)) return BoardText.Get("sudoku.already_right");
        if (a.Type == "clear")
        {
            (cells[cell], s.Notes[seat][cell]) = (0, 0);
            return null;
        }

        if (a.Type == "hint")
        {
            if (s.Players > 1) return BoardText.Get("sudoku.no_hint_in_race");
            s.Hints[seat]++;
            Fill(s, seat, cell, s.Solution[cell] - '0', ctx);
            return null;
        }

        var value = a.Need("value");
        if (value is < 1 or > 9) return BoardText.Get("sudoku.choose_digit");
        if (a.Type == "note")
        {
            cells[cell] = 0;
            s.Notes[seat][cell] ^= 1 << value;
            return null;
        }

        if (ctx.Now < s.LockedUntil[seat]) return BoardText.Get("sudoku.resting");
        if (cells[cell] == value) return BoardText.Get("sudoku.already_written");
        Fill(s, seat, cell, value, ctx);
        return null;
    }

    private static bool Right(SudokuState s, int seat, int cell) => s.Cells[seat][cell] == s.Solution[cell] - '0';

    private static int Filled(SudokuState s, int seat) => s.Level < 0 ? 0 : Enumerable.Range(0, 81).Count(i => s.Puzzle[i] == '0' && Right(s, seat, i));

    protected override void Begin(SudokuState s, GameContext ctx)
    {
        (s.Puzzle, s.Solution) = SudokuMaker.Make(s.Level, ctx.Rng);
        s.Cells = [.. s.Names.Select(_ => s.Puzzle.Select(c => c - '0').ToArray())];
        s.Say(BoardText.Get("sudoku.level_and_blanks", LevelNames[s.Level], s.Puzzle.Count(c => c == '0')));
    }

    private void Fill(SudokuState s, int seat, int cell, int value, GameContext ctx)
    {
        s.Cells[seat][cell] = value;
        s.Notes[seat][cell] = 0;
        if (!Right(s, seat, cell))
        {
            s.Mistakes[seat]++;
            if (s.Players > 1) s.LockedUntil[seat] = ctx.Now + PenaltyMs;
            return;
        }

        foreach (var peer in SudokuMaker.Peers[cell]) s.Notes[seat][peer] &= ~(1 << value);
        if (Enumerable.Range(0, 81).Any(i => !Right(s, seat, i))) return;
        Solved(s, seat, ctx);
    }

    protected override int[] Scores(SudokuState s) => [.. Enumerable.Range(0, s.Players).Select(i => Filled(s, i))];

    protected override object Show(SudokuState s, int seat)
    {
        var mine = seat >= 0 && s.Level >= 0;
        return new
        {
            level = s.Level,
            leader = Leader(s),
            puzzle = s.Puzzle,
            cells = mine ? s.Cells[seat] : [],
            wrong = mine ? Enumerable.Range(0, 81).Where(i => s.Cells[seat][i] != 0 && !Right(s, seat, i)) : [],
            notes = mine ? s.Notes[seat] : [],
            filled = Scores(s),
            blanks = s.Puzzle.Count(c => c == '0'),
            mistakes = s.Mistakes,
            hints = seat < 0 ? 0 : s.Hints[seat],
            lockedUntil = seat < 0 ? 0 : s.LockedUntil[seat],
            startedAt = s.StartedAt,
            answer = s.Result is null ? null : s.Solution,
            ending = s.Ending,
        };
    }
}
