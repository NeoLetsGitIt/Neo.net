using System.Text.Json;
using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>체스 · 장기 · 바둑 · 스도쿠의 규칙별 사례.</summary>
public class ClassicGameTests
{
    private static readonly GameContext Ctx = new(1_000_000, new Random(7));

    private static GameAction Do(object action) => new(JsonSerializer.SerializeToElement(action));

    private static (IBoardGame Game, T State) Start<T>(string id, int players = 2) where T : GameState
    {
        var game = GameCatalog.Find(id)!;
        return (game, (T)game.Start([.. Enumerable.Range(0, players).Select(i => "P" + i)], Ctx));
    }

    private static JsonElement View(IBoardGame game, GameState s, int seat) => JsonSerializer.SerializeToElement(game.View(s, seat));

    // ── 체스 ──

    private static string? Chess(IBoardGame game, ChessState s, string uci, int promotion = 0)
    {
        int Cell(int at) => (uci[at + 1] - '1') * 8 + uci[at] - 'a';
        return game.Act(s, s.Turn, Do(new { type = "move", from = Cell(0), to = Cell(2), promotion }), Ctx);
    }

    [Fact]
    public void Chess_ends_with_checkmate_and_only_the_mover_sees_moves()
    {
        var (game, s) = Start<ChessState>("chess");
        Assert.Equal(20, View(game, s, s.First).GetProperty("moves").GetArrayLength());
        Assert.Equal(0, View(game, s, 1 - s.First).GetProperty("moves").GetArrayLength());
        Assert.NotNull(game.Act(s, 1 - s.First, Do(new { type = "move", from = 52, to = 36 }), Ctx));
        Assert.NotNull(Chess(game, s, "e2e5"));
        foreach (var move in new[] { "f2f3", "e7e5", "g2g4", "d8h4" }) Assert.Null(Chess(game, s, move));
        Assert.Equal([1 - s.First], s.Result!.Winners);
        Assert.Equal("체크메이트", s.Ending);
    }

