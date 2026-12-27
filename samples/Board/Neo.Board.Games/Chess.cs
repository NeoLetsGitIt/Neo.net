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
    private static readonly string[] PieceNames = ["", "폰", "나이트", "비숍", "룩", "퀸", "킹"];
    private static readonly int[] Worth = [0, 1, 3, 3, 5, 9, 100];

    public override GameInfo Info { get; } = new("chess", "체스", "상대 킹을 꼼짝 못 하게 만드세요. 서양의 장기입니다.", 2, 2, false);

    protected override int TurnSeconds => 180;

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
        if (a.Type != "move") return "알 수 없는 행동입니다.";
        if (s.Turn != seat) return "내 차례가 아닙니다.";
        int from = a.Need("from"), to = a.Need("to"), promotion = a.Int("promotion") ?? 0;
        if (!Moves(s).Any(m => m.From == from && m.To == to)) return "그렇게 둘 수 없습니다.";
        if (!Moves(s).Contains(new ChessMove(from, to, promotion))) return "폰을 무엇으로 바꿀지 고르세요.";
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
        s.Say($"{s.Names[s.Turn]}: " + (castle ? "캐슬링" : $"{PieceNames[piece]} {ChessMove.Square(move.From)}→{ChessMove.Square(move.To)}")
            + (taken > 0 ? $", {PieceNames[taken]} 잡음" : "") + (move.Promotion > 0 ? $", {PieceNames[move.Promotion]}으로 승격" : "") + (next.InCheck ? " — 체크!" : ""));
        var mover = s.Turn;
        s.Turn = 1 - mover;
        s.Seen.Add(Key(s.Fen));
        switch (next.Outcome())
        {
            case ChessOutcome.Checkmate: Win(s, mover, "체크메이트"); break;
            case ChessOutcome.Stalemate: Draw(s, "스테일메이트: 둘 수 있는 수가 없습니다"); break;
            case ChessOutcome.FiftyMoves: Draw(s, "50수 동안 폰이 움직이지도, 말이 잡히지도 않았습니다"); break;
            case ChessOutcome.InsufficientMaterial: Draw(s, "남은 말로는 이길 수 없습니다"); break;
            default:
                if (s.Seen.Count(k => k == s.Seen[^1]) >= 3) Draw(s, "같은 국면이 세 번 나왔습니다");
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
