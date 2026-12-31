namespace Neo.Board.Games;

public sealed class ParkingEscapeState : RaceState
{
    /// <summary>이 판의 문제들. 36칸(6×6)에 차마다 한 글자, 빈칸은 점. A 가 내보낼 내 차다.</summary>
    public string[] Puzzles = [];

    /// <summary>문제마다 가장 적은 움직임.</summary>
    public int[] Best = [];

    /// <summary>자리마다: 지금 판, 푼 문제 수, 이 문제에서 움직인 횟수, 지난 문제까지의 횟수, 힌트.</summary>
    public string[] Boards = [];
    public int[] Stage = [];
    public int[] Moves = [];
    public int[] Total = [];
    public int[] Hints = [];

    /// <summary>자리마다 되돌릴 판들 (맨 뒤가 바로 앞의 판).</summary>
    public List<string>[] Undo = [];
}

/// <summary>주차장 판 하나를 읽고, 밀고, 푼다. 어떤 차든 한 번에 미는 만큼이 한 번의 움직임이다.</summary>
public static class ParkingLot
{
    public const int Size = 6;
    public const int ExitRow = 2;

    /// <summary>
    /// 난이도마다의 문제와 가장 적은 움직임. 어려운 배치는 찾는 데 몇 초씩 걸려 미리 만들어 둔다
    /// (tests/Samples/Neo.Board.Tests/ParkingPuzzleTests.cs 가 만들고 확인한다).
    /// </summary>
    public static IReadOnlyList<(string Board, int Moves)>[] Puzzles { get; } = Load();

    private static IReadOnlyList<(string, int)>[] Load()
    {
        using var file = new StreamReader(typeof(ParkingLot).Assembly.GetManifestResourceStream("parking-puzzles.txt")!);
        var all = file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim().Split(' ')).ToList();
        return [.. Enumerable.Range(0, 3).Select(level => all.Where(p => p[0] == level.ToString()).Select(p => (p[2], int.Parse(p[1]))).ToList())];
    }

    /// <summary>차 하나: 움직이는 줄, 길이, 가로인지. 자리(줄에서 몇 번째 칸)만 바뀐다.</summary>
    internal readonly record struct Car(int Line, int Length, bool Across)
    {
        public ulong Mask(int at)
        {
            var mask = 0UL;
            for (var i = 0; i < Length; i++) mask |= 1UL << Cell(at + i);
            return mask;
        }

        public int Cell(int at) => Across ? Line * Size + at : at * Size + Line;
    }

    /// <summary>가장 짧은 길로 풀 때의 다음 움직임과 남은 횟수. 풀 수 없으면 null.</summary>
    public static (int Car, int By, int Left)? Next(string board)
    {
        var (cars, start) = Read(board);
        var seen = new Dictionary<ulong, (ulong From, int Car, int By)> { [start] = (start, -1, 0) };
        var queue = new Queue<ulong>([start]);
        while (queue.TryDequeue(out var now))
        {
            if (Out(now))
            {
                var (left, step) = (0, seen[now]);
                for (var at = now; at != start; at = step.From) (step, left) = (seen[at], left + 1);
                return left == 0 ? null : (step.Car, step.By, left);
            }

            foreach (var (to, car, by) in Steps(cars, now)) if (seen.TryAdd(to, (now, car, by))) queue.Enqueue(to);
        }

        return null;
    }

    /// <summary>차를 by 칸 민 판. 막혔으면 null.</summary>
    public static string? Move(string board, int car, int by)
    {
        var (cars, state) = Read(board);
        if (car < 0 || car >= cars.Length || by == 0) return null;
        foreach (var step in Steps(cars, state)) if (step.Car == car && step.By == by) return Draw(cars, step.To);
        return null;
    }

    public static bool Out(string board) => board[ExitRow * Size + Size - 1] == 'A';

    // 판 하나 = 차마다 자리 3비트

    private static int At(ulong state, int car) => (int)(state >> (car * 3)) & 7;

    internal static bool Out(ulong state) => At(state, 0) == Size - 2;

    internal static List<(ulong To, int Car, int By)> Steps(Car[] cars, ulong state)
    {
        var steps = new List<(ulong, int, int)>();
        var taken = 0UL;
        for (var i = 0; i < cars.Length; i++) taken |= cars[i].Mask(At(state, i));
        for (var i = 0; i < cars.Length; i++)
        {
            var (car, at) = (cars[i], At(state, i));
            var others = taken & ~car.Mask(at);
            foreach (var way in (ReadOnlySpan<int>)[-1, 1])
            {
                for (var to = at + way; to >= 0 && to + car.Length <= Size && (others & car.Mask(to)) == 0; to += way)
                    steps.Add((state & ~(7UL << (i * 3)) | (ulong)to << (i * 3), i, to - at));
            }
        }

        return steps;
    }

    internal static string Draw(Car[] cars, ulong state)
    {
        var board = new char[Size * Size];
        Array.Fill(board, '.');
        for (var i = 0; i < cars.Length; i++)
            for (var k = 0; k < cars[i].Length; k++) board[cars[i].Cell(At(state, i) + k)] = (char)('A' + i);
        return new string(board);
    }

    private static (Car[] Cars, ulong State) Read(string board)
    {
        var cars = new List<Car>();
        var state = 0UL;
        for (var c = 'A'; board.IndexOf(c) is var first and >= 0; c++)
        {
            var across = first % Size < Size - 1 && board[first + 1] == c;
            var (row, column) = (first / Size, first % Size);
            state |= (ulong)(across ? column : row) << (cars.Count * 3);
            cars.Add(new Car(across ? row : column, board.Count(x => x == c), across));
        }

        return ([.. cars], state);
    }
}