    [Fact]
    public void Chess_draws_by_repetition_and_by_agreement_and_asks_for_the_promotion_piece()
    {
        var (game, s) = Start<ChessState>("chess");
        for (var i = 0; i < 2; i++)
            foreach (var move in new[] { "g1f3", "g8f6", "f3g1", "f6g8" }) Assert.Null(Chess(game, s, move));
        Assert.Equal([0, 1], s.Result!.Winners);

        (game, s) = Start<ChessState>("chess");
        Assert.Null(game.Act(s, 0, Do(new { type = "draw" }), Ctx));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "draw" }), Ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "draw" }), Ctx));
        Assert.Equal([1, 1], s.Result!.Scores);

        (game, s) = Start<ChessState>("chess");
        s.Fen = "8/P6k/8/8/8/8/8/K7 w - - 0 1";
        Assert.NotNull(Chess(game, s, "a7a8"));
        Assert.Null(Chess(game, s, "a7a8", 4));
        Assert.StartsWith("R7/", s.Fen);
    }

    [Fact]
    public void Resigning_gives_the_win_to_the_other_player()
    {
        foreach (var id in new[] { "chess", "janggi", "go" })
        {
            var (game, s) = Start<DuelState>(id);
            Assert.Null(game.Act(s, 1, Do(new { type = "resign" }), Ctx));
            Assert.Equal([0], s.Result!.Winners);
        }
    }

    // ── 장기 ──

    private static JanggiState Janggi(IBoardGame game, params (int Row, int Column, char Piece)[] pieces)
    {
        var s = (JanggiState)game.Start(["P0", "P1"], Ctx);
        var board = new string('.', 90).ToCharArray();
        foreach (var (row, column, piece) in pieces) board[row * 9 + column] = piece;
        (s.Board, s.Phase, s.Turn) = (new string(board), "play", s.First);
        return s;
    }

    private static int[] Reach(string board, int row, int column) => [.. JanggiBoard.Reach(board, row * 9 + column).Order()];

    /// <summary>네 수까지의 가짓수를 Fairy-Stockfish(tests/perft.sh 의 janggi)의 값과 맞춰 본다 — 말의 길을 통째로 확인한다. 쉬는 것도 한 수이고, 이어서 쉬거나 빅장에서 쉬면 끝난다.</summary>
    [Theory]
    [InlineData("1n1kaabn1/cr2N4/5C1c1/p1pNp3p/9/9/P1PbP1P1P/3r1p3/4A4/R1BA1KB1R", false, 76763)]
    [InlineData("1Pbcka3/3nNn1c1/N2CaC3/1pB6/9/9/5P3/9/4K4/9", true, 151202)]
    public void Janggi_counts_the_same_moves_as_another_engine(string fen, bool cho, long expected)
    {
        // 그쪽 글자: 마 N · 상 B · 사 A, 숫자는 빈칸
        var board = string.Concat(fen.Where(c => c != '/').Select(c => char.IsDigit(c) ? new string('.', c - '0') : c switch
        {
            'N' => "H", 'n' => "h", 'B' => "E", 'b' => "e", 'A' => "G", 'a' => "g", _ => c.ToString(),
        }));
        Assert.Equal(90, board.Length);
        Assert.Equal(expected, Count(board, cho, 4, false));
        if (Environment.GetEnvironmentVariable("JANGGI_DEEP") is not null) Assert.Equal(1065277, Count(JanggiBoard.Start("HEEH", "HEEH"), true, 4, false));

        static long Count(string board, bool cho, int depth, bool passed)
        {
            var facing = JanggiBoard.Facing(board);
            var next = Enumerable.Range(0, 90).Where(i => board[i] != '.' && JanggiBoard.IsCho(board[i]) == cho)
                .SelectMany(from => JanggiBoard.Reach(board, from).Select(to => JanggiBoard.Moved(board, from, to))).Where(b => !JanggiBoard.InCheck(b, cho) && !(facing && JanggiBoard.Facing(b))).ToList();
            var rest = facing || !JanggiBoard.InCheck(board, cho);
            if (depth == 1) return next.Count + (rest ? 1 : 0);
            var total = next.AsParallel().Sum(b => Count(b, !cho, depth - 1, false));
            return total + (rest && !passed && !facing ? Count(board, !cho, depth - 1, true) : 0);
        }
    }

    [Fact]
    public void Janggi_pieces_follow_their_paths()
    {
        var game = GameCatalog.Find("janggi")!;
        // 마는 앞이 막히면 못 가고, 상은 가는 길 둘이 모두 비어야 한다
        var s = Janggi(game, (8, 4, 'K'), (1, 3, 'k'), (5, 4, 'H'), (4, 4, 'p'));
        Assert.Equal([4 * 9 + 2, 4 * 9 + 6, 6 * 9 + 2, 6 * 9 + 6, 7 * 9 + 3, 7 * 9 + 5], Reach(s.Board, 5, 4));
        s = Janggi(game, (8, 4, 'K'), (1, 3, 'k'), (5, 4, 'E'), (3, 5, 'p'));
        Assert.DoesNotContain(2 * 9 + 6, Reach(s.Board, 5, 4));
        Assert.Contains(2 * 9 + 2, Reach(s.Board, 5, 4));
        // 포는 하나를 넘어야 하고 포는 넘지도 잡지도 못한다. 궁성에서는 빗금으로도 넘는다
        s = Janggi(game, (9, 4, 'K'), (1, 4, 'k'), (5, 0, 'C'), (5, 2, 'P'), (5, 5, 'p'), (3, 0, 'c'), (2, 0, 'p'));
        Assert.Equal([5 * 9 + 3, 5 * 9 + 4, 5 * 9 + 5], Reach(s.Board, 5, 0));
        s = Janggi(game, (9, 4, 'K'), (1, 4, 'k'), (2, 3, 'C'));
        Assert.Contains(5, Reach(s.Board, 2, 3));
        // 차와 졸은 궁성의 빗금을 탄다. 빗금이 없는 자리에서는 못 탄다
        s = Janggi(game, (9, 4, 'K'), (0, 4, 'k'), (2, 3, 'R'), (2, 5, 'P'));
        Assert.Contains(5, Reach(s.Board, 2, 3));
        Assert.Equal([9 + 4, 9 + 5, 2 * 9 + 4, 2 * 9 + 6], Reach(s.Board, 2, 5));
        s = Janggi(game, (9, 4, 'K'), (0, 4, 'k'), (2, 4, 'P'));
        Assert.Equal([9 + 4, 2 * 9 + 3, 2 * 9 + 5], Reach(s.Board, 2, 4));
    }

    [Fact]
    public void Janggi_setup_mate_points_and_repetition()
    {
        var (game, s) = Start<JanggiState>("janggi");
        Assert.NotNull(game.Act(s, s.First, Do(new { type = "setup", order = "HEHE" }), Ctx));
        Assert.Null(game.Act(s, 1 - s.First, Do(new { type = "setup", order = "HEHE" }), Ctx));
        Assert.NotNull(game.Act(s, s.First, Do(new { type = "setup", order = "HHEE" }), Ctx));
        Assert.Null(game.Act(s, s.First, Do(new { type = "setup", order = "EHHE" }), Ctx));
        Assert.Equal("rehg.gehr", s.Board[..9]);   // 한은 맞은편에 앉으니 뒤집혀 보인다
        Assert.Equal("REHG.GHER", s.Board[81..]);
        Assert.Equal((72, 73.5), (JanggiBoard.Points(s.Board, true), JanggiBoard.Points(s.Board, false)));
        Assert.Null(game.Act(s, s.First, Do(new { type = "pass" }), Ctx));
        Assert.Null(game.Act(s, 1 - s.First, Do(new { type = "pass" }), Ctx));
        Assert.Equal([1 - s.First], s.Result!.Winners);   // 둘 다 쉬면 덤이 있는 한이 앞선다

        // 외통: 맨 윗줄과 둘째 줄을 차 둘이 막는다
        s = Janggi(game, (9, 3, 'K'), (0, 4, 'k'), (1, 0, 'R'), (5, 8, 'R'));
        Assert.Null(game.Act(s, s.First, Do(new { type = "move", from = 5 * 9 + 8, to = 8 }), Ctx));
        Assert.Equal([s.First], s.Result!.Winners);
        Assert.Equal("외통수", s.Ending);

        // 빅장에서 쉬면 점수로
        s = Janggi(game, (9, 4, 'K'), (0, 4, 'k'), (5, 0, 'R'), (4, 8, 'p'));
        Assert.True(View(game, s, 0).GetProperty("facing").GetBoolean());
        Assert.Null(game.Act(s, s.First, Do(new { type = "pass" }), Ctx));
        Assert.Equal([s.First], s.Result!.Winners);

        // 같은 국면을 세 번째 만드는 수는 둘 수 없다
        s = Janggi(game, (9, 4, 'K'), (0, 3, 'k'), (5, 0, 'R'), (4, 8, 'r'));
        string? Step(int from, int to) => game.Act(s, s.Turn, Do(new { type = "move", from, to }), Ctx);
        string? error = null;
        for (var i = 0; i < 4 && error is null; i++) error = Step(45, 54) ?? Step(44, 35) ?? Step(54, 45) ?? Step(35, 44);
        Assert.Contains("같은 국면", error);
        Assert.Null(s.Result);
    }

    // ── 바둑 ──

    private static (IBoardGame Game, GoState State) Go(params string[] rows)
    {
        var (game, s) = Start<GoState>("go");
        Assert.NotNull(game.Act(s, 0, Do(new { type = "size", size = 10 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "size", size = 9 }), Ctx));
        s.Board = string.Concat(rows.Concat(Enumerable.Repeat(".........", 9 - rows.Length)));
        return (game, s);
    }

    [Fact]
    public void Go_captures_and_forbids_suicide_and_retaking_a_ko()
    {
        var (game, s) = Go(
            ".bw......",
            "bw.w.....",
            ".bw......");
        string? Put(int at) => game.Act(s, s.Turn, Do(new { type = "place", at }), Ctx);
        Assert.Null(Put(11));                          // 흑이 백 하나를 따낸다
        Assert.Equal((1, 10), (s.Captured[0], s.Ko));
        Assert.Contains("패", Put(10));
        Assert.Contains("숨구멍", Put(0));
        Assert.Null(Put(80));
        Assert.Null(Put(79));
        Assert.Null(Put(10));                          // 다른 곳에 두었으니 되따낸다
        Assert.Equal((1, 11), (s.Captured[1], s.Ko));
    }

    [Fact]
    public void Go_counts_territory_and_prisoners_after_both_agree_on_dead_stones()
    {
        var (game, s) = Go([.. Enumerable.Repeat("...bw....", 8), "w..bw...."]);
        s.Captured = [0, 2];
        Assert.Null(game.Act(s, s.Turn, Do(new { type = "pass" }), Ctx));
        Assert.Null(game.Act(s, s.Turn, Do(new { type = "pass" }), Ctx));
        Assert.Equal("count", s.Phase);
        Assert.Null(game.Act(s, 0, Do(new { type = "agree" }), Ctx));
        Assert.Null(game.Act(s, 1, Do(new { type = "dead", at = 72 }), Ctx));
        Assert.Equal([false, false], s.Agreed);        // 표시가 바뀌면 다시 동의해야 한다
        Assert.Equal([72], s.Dead);
        Assert.Equal([27 + 1, 36 + 2 + 6.5], Games.Go.Score(s));
        Assert.Null(game.Act(s, 1, Do(new { type = "resume" }), Ctx));
        Assert.Equal(("play", 0), (s.Phase, s.Turn));
        game.Act(s, 0, Do(new { type = "pass" }), Ctx);
        game.Act(s, 1, Do(new { type = "pass" }), Ctx);
        game.Act(s, 0, Do(new { type = "dead", at = 72 }), Ctx);
        game.Act(s, 0, Do(new { type = "agree" }), Ctx);
        Assert.Null(game.Act(s, 1, Do(new { type = "agree" }), Ctx));
        Assert.Equal([1 - s.First], s.Result!.Winners);
        Assert.Contains("16.5집 차이", s.Ending);
    }

    // ── 스도쿠 ──

    [Fact]
    public void Sudoku_puzzles_have_one_answer_and_the_easier_levels_need_only_simple_steps()
    {
        Parallel.For(0, 24, seed =>
        {
            var level = seed % 3;
            var (puzzle, solution) = SudokuMaker.Make(level, new Random(seed));
            var cells = puzzle.Select(c => c - '0').ToArray();
            if (level < 2) Assert.True(SudokuMaker.Simple(cells));
            Assert.InRange(cells.Count(c => c != 0), 20, 43);
            var tried = (int[])cells.Clone();
            Assert.Equal(1, SudokuMaker.Solve(tried, 2));
            Assert.Equal(1, SudokuMaker.Solve(cells, 1));
            Assert.Equal(solution, string.Concat(cells));
            for (var i = 0; i < 81; i++) Assert.DoesNotContain(SudokuMaker.Peers[i], p => solution[p] == solution[i]);
        });
    }

    [Fact]
    public void Sudoku_race_locks_after_a_mistake_and_the_first_to_finish_wins()
    {
        var (game, s) = Start<SudokuState>("sudoku", 2);
        Assert.NotNull(game.Act(s, 1, Do(new { type = "level", level = 0 }), Ctx));
        Assert.Null(game.Act(s, 0, Do(new { type = "level", level = 0 }), Ctx));
        var blanks = Enumerable.Range(0, 81).Where(i => s.Puzzle[i] == '0').ToList();
        int Right(int cell) => s.Solution[cell] - '0';
        string? Put(int seat, int cell, int value, long later = 0) => game.Act(s, seat, Do(new { type = "place", cell, value }), Ctx with { Now = Ctx.Now + later });

        Assert.Null(Put(1, blanks[0], Right(blanks[0]) % 9 + 1));
        Assert.Contains("쉬는 중", Put(1, blanks[1], Right(blanks[1])));
        Assert.Null(Put(1, blanks[1], Right(blanks[1]), 5_000));
        Assert.NotNull(game.Act(s, 1, Do(new { type = "hint", cell = blanks[2] }), Ctx));
        var view = View(game, s, 1);
        Assert.Equal([blanks[0]], view.GetProperty("wrong").EnumerateArray().Select(w => w.GetInt32()));
        Assert.Equal([0, 1], view.GetProperty("filled").EnumerateArray().Select(w => w.GetInt32()));
        Assert.Equal(JsonValueKind.Null, view.GetProperty("answer").ValueKind);
        Assert.Equal(0, View(game, s, 0).GetProperty("cells")[blanks[1]].GetInt32());   // 남의 판은 보이지 않는다

        foreach (var cell in blanks) Assert.Null(Put(0, cell, Right(cell)));
        Assert.Equal([0], s.Result!.Winners);
        Assert.Equal([blanks.Count, 1], s.Result.Scores);
    }

    [Fact]
    public void Sudoku_alone_offers_hints_and_clears_notes_that_no_longer_fit()
    {
        var (game, s) = Start<SudokuState>("sudoku", 1);
        game.Act(s, 0, Do(new { type = "level", level = 2 }), Ctx);
        var blank = Enumerable.Range(0, 81).First(i => s.Puzzle[i] == '0' && SudokuMaker.Peers[i].Any(p => s.Puzzle[p] == '0'));
        var peer = SudokuMaker.Peers[blank].First(p => s.Puzzle[p] == '0');
        var value = s.Solution[blank] - '0';
        Assert.Null(game.Act(s, 0, Do(new { type = "note", cell = peer, value }), Ctx));
        Assert.Equal(1 << value, s.Notes[0][peer]);
        Assert.Null(game.Act(s, 0, Do(new { type = "hint", cell = blank }), Ctx));
        Assert.Equal((value, 0, 1), (s.Cells[0][blank], s.Notes[0][peer], s.Hints[0]));
        Assert.NotNull(game.Act(s, 0, Do(new { type = "clear", cell = blank }), Ctx));

        s.Away[0] = true;                              // 자리를 비워도 컴퓨터가 대신 풀지 않는다
        var before = game.Save(s);
        game.Tick(s, Ctx with { Now = Ctx.Now + 60_000 });
        Assert.Equal(before, game.Save(s));
    }
}
