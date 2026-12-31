namespace Neo.Board.Games;

public sealed class CornerBlocksState : GameState
{
    public int Size;

    /// <summary>칸마다 자리 + 1 (빈칸은 0).</summary>
    public int[] Board = [];

    /// <summary>자리마다 남은 조각 번호.</summary>
    public List<int>[] Left = [];

    /// <summary>자리마다 처음 덮어야 하는 칸.</summary>
    public int[] Starts = [];

    /// <summary>더 놓을 곳이 없는 자리.</summary>
    public bool[] Done = [];

    /// <summary>마지막에 한 칸짜리로 모두 털어 낸 자리.</summary>
    public bool[] Perfect = [];

    public int[] Last = [];
    public int Turn;
}

/// <summary>한 칸부터 다섯 칸까지, 칸을 이어 만들 수 있는 모든 모양 21가지.</summary>
public static class BlockPieces
{
    /// <summary>조각마다 칸들 (x, y). 큰 조각이 뒤에 온다.</summary>
    public static readonly (int X, int Y)[][] All = Make();

    /// <summary>조각마다 돌리고 뒤집은 서로 다른 모양들.</summary>
    public static readonly (int X, int Y)[][][] Shapes = [.. All.Select(Turns)];

    private static readonly Dictionary<string, int> Known = Shapes
        .SelectMany((shapes, piece) => shapes.Select(shape => (Key: Key(shape), piece))).ToDictionary(k => k.Key, k => k.piece);

    /// <summary>이 칸들이 이루는 조각 번호. 없는 모양이면 -1.</summary>
    public static int Find(IEnumerable<(int X, int Y)> cells) => Known.GetValueOrDefault(Key(Corner(cells)), -1);

    private static (int X, int Y)[][] Make()
    {
        var all = new List<(int, int)[]>();
        List<(int X, int Y)[]> now = [[(0, 0)]];
        for (var size = 1; size <= 5; size++)
        {
            all.AddRange(now);
            var seen = new HashSet<string>();
            var next = new List<(int X, int Y)[]>();
            foreach (var piece in now)
            {
                foreach (var cell in piece.SelectMany(Around).Distinct().Except(piece))
                {
                    var grown = Turns([.. piece, cell]).MinBy(Key, StringComparer.Ordinal)!;
                    if (seen.Add(Key(grown))) next.Add(grown);
                }
            }

            now = next;
        }

        return [.. all];
    }

    private static IEnumerable<(int X, int Y)> Around((int X, int Y) c) => [(c.X + 1, c.Y), (c.X - 1, c.Y), (c.X, c.Y + 1), (c.X, c.Y - 1)];

    private static (int X, int Y)[][] Turns((int X, int Y)[] piece)
    {
        var shapes = new List<(int X, int Y)[]>();
        for (var i = 0; i < 8; i++)
        {
            shapes.Add(Corner(piece));
            piece = [.. piece.Select(c => i == 3 ? (-c.X, c.Y) : (-c.Y, c.X))];
        }

        return [.. shapes.DistinctBy(Key)];
    }

    private static (int X, int Y)[] Corner(IEnumerable<(int X, int Y)> cells)
    {
        var all = cells.ToList();
        var (left, top) = (all.Min(c => c.X), all.Min(c => c.Y));
        return [.. all.Select(c => (X: c.X - left, Y: c.Y - top)).OrderBy(c => c.Y).ThenBy(c => c.X)];
    }

    private static string Key((int X, int Y)[] shape) => string.Join(' ', shape.Select(c => $"{c.X},{c.Y}"));
}

/// <summary>모퉁이 블록: 내 조각끼리는 모퉁이로만 닿게 놓아 판을 넓게 차지한다.</summary>
public sealed class CornerBlocks : BoardGame<CornerBlocksState>
{
    private static readonly CornerBlocksRules Rules = BoardRules.Current.CornerBlocks;

    /// <summary>화면에 보내는 조각 모양 (판마다 같다).</summary>
    private static readonly int[][][] Pictures = [.. BlockPieces.All.Select(p => p.Select(c => new[] { c.X, c.Y }).ToArray())];

