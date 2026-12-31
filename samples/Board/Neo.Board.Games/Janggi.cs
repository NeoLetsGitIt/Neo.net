namespace Neo.Board.Games;

public sealed class JanggiState : DuelState
{
    /// <summary>90칸 (행 × 9 + 열, 맨 위가 한의 진영). 초는 대문자, 한은 소문자, 빈칸은 점. 글자는 <see cref="JanggiBoard"/>.</summary>
    public string Board = "";

    /// <summary>han(한의 상차림) · cho(초의 상차림) · play</summary>
    public string Phase = "han";

    public string HanSetup = "";

    /// <summary>지나온 국면 (판 + 차례).</summary>
    public List<string> Seen = [];

    /// <summary>지금까지 둔 수 (쉰 것도 센다).</summary>
    public int Count;

    /// <summary>바로 앞에서 상대가 쉬었다.</summary>
    public bool Passed;

    internal List<int[]>? Moves;
}

/// <summary>장기판과 말의 길. K 궁 · G 사 · R 차 · C 포 · H 마 · E 상 · P 졸(병).</summary>
public static class JanggiBoard
{
    public const int Rows = 10, Columns = 9;

    private static readonly (int R, int C)[] Straight = [(-1, 0), (1, 0), (0, -1), (0, 1)];
    private static readonly (int R, int C)[] Slant = [(-1, -1), (-1, 1), (1, -1), (1, 1)];

    public static bool IsCho(char piece) => char.IsUpper(piece);

    /// <summary>상차림 넷: 자기 쪽에서 보아 왼쪽부터의 마(H) · 상(E).</summary>
    public static readonly string[] Setups = ["HEHE", "EHEH", "HEEH", "EHHE"];

    public static string Start(string cho, string han)
    {
        var board = new char[Rows * Columns];
        Array.Fill(board, '.');
        int[] wings = [1, 2, 6, 7];
        foreach (var isCho in new[] { true, false })
        {
            // 한은 위에서 마주 앉으니 행과 열이 모두 뒤집힌다
            void Put(int row, int column, char piece)
            {
                if (isCho) board[row * Columns + column] = piece;
                else board[(Rows - 1 - row) * Columns + Columns - 1 - column] = char.ToLowerInvariant(piece);
            }

            Put(9, 0, 'R'); Put(9, 8, 'R'); Put(9, 3, 'G'); Put(9, 5, 'G'); Put(8, 4, 'K'); Put(7, 1, 'C'); Put(7, 7, 'C');
            for (var i = 0; i < 4; i++) Put(9, wings[i], (isCho ? cho : han)[i]);
            for (var c = 0; c < Columns; c += 2) Put(6, c, 'P');
        }

        return new string(board);
    }

    private static bool Inside(int r, int c) => r is >= 0 and < Rows && c is >= 0 and < Columns;

    private static bool Palace(int r, int c) => c is >= 3 and <= 5 && r is (>= 0 and <= 2) or (>= 7 and <= 9);

    private static bool Center(int r, int c) => c == 4 && r is 1 or 8;

    /// <summary>궁성 안의 빗금을 따라 한 칸 갈 수 있는지: 빗금은 한가운데와 네 귀를 잇는다.</summary>
    private static bool Line(int r, int c, int r2, int c2) => Palace(r, c) && Palace(r2, c2) && (Center(r, c) || Center(r2, c2));

