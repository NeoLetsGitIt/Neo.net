using Neo.Chess.Shared;

namespace Neo.Chess.Tests;

public class ChessRulesTests
{
    /// <summary>수 생성 수 — 널리 쓰이는 시험 국면의 알려진 값 (캐슬링 · 앙파상 · 승격 · 핀 · 체크 회피가 모두 들어간다).</summary>
    [Theory]
    [InlineData(ChessPosition.StartFen, 1, 20L)]
    [InlineData(ChessPosition.StartFen, 2, 400L)]
    [InlineData(ChessPosition.StartFen, 3, 8902L)]
    [InlineData(ChessPosition.StartFen, 4, 197281L)]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 1, 48L)]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 2, 2039L)]
    [InlineData("r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1", 3, 97862L)]
    [InlineData("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", 3, 2812L)]
    [InlineData("8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1", 4, 43238L)]
    [InlineData("r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1", 3, 9467L)]
    [InlineData("rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8", 3, 62379L)]
    public void Perft_matches_known_counts(string fen, int depth, long expected)
        => Assert.Equal(expected, ChessPosition.FromFen(fen).Perft(depth));

    [Fact]
    public void Fools_mate_is_checkmate_for_black()
    {
        var position = ChessGameReplay.Replay(["f2f3", "e7e5", "g2g4", "d8h4"])!;
        Assert.True(position.InCheck);
        Assert.Equal(ChessOutcome.Checkmate, position.Outcome());
        Assert.True(position.WhiteToMove);   // 둘 차례인 백이 졌다
    }

    [Fact]
    public void Stalemate_and_insufficient_material_are_draws()
    {
        Assert.Equal(ChessOutcome.Stalemate, ChessPosition.FromFen("7k/5Q2/6K1/8/8/8/8/8 b - - 0 1").Outcome());
        Assert.Equal(ChessOutcome.InsufficientMaterial, ChessPosition.FromFen("8/8/8/4k3/8/8/2N5/4K3 w - - 0 1").Outcome());
        Assert.Equal(ChessOutcome.FiftyMoves, ChessPosition.FromFen("8/8/8/4k3/8/8/2R5/4K3 w - - 100 80").Outcome());
    }

    [Fact]
    public void Illegal_moves_are_rejected_and_fen_round_trips()
    {
        var start = ChessPosition.Start();
        Assert.Null(start.Play(new ChessMove(ChessMove.ParseSquare("e2", 0), ChessMove.ParseSquare("e5", 0))));
        Assert.False(ChessMove.TryParse("e7e8k", out _));
        Assert.False(ChessMove.TryParse("z9e4", out _));
        Assert.Null(ChessGameReplay.Replay(["e2e4", "e2e4"]));
        Assert.Equal(ChessPosition.StartFen, start.ToFen());

        var afterE4 = ChessGameReplay.Replay(["e2e4"])!;
        Assert.Equal("rnbqkbnr/pppppppp/8/8/4P3/8/PPPP1PPP/RNBQKBNR b KQkq e3 0 1", afterE4.ToFen());
    }

    [Fact]
    public void Castling_en_passant_and_promotion()
    {
        // 캐슬링: 왕과 룩이 함께
        var castled = ChessPosition.FromFen("r3k2r/8/8/8/8/8/8/R3K2R w KQkq - 0 1").Play(Move("e1g1"))!;
        Assert.Equal("r3k2r/8/8/8/8/8/8/R4RK1 b kq - 1 1", castled.ToFen());

        // 앙파상: 지나간 폰을 잡는다
        var ep = ChessGameReplay.Replay(["e2e4", "a7a6", "e4e5", "d7d5", "e5d6"])!;
        Assert.Equal(Piece.None, ep[ChessMove.ParseSquare("d5", 0)]);

        // 승격
        var promoted = ChessPosition.FromFen("8/P6k/8/8/8/8/8/K7 w - - 0 1").Play(Move("a7a8n"))!;
        Assert.Equal(Piece.Knight, promoted[ChessMove.ParseSquare("a8", 0)]);
        Assert.Null(ChessPosition.FromFen("8/P6k/8/8/8/8/8/K7 w - - 0 1").Play(Move("a7a8")));   // 승격 기물을 정해야 한다
    }

    private static ChessMove Move(string uci) => ChessMove.TryParse(uci, out var move) ? move : throw new FormatException(uci);
}