    public override GameInfo Info { get; } = new("corner-blocks", BoardText.Get("corner_blocks.name"), BoardText.Get("corner_blocks.summary"), 2, 4, false);

    protected override void Setup(CornerBlocksState s, GameContext ctx)
    {
        s.Size = s.Players switch { 2 => 14, 3 => 17, _ => 20 };
        s.Board = new int[s.Size * s.Size];
        s.Left = [.. s.Names.Select(_ => Enumerable.Range(0, BlockPieces.All.Length).ToList())];
        var end = s.Size - 1;
        // 둘이면 판 안쪽에서 마주 보고, 셋부터는 귀퉁이에서 시작한다
        s.Starts = s.Players == 2 ? [4 * s.Size + 4, 9 * s.Size + 9] : [.. new[] { 0, end, s.Size * s.Size - 1, s.Size * end }.Take(s.Players)];
        s.Done = new bool[s.Players];
        s.Perfect = new bool[s.Players];
        s.Turn = ctx.Rng.Next(s.Players);
    }

    protected override IReadOnlyList<int> Turn(CornerBlocksState s) => [s.Turn];

    protected override string? Play(CornerBlocksState s, int seat, GameAction a, GameContext ctx)
    {
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        if (a.Type != "place") return BoardText.Get("common.unknown_action");
        var cells = a.Ints("cells").Distinct().ToArray();
        if (cells.Length is 0 or > 5 || cells.Any(c => c < 0 || c >= s.Board.Length)) return BoardText.Get("corner_blocks.off_board");
        var piece = BlockPieces.Find(cells.Select(c => (c % s.Size, c / s.Size)));
        if (piece < 0 || !s.Left[seat].Contains(piece)) return BoardText.Get("corner_blocks.no_piece");
        if (Refuse(s, seat, cells) is { } why) return why;
        Place(s, seat, piece, cells);
        return null;
    }

    /// <summary>놓을 수 없으면 까닭.</summary>
    public static string? Refuse(CornerBlocksState s, int seat, IReadOnlyList<int> cells)
    {
        var corner = false;
        foreach (var cell in cells)
        {
            if (s.Board[cell] != 0) return BoardText.Get("corner_blocks.occupied");
            if (Touches(s, seat, cell)) return BoardText.Get("corner_blocks.touches_side");
            corner |= Joins(s, seat, cell);
        }

        return corner ? null : First(s, seat) ? BoardText.Get("corner_blocks.cover_start") : BoardText.Get("corner_blocks.touch_corner");
    }

    private static bool First(CornerBlocksState s, int seat) => s.Left[seat].Count == BlockPieces.All.Length;

    private static bool Mine(CornerBlocksState s, int seat, int x, int y) => x >= 0 && y >= 0 && x < s.Size && y < s.Size && s.Board[y * s.Size + x] == seat + 1;

    private static bool Touches(CornerBlocksState s, int seat, int cell)
    {
        var (x, y) = (cell % s.Size, cell / s.Size);
        return Mine(s, seat, x - 1, y) || Mine(s, seat, x + 1, y) || Mine(s, seat, x, y - 1) || Mine(s, seat, x, y + 1);
    }

    /// <summary>내 조각의 모퉁이에 닿는 칸 (처음에는 시작 칸).</summary>
    private static bool Joins(CornerBlocksState s, int seat, int cell)
    {
        if (First(s, seat)) return cell == s.Starts[seat];
        var (x, y) = (cell % s.Size, cell / s.Size);
        return Mine(s, seat, x - 1, y - 1) || Mine(s, seat, x + 1, y - 1) || Mine(s, seat, x - 1, y + 1) || Mine(s, seat, x + 1, y + 1);
    }

    /// <summary>다음 조각이 덮을 수 있는 모퉁이 칸들.</summary>
    private static List<int> Corners(CornerBlocksState s, int seat)
        => [.. Enumerable.Range(0, s.Board.Length).Where(c => s.Board[c] == 0 && Joins(s, seat, c) && !Touches(s, seat, c))];