/// <summary>주차장 탈출: 막아선 차들을 앞뒤로 밀어 내 차를 오른쪽 문으로 내보낸다. 세 문제를 먼저 푼 사람이 이긴다.</summary>
public sealed class ParkingEscape : RaceGame<ParkingEscapeState>
{
    private static readonly int Stages = BoardRules.Current.ParkingEscape.Stages;
    private const int MostUndo = 200;

    public override GameInfo Info { get; } = new("parking-escape", BoardText.Get("parking_escape.name"), BoardText.Get("parking_escape.summary"), 1, 6, false);

    protected override void Setup(ParkingEscapeState s, GameContext ctx)
    {
        s.Boards = [.. s.Names.Select(_ => "")];
        s.Stage = new int[s.Players];
        s.Moves = new int[s.Players];
        s.Total = new int[s.Players];
        s.Hints = new int[s.Players];
        s.Undo = [.. s.Names.Select(_ => new List<string>())];
    }

    protected override void Begin(ParkingEscapeState s, GameContext ctx)
    {
        var made = ctx.Rng.Shuffled(ParkingLot.Puzzles[s.Level]).Take(Stages).OrderBy(p => p.Moves).ToList();
        s.Puzzles = [.. made.Select(p => p.Board)];
        s.Best = [.. made.Select(p => p.Moves)];
        for (var i = 0; i < s.Players; i++) s.Boards[i] = s.Puzzles[0];
        s.Say(BoardText.Get("parking_escape.level_and_stages", LevelNames[s.Level], Stages));
    }

    protected override string? Solve(ParkingEscapeState s, int seat, GameAction a, GameContext ctx)
    {
        switch (a.Type)
        {
            case "move":
                if (ParkingLot.Move(s.Boards[seat], a.Need("car"), a.Need("by")) is not { } moved) return BoardText.Get("parking_escape.cannot_push");
                Go(s, seat, moved, ctx);
                return null;
            case "undo":
                if (s.Undo[seat].Count == 0) return BoardText.Get("parking_escape.nothing_to_undo");
                s.Boards[seat] = s.Undo[seat].Pop();
                s.Moves[seat]--;
                return null;
            case "reset":
                if (s.Moves[seat] == 0) return BoardText.Get("parking_escape.not_moved");
                Fresh(s, seat);
                return null;
            case "hint":
                if (s.Players > 1) return BoardText.Get("parking_escape.no_hint_in_race");
                var next = ParkingLot.Next(s.Boards[seat])!.Value;
                s.Hints[seat]++;
                Go(s, seat, ParkingLot.Move(s.Boards[seat], next.Car, next.By)!, ctx);
                return null;
            default: return BoardText.Get("common.unknown_action");
        }
    }

    private void Go(ParkingEscapeState s, int seat, string board, GameContext ctx)
    {
        s.Undo[seat].Add(s.Boards[seat]);
        if (s.Undo[seat].Count > MostUndo) s.Undo[seat].RemoveAt(0);
        s.Boards[seat] = board;
        s.Moves[seat]++;
        if (!ParkingLot.Out(board)) return;

        s.Total[seat] += s.Moves[seat];
        s.Stage[seat]++;
        s.Say(BoardText.Get("parking_escape.escaped", s.Names[seat], s.Stage[seat], s.Moves[seat]));
        if (s.Stage[seat] == Stages) Solved(s, seat, ctx, BoardText.Get("parking_escape.solved_detail", s.Total[seat], s.Best.Sum()));
        else Fresh(s, seat);
    }

    /// <summary>지금 문제를 처음 모양으로.</summary>
    private static void Fresh(ParkingEscapeState s, int seat)
    {
        s.Boards[seat] = s.Puzzles[s.Stage[seat]];
        s.Moves[seat] = 0;
        s.Undo[seat].Clear();
    }

    protected override int[] Scores(ParkingEscapeState s) => [.. s.Stage];

    protected override object Show(ParkingEscapeState s, int seat)
    {
        var mine = seat >= 0 && s.Level >= 0;
        return new
        {
            level = s.Level,
            leader = Leader(s),
            board = mine ? s.Boards[seat] : "",
            stage = s.Stage,
            stages = Stages,
            best = mine && s.Result is null ? s.Best[s.Stage[seat]] : 0,
            moves = mine ? s.Moves[seat] : 0,
            total = s.Total,
            undo = mine && s.Undo[seat].Count > 0,
            hints = seat < 0 ? 0 : s.Hints[seat],
            startedAt = s.StartedAt,
            ending = s.Ending,
        };
    }
}