    /// <summary>장군이 되는지는 따지지 않은 말의 길.</summary>
    public static IEnumerable<int> Reach(string board, int from)
    {
        var piece = board[from];
        var cho = IsCho(piece);
        int r = from / Columns, c = from % Columns;
        char At(int row, int column) => board[row * Columns + column];
        bool Free(int row, int column) => At(row, column) == '.';
        bool Landing(int row, int column) => Inside(row, column) && (Free(row, column) || IsCho(At(row, column)) != cho);

        switch (char.ToUpperInvariant(piece))
        {
            case 'K' or 'G':
                foreach (var (dr, dc) in Straight.Concat(Slant))
                    if (Palace(r + dr, c + dc) && Landing(r + dr, c + dc) && (dr == 0 || dc == 0 || Line(r, c, r + dr, c + dc))) yield return (r + dr) * Columns + c + dc;
                break;
            case 'R':
                foreach (var (dr, dc) in Straight.Concat(Slant))
                {
                    for (int y = r + dr, x = c + dc; Inside(y, x) && (dr == 0 || dc == 0 || Line(y - dr, x - dc, y, x)); y += dr, x += dc)
                    {
                        if (Landing(y, x)) yield return y * Columns + x;
                        if (!Free(y, x)) break;
                    }
                }

                break;
            case 'C':
                foreach (var (dr, dc) in Straight.Concat(Slant))
                {
                    var jumped = false;
                    for (int y = r + dr, x = c + dc; Inside(y, x) && (dr == 0 || dc == 0 || Line(y - dr, x - dc, y, x)); y += dr, x += dc)
                    {
                        var cannon = At(y, x) is 'C' or 'c';   // 포는 포를 넘지도 잡지도 못한다
                        if (jumped && !cannon && Landing(y, x)) yield return y * Columns + x;
                        if (Free(y, x)) continue;
                        if (jumped || cannon) break;
                        jumped = true;
                    }
                }

                break;
            case 'H' or 'E':
                var far = char.ToUpperInvariant(piece) == 'E' ? 2 : 1;
                foreach (var (dr, dc) in Straight)
                {
                    if (!Inside(r + dr, c + dc) || !Free(r + dr, c + dc)) continue;
                    foreach (var side in new[] { -1, 1 })
                    {
                        int sr = dr != 0 ? dr : side, sc = dc != 0 ? dc : side;
                        if (far == 2 && !(Inside(r + dr + sr, c + dc + sc) && Free(r + dr + sr, c + dc + sc))) continue;
                        int y = r + dr + sr * far, x = c + dc + sc * far;
                        if (Landing(y, x)) yield return y * Columns + x;
                    }
                }

                break;
            case 'P':
                var ahead = cho ? -1 : 1;
                foreach (var (dr, dc) in new[] { (ahead, 0), (0, -1), (0, 1), (ahead, -1), (ahead, 1) })
                    if (Landing(r + dr, c + dc) && (dr == 0 || dc == 0 || Line(r, c, r + dr, c + dc))) yield return (r + dr) * Columns + c + dc;
                break;
        }
    }

    public static string Moved(string board, int from, int to)
    {
        var next = board.ToCharArray();
        next[to] = next[from];
        next[from] = '.';
        return new string(next);
    }

    public static int King(string board, bool cho) => board.IndexOf(cho ? 'K' : 'k');

    public static bool Attacked(string board, int cell, bool byCho)
    {
        for (var i = 0; i < board.Length; i++)
            if (board[i] != '.' && IsCho(board[i]) == byCho && Aligned(board[i], i, cell) && Reach(board, i).Contains(cell)) return true;
        return false;
    }

    /// <summary>막힌 것을 따지기 전에, 자리만 보아 닿을 수 있는지 (길을 다 세지 않으려고).</summary>
    private static bool Aligned(char piece, int from, int to)
    {
        int rows = Math.Abs(from / Columns - to / Columns), columns = Math.Abs(from % Columns - to % Columns);
        return char.ToUpperInvariant(piece) switch
        {
            'H' => rows + columns == 3 && rows != 0 && columns != 0,
            'E' => rows + columns == 5 && rows is 2 or 3,
            'R' or 'C' => rows == 0 || columns == 0 || (rows == columns && rows <= 2),
            _ => rows <= 1 && columns <= 1,
        };
    }

    public static bool InCheck(string board, bool cho) => Attacked(board, King(board, cho), !cho);

    /// <summary>빅장: 두 궁이 같은 줄에서 사이에 아무것도 없이 마주 본다.</summary>
    public static bool Facing(string board)
    {
        int cho = King(board, true), han = King(board, false);
        if (cho % Columns != han % Columns) return false;
        for (var i = han + Columns; i < cho; i += Columns) if (board[i] != '.') return false;
        return true;
    }

    public static int Worth(char piece) => BoardRules.Current.Janggi.Worth.GetValueOrDefault(char.ToUpperInvariant(piece));

    /// <summary>남은 말의 점수. 나중에 두는 한은 덤 1.5점.</summary>
    public static double Points(string board, bool cho) => board.Where(p => p != '.' && IsCho(p) == cho).Sum(Worth) + (cho ? 0 : BoardRules.Current.Janggi.Komi);
}

/// <summary>
/// 장기. 초가 먼저 두고, 외통수(장군을 피할 수 없음)면 이긴다. 둘이 이어서 쉬거나, 빅장(피하는 수를 두거나 쉬어야 한다)에서 쉬거나, 200수가 되면
/// 남은 말의 점수로 가린다. 같은 국면을 세 번째 만드는 수는 둘 수 없다 (장군을 피하는 수는 빼고).
/// </summary>
public sealed class Janggi : Duel<JanggiState>
{
    private static readonly JanggiRules Rules = BoardRules.Current.Janggi;