    /// <summary>놓을 수 있는 모든 자리: 모퉁이 칸마다 조각의 칸을 하나씩 맞춰 본다.</summary>
    public static IEnumerable<(int Piece, int[] Cells)> Spots(CornerBlocksState s, int seat, int piece)
    {
        foreach (var corner in Corners(s, seat))
        {
            var (x, y) = (corner % s.Size, corner / s.Size);
            foreach (var shape in BlockPieces.Shapes[piece])
            {
                foreach (var hold in shape)
                {
                    var (left, top) = (x - hold.X, y - hold.Y);
                    if (shape.Any(c => left + c.X < 0 || top + c.Y < 0 || left + c.X >= s.Size || top + c.Y >= s.Size)) continue;
                    var cells = shape.Select(c => (top + c.Y) * s.Size + left + c.X).ToArray();
                    if (Refuse(s, seat, cells) is null) yield return (piece, cells);
                }
            }
        }
    }

    private static bool CanPlace(CornerBlocksState s, int seat, int piece) => Spots(s, seat, piece).Any();

    private static void Place(CornerBlocksState s, int seat, int piece, int[] cells)
    {
        foreach (var cell in cells) s.Board[cell] = seat + 1;
        s.Left[seat].Remove(piece);
        s.Last = cells;
        s.Say(BoardText.Get("corner_blocks.placed", s.Names[seat], cells.Length));
        if (s.Left[seat].Count == 0)
        {
            s.Perfect[seat] = cells.Length == 1;
            s.Say(BoardText.Get("corner_blocks.all_placed", s.Names[seat]));
        }

        for (var i = 1; i <= s.Players; i++)
        {
            var next = (seat + i) % s.Players;
            if (s.Done[next]) continue;
            if (s.Left[next].Any(p => CanPlace(s, next, p)))
            {
                s.Turn = next;
                return;
            }

            s.Done[next] = true;
            if (s.Left[next].Count > 0) s.Say(BoardText.Get("corner_blocks.stuck", s.Names[next]));
        }

        s.FinishByScore([.. Enumerable.Range(0, s.Players).Select(i => Score(s, i))]);
    }

    /// <summary>차지한 칸 + 모두 놓은 점수 + 그 마지막이 한 칸짜리였던 점수.</summary>
    public static int Score(CornerBlocksState s, int seat)
        => s.Board.Count(c => c == seat + 1) + (s.Left[seat].Count == 0 ? Rules.AllBonus : 0) + (s.Perfect[seat] ? Rules.LastOneBonus : 0);

    /// <summary>큰 조각부터, 판 가운데에 가깝게.</summary>
    protected override void Auto(CornerBlocksState s, int seat, GameContext ctx)
    {
        var middle = (s.Size - 1) / 2.0;
        double Far(int[] cells) => cells.Average(c => Math.Abs(c % s.Size - middle) + Math.Abs(c / s.Size - middle));
        foreach (var size in s.Left[seat].GroupBy(p => BlockPieces.All[p].Length).OrderByDescending(g => g.Key))
        {
            var spots = size.SelectMany(p => Spots(s, seat, p)).ToList();
            if (spots.Count == 0) continue;
            var (piece, cells) = spots.MinBy(spot => Far(spot.Cells) + ctx.Rng.NextDouble() * 3);
            Place(s, seat, piece, cells);
            return;
        }
    }

    protected override object Show(CornerBlocksState s, int seat)
    {
        var mine = seat >= 0 && s.Result is null && s.Turn == seat;
        return new
        {
            size = s.Size,
            board = s.Board,
            pieces = Pictures,
            left = s.Left,
            playable = mine ? s.Left[seat].Where(p => CanPlace(s, seat, p)) : [],
            corners = mine ? Corners(s, seat) : [],
            first = mine && First(s, seat),
            starts = s.Starts,
            scores = Enumerable.Range(0, s.Players).Select(i => Score(s, i)),
            done = s.Done,
            last = s.Last,
            turn = s.Turn,
        };
    }
}
