using Neo.Chess.Shared;

namespace Neo.Board.Games;

public sealed class ChessState : DuelState
{
    /// <summary>지금 국면 (FEN).</summary>
    public string Fen = ChessPosition.StartFen;

    /// <summary>지나온 국면들 — 같은 국면이 세 번 나오면 무승부.</summary>
    public List<string> Seen = [];

    /// <summary>지금 둘 수 있는 수 (저장하지 않는다 — 없으면 다시 센다).</summary>
    internal List<ChessMove>? Moves;
}

/// <summary>체스. 수의 판정은 체스 샘플의 규칙(samples/Chess/Neo.Chess.Shared)을 그대로 쓰고, 여기서는 3회 반복과 자동 진행을 더한다.</summary>
public sealed class Chess : Duel<ChessState>
{
    private static readonly string[] PieceNames = ["", BoardText.Get("chess.pawn"), BoardText.Get("chess.knight"), BoardText.Get("chess.bishop"), BoardText.Get("chess.rook"), BoardText.Get("chess.queen"), BoardText.Get("chess.king")];
    private static readonly int[] Worth = [0, 1, 3, 3, 5, 9, 100];

    public override GameInfo Info { get; } = new("chess", BoardText.Get("chess.name"), BoardText.Get("chess.summary"), 2, 2, false);

    protected override void Setup(ChessState s, GameContext ctx)
    {
        base.Setup(s, ctx);
        s.Seen.Add(Key(s.Fen));
    }

    /// <summary>수를 센 횟수를 뺀 국면 (말 · 차례 · 캐슬링 · 앙파상).</summary>
    private static string Key(string fen) => string.Join(' ', fen.Split(' ').Take(4));

    private static List<ChessMove> Moves(ChessState s) => s.Moves ??= ChessPosition.FromFen(s.Fen).LegalMoves();

    protected override string? Move(ChessState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type != "move") return BoardText.Get("common.unknown_action");
        if (s.Turn != seat) return BoardText.Get("common.not_your_turn");
        int from = a.Need("from"), to = a.Need("to"), promotion = a.Int("promotion") ?? 0;
        if (!Moves(s).Any(m => m.From == from && m.To == to)) return BoardText.Get("chess.illegal");
        if (!Moves(s).Contains(new ChessMove(from, to, promotion))) return BoardText.Get("chess.choose_promotion");
        Do(s, new ChessMove(from, to, promotion));
        return null;
    }

    private static void Do(ChessState s, ChessMove move)
    {
        var before = ChessPosition.FromFen(s.Fen);
        var (piece, taken) = (Math.Abs(before[move.From]), Math.Abs(before[move.To]));
        var next = before.Play(move)!;
        s.Fen = next.ToFen();
        s.Moves = null;
        s.Last = [move.From, move.To];
        var castle = piece == Piece.King && Math.Abs(move.To - move.From) == 2;
        s.Say($"{s.Names[s.Turn]}: " + (castle ? BoardText.Get("chess.castling") : $"{PieceNames[piece]} {ChessMove.Square(move.From)}→{ChessMove.Square(move.To)}")
            + (taken > 0 ? BoardText.Get("chess.captured", PieceNames[taken]) : "") + (move.Promotion > 0 ? BoardText.Get("chess.promoted", PieceNames[move.Promotion]) : "") + (next.InCheck ? BoardText.Get("chess.check") : ""));
        var mover = s.Turn;
        s.Turn = 1 - mover;
        s.Seen.Add(Key(s.Fen));
        switch (next.Outcome())
        {
            case ChessOutcome.Checkmate: Win(s, mover, BoardText.Get("chess.checkmate")); break;
            case ChessOutcome.Stalemate: Draw(s, BoardText.Get("chess.stalemate")); break;
            case ChessOutcome.FiftyMoves: Draw(s, BoardText.Get("chess.fifty_moves")); break;
            case ChessOutcome.InsufficientMaterial: Draw(s, BoardText.Get("chess.no_material")); break;
            default:
                if (s.Seen.Count(k => k == s.Seen[^1]) >= 3) Draw(s, BoardText.Get("chess.repetition"));
                break;
        }
    }

    protected override void Auto(ChessState s, int seat, GameContext ctx)
    {
        var position = ChessPosition.FromFen(s.Fen);
        var enemy = -position.SideToMove;
        Do(s, Best(Moves(s), m =>
        {
            var piece = Worth[Math.Abs(position[m.From])];
            return Worth[Math.Abs(position[m.To])] * 2 + Worth[m.Promotion]
                - (position.IsAttacked(m.To, enemy) ? piece * 1.5 : 0) + (piece < 100 && position.IsAttacked(m.From, enemy) ? piece : 0);
        }, ctx.Rng));
    }

    protected override object Show(ChessState s, int seat)
    {
        var position = ChessPosition.FromFen(s.Fen);
        var side = position.SideToMove;
        return new
        {
            board = string.Concat(Enumerable.Range(0, 64).Select(i => Piece.Letter(position[i]))),
            white = s.First,
            turn = s.Turn,
            moves = s.Result is null && seat == s.Turn ? Moves(s).Where(m => m.Promotion is 0 or Piece.Queen).Select(m => new[] { m.From, m.To, m.Promotion > 0 ? 1 : 0 }) : [],
            last = s.Last,
            check = position.InCheck ? Enumerable.Range(0, 64).First(i => position[i] == Piece.King * side) : -1,
            offer = s.Offer,
            ending = s.Ending,
        };
    }
}