    public override GameInfo Info { get; } = new("janggi", BoardText.Get("janggi.name"), BoardText.Get("janggi.summary"), 2, 2, false);

    private static bool ChoTurn(JanggiState s) => s.Turn == s.First;

    protected override void Setup(JanggiState s, GameContext ctx)
    {
        base.Setup(s, ctx);
        s.Turn = 1 - s.First;   // 상차림은 한이 먼저 정한다
        s.Board = JanggiBoard.Start(JanggiBoard.Setups[0], JanggiBoard.Setups[0]);
    }

    private static string Name(char piece) => piece switch
    {
        'K' => BoardText.Get("janggi.cho"), 'k' => BoardText.Get("janggi.han"), 'P' => BoardText.Get("janggi.soldier_cho"), 'p' => BoardText.Get("janggi.soldier_han"), _ => char.ToUpperInvariant(piece) switch { 'G' => BoardText.Get("janggi.guard"), 'R' => BoardText.Get("janggi.chariot"), 'C' => BoardText.Get("janggi.cannon"), 'H' => BoardText.Get("janggi.horse"), _ => BoardText.Get("janggi.elephant") },
    };

    /// <summary>같은 국면을 알아보는 표시. 저장된 판에 남으므로 문구처럼 바꾸지 않는다.</summary>
    private static string Key(string board, bool cho) => board + (cho ? "초" : "한");

    private static List<int[]> Moves(JanggiState s)
    {
        if (s.Moves is not null) return s.Moves;
        var cho = ChoTurn(s);
        var facing = JanggiBoard.Facing(s.Board);
        var seen = JanggiBoard.InCheck(s.Board, cho) ? [] : s.Seen.GroupBy(k => k).Where(g => g.Count() >= 2).Select(g => g.Key).ToHashSet();
        return s.Moves = [.. Enumerable.Range(0, s.Board.Length).Where(i => s.Board[i] != '.' && JanggiBoard.IsCho(s.Board[i]) == cho)
            .SelectMany(from => JanggiBoard.Reach(s.Board, from).Select(to => new[] { from, to }))
            .Where(m => JanggiBoard.Moved(s.Board, m[0], m[1]) is var next && !JanggiBoard.InCheck(next, cho) && !(facing && JanggiBoard.Facing(next)) && !seen.Contains(Key(next, !cho)))];
    }

    protected override string? Move(JanggiState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type is not ("setup" or "move" or "pass")) return BoardText.Get("common.unknown_action");
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        if (a.Type == "setup")
        {
            if (s.Phase == "play") return BoardText.Get("janggi.setup_done");
            if (a.Text("order") is not { } order || !JanggiBoard.Setups.Contains(order)) return BoardText.Get("janggi.choose_setup");
            Choose(s, order);
            return null;
        }

        if (s.Phase != "play") return BoardText.Get("janggi.setup_first");
        if (a.Type == "pass")
        {
            if (!CanPass(s)) return BoardText.Get("janggi.check_no_pass");
            Pass(s);
            return null;
        }

        int from = a.Need("from"), to = a.Need("to");
        if (Moves(s).All(m => m[0] != from || m[1] != to))
        {
            var mine = from is >= 0 and < 90 && to is >= 0 and < 90 && s.Board[from] != '.' && JanggiBoard.IsCho(s.Board[from]) == ChoTurn(s) && JanggiBoard.Reach(s.Board, from).Contains(to);
            return !mine ? BoardText.Get("janggi.illegal") : JanggiBoard.InCheck(JanggiBoard.Moved(s.Board, from, to), ChoTurn(s)) ? BoardText.Get("janggi.leaves_palace")
                : JanggiBoard.Facing(s.Board) && JanggiBoard.Facing(JanggiBoard.Moved(s.Board, from, to)) ? BoardText.Get("janggi.facing_avoid") : BoardText.Get("janggi.repetition");
        }

