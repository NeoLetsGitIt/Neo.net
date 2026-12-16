using System;
using System.Collections.Generic;
using System.Text;

namespace Neo.Chess.Shared;

/// <summary>기물 종류 (부호 없는 값). 판의 칸 값은 백이 양수, 흑이 음수.</summary>
public static class Piece
{
    public const int None = 0, Pawn = 1, Knight = 2, Bishop = 3, Rook = 4, Queen = 5, King = 6;

    private const string Letters = ".pnbrqk";

    /// <summary>FEN 글자 (백 대문자 · 흑 소문자, 빈칸 '.').</summary>
    public static char Letter(int piece)
    {
        var c = Letters[Math.Abs(piece)];
        return piece > 0 ? char.ToUpperInvariant(c) : c;
    }

    public static int FromLetter(char c)
    {
        var type = Letters.IndexOf(char.ToLowerInvariant(c));
        if (type <= 0) throw new FormatException($"기물 글자가 아닙니다: {c}");
        return char.IsUpper(c) ? type : -type;
    }
}

/// <summary>수 하나 — 칸 번호(0 = a1, 7 = h1, 63 = h8)와 승격 기물 종류.</summary>
public readonly struct ChessMove : IEquatable<ChessMove>
{
    public ChessMove(int from, int to, int promotion = Piece.None)
    {
        From = from;
        To = to;
        Promotion = promotion;
    }

    public int From { get; }
    public int To { get; }
    public int Promotion { get; }

    /// <summary>UCI 표기 ("e2e4", 승격 "e7e8q").</summary>
    public string Uci => Square(From) + Square(To) + (Promotion == Piece.None ? "" : char.ToLowerInvariant(Piece.Letter(Promotion)).ToString());

    public static string Square(int index) => $"{(char)('a' + index % 8)}{(char)('1' + index / 8)}";

    public static int ParseSquare(string text, int offset)
    {
        int file = text[offset] - 'a', rank = text[offset + 1] - '1';
        if (file is < 0 or > 7 || rank is < 0 or > 7) throw new FormatException($"칸 표기가 아닙니다: {text}");
        return rank * 8 + file;
    }

    public static bool TryParse(string? uci, out ChessMove move)
    {
        move = default;
        if (uci is null || uci.Length is not (4 or 5)) return false;
        try
        {
            var promotion = uci.Length == 5 ? Math.Abs(Piece.FromLetter(uci[4])) : Piece.None;
            if (promotion is Piece.Pawn or Piece.King) return false;
            move = new ChessMove(ParseSquare(uci, 0), ParseSquare(uci, 2), promotion);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    public bool Equals(ChessMove other) => From == other.From && To == other.To && Promotion == other.Promotion;

    public override bool Equals(object? obj) => obj is ChessMove other && Equals(other);

    public override int GetHashCode() => (From * 64 + To) * 8 + Promotion;

    public override string ToString() => Uci;
}

/// <summary>대국 상태.</summary>
public enum ChessOutcome
{
    Ongoing,
    Checkmate,
    Stalemate,
    FiftyMoves,
    InsufficientMaterial,
}

/// <summary>
/// 체스 국면과 규칙 (이 저장소에서 직접 구현 — 외부 라이브러리 없음). 서버가 수의 합법성 · 체크 · 체크메이트 · 스테일메이트를 판정하고,
/// 클라이언트는 같은 코드로 둘 수 있는 칸을 미리 보여 준다. 국면은 바꾸지 않고 <see cref="Play"/> 가 새 국면을 돌려준다.
/// 캐슬링 · 앙파상 · 승격 · 50수 규칙 · 기물 부족 무승부를 다룬다 (3회 동형 반복은 다루지 않는다).
/// </summary>
public sealed class ChessPosition
{
    public const string StartFen = "rnbqkbnr/pppppppp/8/8/8/8/PPPPPPPP/RNBQKBNR w KQkq - 0 1";

    private const int WhiteKingSide = 1, WhiteQueenSide = 2, BlackKingSide = 4, BlackQueenSide = 8;

    private static readonly (int File, int Rank)[] KnightSteps = [(1, 2), (2, 1), (2, -1), (1, -2), (-1, -2), (-2, -1), (-2, 1), (-1, 2)];
    private static readonly (int File, int Rank)[] KingSteps = [(1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
    private static readonly (int File, int Rank)[] RookDirections = [(1, 0), (-1, 0), (0, 1), (0, -1)];
    private static readonly (int File, int Rank)[] BishopDirections = [(1, 1), (1, -1), (-1, 1), (-1, -1)];

    private readonly int[] _board = new int[64];

    private ChessPosition()
    {
    }

    /// <summary>둘 차례: 백 +1, 흑 -1.</summary>
    public int SideToMove { get; private set; }

    public int Castling { get; private set; }

    /// <summary>앙파상으로 잡을 수 있는 칸 (없으면 -1).</summary>
    public int EnPassant { get; private set; } = -1;

    public int HalfmoveClock { get; private set; }

    public int FullmoveNumber { get; private set; } = 1;

    public bool WhiteToMove => SideToMove > 0;

    public int this[int square] => _board[square];

    public static ChessPosition Start() => FromFen(StartFen);

    public static ChessPosition FromFen(string fen)
    {
        var parts = fen.Split(' ');
        if (parts.Length < 4) throw new FormatException("FEN 이 아닙니다.");
        var position = new ChessPosition();
        int rank = 7, file = 0;
        foreach (var c in parts[0])
        {
            if (c == '/')
            {
                rank--;
                file = 0;
            }
            else if (char.IsDigit(c))
            {
                file += c - '0';
            }
            else
            {
                position._board[rank * 8 + file++] = Piece.FromLetter(c);
            }
        }

        position.SideToMove = parts[1] == "b" ? -1 : 1;
        foreach (var c in parts[2])
        {
            position.Castling |= c switch { 'K' => WhiteKingSide, 'Q' => WhiteQueenSide, 'k' => BlackKingSide, 'q' => BlackQueenSide, _ => 0 };
        }

        position.EnPassant = parts[3] == "-" ? -1 : ChessMove.ParseSquare(parts[3], 0);
        if (parts.Length > 4) position.HalfmoveClock = int.Parse(parts[4]);
        if (parts.Length > 5) position.FullmoveNumber = int.Parse(parts[5]);
        return position;
    }

    public string ToFen()
    {
        var sb = new StringBuilder();
        for (var rank = 7; rank >= 0; rank--)
        {
            var empty = 0;
            for (var file = 0; file < 8; file++)
            {
                var piece = _board[rank * 8 + file];
                if (piece == 0)
                {
                    empty++;
                    continue;
                }

                if (empty > 0) sb.Append(empty);
                empty = 0;
                sb.Append(Piece.Letter(piece));
            }

            if (empty > 0) sb.Append(empty);
            if (rank > 0) sb.Append('/');
        }

        sb.Append(WhiteToMove ? " w " : " b ");
        var castling = (Castling & WhiteKingSide) != 0 ? "K" : "";
        castling += (Castling & WhiteQueenSide) != 0 ? "Q" : "";
        castling += (Castling & BlackKingSide) != 0 ? "k" : "";
        castling += (Castling & BlackQueenSide) != 0 ? "q" : "";
        sb.Append(castling.Length == 0 ? "-" : castling);
        sb.Append(' ').Append(EnPassant < 0 ? "-" : ChessMove.Square(EnPassant));
        sb.Append(' ').Append(HalfmoveClock).Append(' ').Append(FullmoveNumber);
        return sb.ToString();
    }

    /// <summary>둘 차례인 쪽의 왕이 공격받고 있다.</summary>
    public bool InCheck => IsAttacked(KingSquare(SideToMove), -SideToMove);

    /// <summary>둘 수 있는 수 전부 (자기 왕을 공격받게 두는 수는 뺀다).</summary>
    public List<ChessMove> LegalMoves()
    {
        var result = new List<ChessMove>();
        foreach (var move in PseudoLegalMoves())
        {
            var next = Apply(move);
            if (!next.IsAttacked(next.KingSquare(SideToMove), next.SideToMove)) result.Add(move);
        }

        return result;
    }

    public bool IsLegal(ChessMove move) => LegalMoves().Contains(move);

    /// <summary>합법인 수를 두어 새 국면을. 합법이 아니면 null.</summary>
    public ChessPosition? Play(ChessMove move) => IsLegal(move) ? Apply(move) : null;

    public ChessOutcome Outcome()
    {
        if (LegalMoves().Count == 0) return InCheck ? ChessOutcome.Checkmate : ChessOutcome.Stalemate;
        if (HalfmoveClock >= 100) return ChessOutcome.FiftyMoves;
        if (InsufficientMaterial()) return ChessOutcome.InsufficientMaterial;
        return ChessOutcome.Ongoing;
    }

    /// <summary>수를 센다 (규칙 확인용 — 알려진 값과 비교).</summary>
    public long Perft(int depth)
    {
        if (depth == 0) return 1;
        var moves = LegalMoves();
        if (depth == 1) return moves.Count;
        long total = 0;
        foreach (var move in moves) total += Apply(move).Perft(depth - 1);
        return total;
    }

    private bool InsufficientMaterial()
    {
        var minors = 0;
        for (var i = 0; i < 64; i++)
        {
            switch (Math.Abs(_board[i]))
            {
                case Piece.Pawn or Piece.Rook or Piece.Queen:
                    return false;
                case Piece.Knight or Piece.Bishop:
                    minors++;
                    break;
            }
        }

        return minors <= 1;
    }

    private int KingSquare(int side)
    {
        for (var i = 0; i < 64; i++)
        {
            if (_board[i] == Piece.King * side) return i;
        }

        return -1;
    }

    /// <summary><paramref name="by"/> 쪽(+1 백, -1 흑)이 칸을 공격한다.</summary>
    public bool IsAttacked(int square, int by)
    {
        if (square < 0) return false;
        int file = square % 8, rank = square / 8;

        // 폰: 공격하는 폰은 by 쪽에서 볼 때 한 줄 뒤 대각선에 있다
        var pawnRank = rank - by;
        if (pawnRank is >= 0 and < 8)
        {
            foreach (var df in new[] { -1, 1 })
            {
                var f = file + df;
                if (f is >= 0 and < 8 && _board[pawnRank * 8 + f] == Piece.Pawn * by) return true;
            }
        }

        foreach (var (df, dr) in KnightSteps)
        {
            if (At(file + df, rank + dr) == Piece.Knight * by) return true;
        }

        foreach (var (df, dr) in KingSteps)
        {
            if (At(file + df, rank + dr) == Piece.King * by) return true;
        }

        return Slides(file, rank, RookDirections, Piece.Rook * by, Piece.Queen * by)
            || Slides(file, rank, BishopDirections, Piece.Bishop * by, Piece.Queen * by);
    }

    private bool Slides(int file, int rank, (int File, int Rank)[] directions, int piece, int queen)
    {
        foreach (var (df, dr) in directions)
        {
            int f = file + df, r = rank + dr;
            while (f is >= 0 and < 8 && r is >= 0 and < 8)
            {
                var p = _board[r * 8 + f];
                if (p != 0)
                {
                    if (p == piece || p == queen) return true;
                    break;
                }

                f += df;
                r += dr;
            }
        }

        return false;
    }

    /// <summary>판 밖이면 int.MinValue (어떤 기물과도 같지 않다).</summary>
    private int At(int file, int rank) => file is >= 0 and < 8 && rank is >= 0 and < 8 ? _board[rank * 8 + file] : int.MinValue;

    private IEnumerable<ChessMove> PseudoLegalMoves()
    {
        var side = SideToMove;
        for (var from = 0; from < 64; from++)
        {
            var piece = _board[from];
            if (piece == 0 || Math.Sign(piece) != side) continue;
            int file = from % 8, rank = from / 8;
            switch (Math.Abs(piece))
            {
                case Piece.Pawn:
                    foreach (var move in PawnMoves(from, file, rank, side)) yield return move;
                    break;
                case Piece.Knight:
                    foreach (var (df, dr) in KnightSteps)
                    {
                        if (Target(file + df, rank + dr, side) is { } to) yield return new ChessMove(from, to);
                    }

                    break;
                case Piece.Bishop:
                    foreach (var to in Rays(file, rank, BishopDirections, side)) yield return new ChessMove(from, to);
                    break;
                case Piece.Rook:
                    foreach (var to in Rays(file, rank, RookDirections, side)) yield return new ChessMove(from, to);
                    break;
                case Piece.Queen:
                    foreach (var to in Rays(file, rank, RookDirections, side)) yield return new ChessMove(from, to);
                    foreach (var to in Rays(file, rank, BishopDirections, side)) yield return new ChessMove(from, to);
                    break;
                case Piece.King:
                    foreach (var (df, dr) in KingSteps)
                    {
                        if (Target(file + df, rank + dr, side) is { } to) yield return new ChessMove(from, to);
                    }

                    foreach (var move in CastlingMoves(from, side)) yield return move;
                    break;
            }
        }
    }

    /// <summary>빈칸이거나 상대 기물이면 그 칸.</summary>
    private int? Target(int file, int rank, int side)
    {
        if (file is < 0 or > 7 || rank is < 0 or > 7) return null;
        var p = _board[rank * 8 + file];
        return p == 0 || Math.Sign(p) != side ? rank * 8 + file : null;
    }

    private IEnumerable<int> Rays(int file, int rank, (int File, int Rank)[] directions, int side)
    {
        foreach (var (df, dr) in directions)
        {
            int f = file + df, r = rank + dr;
            while (f is >= 0 and < 8 && r is >= 0 and < 8)
            {
                var p = _board[r * 8 + f];
                if (p != 0 && Math.Sign(p) == side) break;
                yield return r * 8 + f;
                if (p != 0) break;
                f += df;
                r += dr;
            }
        }
    }

    private IEnumerable<ChessMove> PawnMoves(int from, int file, int rank, int side)
    {
        var lastRank = side > 0 ? 7 : 0;
        var startRank = side > 0 ? 1 : 6;
        var ahead = rank + side;
        if (ahead is < 0 or > 7) yield break;

        if (_board[ahead * 8 + file] == 0)
        {
            foreach (var move in WithPromotions(from, ahead * 8 + file, ahead == lastRank)) yield return move;
            var twoAhead = rank + 2 * side;
            if (rank == startRank && _board[twoAhead * 8 + file] == 0) yield return new ChessMove(from, twoAhead * 8 + file);
        }

        foreach (var df in new[] { -1, 1 })
        {
            var f = file + df;
            if (f is < 0 or > 7) continue;
            var to = ahead * 8 + f;
            var p = _board[to];
            if ((p != 0 && Math.Sign(p) != side) || to == EnPassant)
            {
                foreach (var move in WithPromotions(from, to, ahead == lastRank)) yield return move;
            }
        }
    }

    private static IEnumerable<ChessMove> WithPromotions(int from, int to, bool promote)
    {
        if (!promote)
        {
            yield return new ChessMove(from, to);
            yield break;
        }

        yield return new ChessMove(from, to, Piece.Queen);
        yield return new ChessMove(from, to, Piece.Rook);
        yield return new ChessMove(from, to, Piece.Bishop);
        yield return new ChessMove(from, to, Piece.Knight);
    }

    private IEnumerable<ChessMove> CastlingMoves(int from, int side)
    {
        var home = side > 0 ? 4 : 60;
        if (from != home || IsAttacked(home, -side)) yield break;
        int kingSide = side > 0 ? WhiteKingSide : BlackKingSide, queenSide = side > 0 ? WhiteQueenSide : BlackQueenSide;

        // 왕이 지나가는 칸이 비어 있고 공격받지 않아야 한다 (도착 칸은 LegalMoves 가 확인)
        if ((Castling & kingSide) != 0 && _board[home + 1] == 0 && _board[home + 2] == 0 && _board[home + 3] == Piece.Rook * side
            && !IsAttacked(home + 1, -side))
            yield return new ChessMove(home, home + 2);
        if ((Castling & queenSide) != 0 && _board[home - 1] == 0 && _board[home - 2] == 0 && _board[home - 3] == 0 && _board[home - 4] == Piece.Rook * side
            && !IsAttacked(home - 1, -side))
            yield return new ChessMove(home, home - 2);
    }

    /// <summary>수를 그대로 둔 새 국면 (합법인지 보지 않는다).</summary>
    private ChessPosition Apply(ChessMove move)
    {
        var next = new ChessPosition
        {
            SideToMove = -SideToMove,
            Castling = Castling,
            EnPassant = -1,
            HalfmoveClock = HalfmoveClock + 1,
            FullmoveNumber = FullmoveNumber + (SideToMove < 0 ? 1 : 0),
        };
        Array.Copy(_board, next._board, 64);
        var board = next._board;
        var piece = board[move.From];
        var captured = board[move.To];
        var type = Math.Abs(piece);

        board[move.To] = move.Promotion != Piece.None ? move.Promotion * SideToMove : piece;
        board[move.From] = 0;

        if (type == Piece.Pawn)
        {
            next.HalfmoveClock = 0;
            if (move.To == EnPassant) board[move.To - 8 * SideToMove] = 0;   // 앙파상: 지나간 폰을 잡는다
            if (Math.Abs(move.To - move.From) == 16) next.EnPassant = (move.From + move.To) / 2;
        }

        if (captured != 0) next.HalfmoveClock = 0;

        if (type == Piece.King && Math.Abs(move.To - move.From) == 2)
        {
            // 캐슬링: 룩도 옮긴다
            var kingSide = move.To > move.From;
            int rookFrom = kingSide ? move.From + 3 : move.From - 4, rookTo = kingSide ? move.From + 1 : move.From - 1;
            board[rookTo] = board[rookFrom];
            board[rookFrom] = 0;
        }

        next.Castling &= ~(CastlingLost(move.From) | CastlingLost(move.To));
        return next;
    }

    /// <summary>이 칸의 왕 · 룩이 움직이거나 잡히면 잃는 캐슬링 권리.</summary>
    private static int CastlingLost(int square) => square switch
    {
        4 => WhiteKingSide | WhiteQueenSide,
        0 => WhiteQueenSide,
        7 => WhiteKingSide,
        60 => BlackKingSide | BlackQueenSide,
        56 => BlackQueenSide,
        63 => BlackKingSide,
        _ => 0,
    };
}

/// <summary>수 목록으로 대국을 처음부터 다시 둔다 — 서버는 DB 에 수 목록만 두고, 재접속한 클라이언트도 같은 방법으로 국면을 만든다.</summary>
public static class ChessGameReplay
{
    /// <summary>수 목록(UCI)을 차례로 둔 국면. 합법이 아닌 수가 있으면 null.</summary>
    public static ChessPosition? Replay(IEnumerable<string> moves)
    {
        var position = ChessPosition.Start();
        foreach (var uci in moves)
        {
            if (!ChessMove.TryParse(uci, out var move)) return null;
            var next = position.Play(move);
            if (next is null) return null;
            position = next;
        }

        return position;
    }
}
