namespace Neo.Drop.Server;

/// <summary>
/// Neo Drop 규칙 — 서버가 클라이언트의 입력 기록을 처음부터 다시 두어 점수를 계산한다 (클라이언트가 보낸 점수를 믿지 않는다).
/// 클라이언트(samples/Drop/cocos/assets/scripts/game/DropRules.ts)와 같은 규칙 · 같은 난수라 같은 기록이면 같은 결과가 나온다.
/// 두 구현이 같은지는 samples/Drop/fixtures/replays.json 으로 양쪽 테스트가 확인한다.
/// </summary>
/// <remarks>
/// 판: 가로 9칸 · 세로 16칸, 위가 0행. 조각 6가지(3칸 2개 · 4칸 4개)가 시드로 정해진 순서로 나온다.
/// 입력 기록은 문자 하나가 동작 하나: L(왼쪽) · R(오른쪽) · C(시계 방향 회전) · D(한 칸 내림 — 중력 · 소프트 드롭, 더 못 내려가면 고정) · H(바로 떨어뜨려 고정).
/// 점수(값은 rules.json 의 points): 바로 떨어뜨린 칸마다, 그리고 한 번에 지운 줄 수마다 × 단계.
/// </remarks>
public sealed class DropEngine
{
    public const int Width = 9;
    public const int Height = 16;
    public const int RulesVersion = 1;

    /// <summary>조각 모양 (회전 0). 칸 좌표 (x, y) — 이름은 화면 표시용.</summary>
    public static readonly IReadOnlyList<(string Name, (int X, int Y)[] Cells)> Shapes =
    [
        ("Bar", [(0, 0), (1, 0), (2, 0)]),
        ("Bend", [(0, 0), (0, 1), (1, 1)]),
        ("Block", [(0, 0), (1, 0), (0, 1), (1, 1)]),
        ("Fork", [(0, 0), (1, 0), (2, 0), (1, 1)]),
        ("Step", [(1, 0), (2, 0), (0, 1), (1, 1)]),
        ("Hook", [(0, 0), (0, 1), (0, 2), (1, 2)]),
    ];

    private static readonly int[] Kicks = [0, -1, 1];
    private static readonly (int X, int Y)[][][] Rotations = BuildRotations();

    private readonly byte[] _board = new byte[Width * Height];
    private readonly DropPoints _points;
    private uint _random;

    public DropEngine(uint seed, DropPoints points)
    {
        _points = points;
        _random = seed == 0 ? 0x9E3779B9u : seed;
        Kind = Draw();
        Next = Draw();
        Spawn();
    }

    public int Kind { get; private set; }
    public int Next { get; private set; }
    public int Rotation { get; private set; }
    public int X { get; private set; }
    public int Y { get; private set; }
    public long Score { get; private set; }
    public int Lines { get; private set; }
    public int Pieces { get; private set; }
    public bool Over { get; private set; }

    /// <summary>칸 (x, y) 의 값: 0 = 빈칸, n = (n-1)번 조각이 남긴 칸.</summary>
    public int Cell(int x, int y) => _board[y * Width + x];

    /// <summary>동작 하나. 알 수 없는 문자거나 게임이 끝난 뒤면 false (기록이 잘못됐다).</summary>
    public bool Apply(char action)
    {
        if (Over) return false;
        switch (action)
        {
            case 'L':
                if (Fits(Kind, Rotation, X - 1, Y)) X--;
                return true;
            case 'R':
                if (Fits(Kind, Rotation, X + 1, Y)) X++;
                return true;
            case 'C':
                var rotation = (Rotation + 1) % 4;
                foreach (var kick in Kicks)
                {
                    if (!Fits(Kind, rotation, X + kick, Y)) continue;
                    Rotation = rotation;
                    X += kick;
                    break;
                }

                return true;
            case 'D':
                if (Fits(Kind, Rotation, X, Y + 1)) Y++;
                else Lock();
                return true;
            case 'H':
                var dropped = 0;
                while (Fits(Kind, Rotation, X, Y + 1))
                {
                    Y++;
                    dropped++;
                }

                Score += _points.PerDroppedCell * dropped;
                Lock();
                return true;
            default:
                return false;
        }
    }

    /// <summary>시드와 입력 기록으로 처음부터 다시 둔다. 잘못된 동작이 있으면 그 위치를 돌려준다.</summary>
    public static DropReplay Replay(uint seed, string actions, DropPoints points)
    {
        var engine = new DropEngine(seed, points);
        for (var i = 0; i < actions.Length; i++)
        {
            if (!engine.Apply(actions[i])) return new DropReplay(engine.Score, engine.Lines, engine.Pieces, engine.Over, i);
        }

        return new DropReplay(engine.Score, engine.Lines, engine.Pieces, engine.Over, null);
    }

    public static IReadOnlyList<(int X, int Y)> Shape(int kind, int rotation) => Rotations[kind][rotation];

    private int Draw()
    {
        // xorshift32 — TS 와 비트 단위로 같다
        var x = _random;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _random = x;
        return (int)(x % (uint)Shapes.Count);
    }

    private void Spawn()
    {
        Rotation = 0;
        X = (Width - (Rotations[Kind][0].Max(c => c.X) + 1)) / 2;
        Y = 0;
        if (!Fits(Kind, 0, X, Y)) Over = true;
    }

    private bool Fits(int kind, int rotation, int x, int y)
    {
        foreach (var (cx, cy) in Rotations[kind][rotation])
        {
            int px = x + cx, py = y + cy;
            if (px < 0 || px >= Width || py < 0 || py >= Height || _board[py * Width + px] != 0) return false;
        }

        return true;
    }

    private void Lock()
    {
        foreach (var (cx, cy) in Rotations[Kind][Rotation])
            _board[(Y + cy) * Width + X + cx] = (byte)(Kind + 1);
        Pieces++;

        var cleared = 0;
        for (var row = Height - 1; row >= 0; row--)
        {
            var full = true;
            for (var col = 0; col < Width && full; col++) full = _board[row * Width + col] != 0;
            if (!full) continue;

            Array.Copy(_board, 0, _board, Width, row * Width);   // 위의 줄들을 한 줄씩 내린다
            Array.Clear(_board, 0, Width);
            cleared++;
            row++;   // 내려온 줄을 다시 본다
        }

        Score += _points.Lines[cleared] * (1 + Lines / _points.LinesPerLevel);
        Lines += cleared;

        Kind = Next;
        Next = Draw();
        Spawn();
    }

    private static (int X, int Y)[][][] BuildRotations()
    {
        var result = new (int X, int Y)[Shapes.Count][][];
        for (var kind = 0; kind < Shapes.Count; kind++)
        {
            result[kind] = new (int X, int Y)[4][];
            var cells = Shapes[kind].Cells;
            for (var r = 0; r < 4; r++)
            {
                result[kind][r] = cells;
                // 시계 방향 90도: (x, y) → (높이-1-y, x), 왼쪽 위를 (0, 0) 으로
                var maxY = cells.Max(c => c.Y);
                cells = cells.Select(c => (maxY - c.Y, c.X)).ToArray();
                int minX = cells.Min(c => c.Item1), minY = cells.Min(c => c.Item2);
                cells = cells.Select(c => (c.Item1 - minX, c.Item2 - minY)).OrderBy(c => c.Item2).ThenBy(c => c.Item1).ToArray();
            }
        }

        return result;
    }
}

/// <summary>다시 둔 결과. <see cref="InvalidAt"/> 가 있으면 그 위치의 동작이 잘못됐다.</summary>
public sealed record DropReplay(long Score, int Lines, int Pieces, bool Over, int? InvalidAt);