        Do(s, from, to);
        return null;
    }

    /// <summary>장군이면 쉴 수 없다. 빅장이면 쉴 수 있고, 그러면 점수로 가린다.</summary>
    private static bool CanPass(JanggiState s) => JanggiBoard.Facing(s.Board) || !JanggiBoard.InCheck(s.Board, ChoTurn(s));

    private static void Choose(JanggiState s, string order)
    {
        s.Say(BoardText.Get("janggi.setup_chosen", s.Names[s.Turn], s.Phase == "han" ? BoardText.Get("janggi.han") : BoardText.Get("janggi.cho"), string.Concat(order.Select(c => c == 'H' ? BoardText.Get("janggi.horse") : BoardText.Get("janggi.elephant")))));
        s.Turn = 1 - s.Turn;
        if (s.Phase == "han")
        {
            s.HanSetup = order;
            s.Board = JanggiBoard.Start(JanggiBoard.Setups[0], order);
            s.Phase = "cho";
            return;
        }

        s.Board = JanggiBoard.Start(order, s.HanSetup);
        s.Turn = s.First;
        s.Phase = "play";
        s.Moves = null;
        s.Seen.Add(Key(s.Board, true));
    }

    private static void Do(JanggiState s, int from, int to)
    {
        var (piece, taken) = (s.Board[from], s.Board[to]);
        s.Board = JanggiBoard.Moved(s.Board, from, to);
        s.Last = [from, to];
        s.Passed = false;
        var mover = s.Turn;
        var check = JanggiBoard.InCheck(s.Board, !ChoTurn(s));
        s.Say(BoardText.Get("janggi.moved", s.Names[mover], Name(piece), taken != '.' ? BoardText.Get("janggi.captured", Name(taken)) : "", check ? BoardText.Get("janggi.check") : JanggiBoard.Facing(s.Board) ? BoardText.Get("janggi.facing") : ""));
        Next(s);
        if (s.Result is null && !CanPass(s) && Moves(s).Count == 0) Win(s, mover, BoardText.Get("janggi.mate"));
        else if (s.Result is null && s.Count >= Rules.MostMoves) ByPoints(s, BoardText.Get("janggi.move_limit", Rules.MostMoves));
    }

    private static void Pass(JanggiState s)
    {
        s.Say(BoardText.Get("janggi.passed", s.Names[s.Turn]));
        if (s.Passed) { ByPoints(s, BoardText.Get("janggi.both_passed")); return; }
        if (JanggiBoard.Facing(s.Board)) { ByPoints(s, BoardText.Get("janggi.facing_kept")); return; }
        s.Passed = true;
        s.Last = [];
        Next(s);
        if (s.Count >= Rules.MostMoves) ByPoints(s, BoardText.Get("janggi.move_limit", Rules.MostMoves));
    }

    private static void Next(JanggiState s)
    {
        s.Turn = 1 - s.Turn;
        s.Moves = null;
        s.Count++;
        s.Seen.Add(Key(s.Board, ChoTurn(s)));
    }

    private static void ByPoints(JanggiState s, string why)
    {
        double cho = JanggiBoard.Points(s.Board, true), han = JanggiBoard.Points(s.Board, false);
        Win(s, cho > han ? s.First : 1 - s.First, BoardText.Get("janggi.by_points", why, cho, han));
    }

    protected override void Auto(JanggiState s, int seat, GameContext ctx)
    {
        if (s.Phase != "play") { Choose(s, ctx.Rng.Pick(JanggiBoard.Setups)); return; }
        var moves = Moves(s);
        if (moves.Count == 0) { Pass(s); return; }
        var cho = ChoTurn(s);
        var move = Best(moves, m =>
        {
            var next = JanggiBoard.Moved(s.Board, m[0], m[1]);
            return JanggiBoard.Worth(s.Board[m[1]]) - (JanggiBoard.Attacked(next, m[1], !cho) ? JanggiBoard.Worth(s.Board[m[0]]) : 0) + (JanggiBoard.InCheck(next, !cho) ? 0.8 : 0);
        }, ctx.Rng);
        Do(s, move[0], move[1]);
    }

    protected override object Show(JanggiState s, int seat)
    {
        var playing = s.Phase == "play";
        var check = playing && JanggiBoard.InCheck(s.Board, ChoTurn(s));
        return new
        {
            board = s.Board,
            cho = s.First,
            turn = s.Turn,
            phase = s.Phase,
            moves = playing && s.Result is null && seat == s.Turn ? Moves(s) : [],
            last = s.Last,
            check = check ? JanggiBoard.King(s.Board, ChoTurn(s)) : -1,
            facing = playing && JanggiBoard.Facing(s.Board),
            canPass = playing && CanPass(s),
            points = new[] { JanggiBoard.Points(s.Board, true), JanggiBoard.Points(s.Board, false) },
            count = s.Count,
            offer = s.Offer,
            ending = s.Ending,
        };
    }
}
