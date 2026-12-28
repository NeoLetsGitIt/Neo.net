using Neo.Board.Games;

namespace Neo.Board.Tests;

/// <summary>주차장 탈출의 문제 파일(samples/Board/Neo.Board.Games/parking-puzzles.txt)을 확인하고, 다시 만든다.</summary>
public class ParkingPuzzleTests
{
    private const int PerLevel = 120;

    /// <summary>난이도마다 움직임의 최소 · 최대, 차의 최소 · 최대 (내 차 빼고).</summary>
    private static readonly (int Low, int High, int Few, int Many)[] Levels = [(5, 9, 6, 9), (12, 17, 8, 11), (18, 60, 9, 12)];

    [Fact]
    public void Every_puzzle_takes_exactly_the_stated_moves()
    {
        Assert.Equal(3 * PerLevel, ParkingLot.Puzzles.SelectMany(l => l).Select(p => p.Board).Distinct().Count());
        for (var level = 0; level < 3; level++)
        {
            Assert.All(ParkingLot.Puzzles[level], p =>
            {
                Assert.InRange(p.Moves, Levels[level].Low, Levels[level].High);
                Assert.Equal(36, p.Board.Length);
                Assert.Equal(p.Moves, ParkingLot.Next(p.Board)!.Value.Left);
            });
        }
    }

    /// <summary>문제를 새로 만들 때만: 환경 변수 NEO_PARKING_OUT 에 쓸 파일 경로를 주고 돌린다.</summary>
    [Fact]
    public void Make_a_new_puzzle_file_when_asked()
    {
        if (Environment.GetEnvironmentVariable("NEO_PARKING_OUT") is not { Length: > 0 } path) return;
        var made = new List<string>[3];
        for (var level = 0; level < 3; level++)
        {
            var now = level;
            made[level] = [.. Enumerable.Range(0, PerLevel * 11 / 10).AsParallel().Select(seed => Make(now, new Random(seed * 3 + now)))
                .DistinctBy(p => p.Puzzle).OrderBy(p => p.Moves).ThenBy(p => p.Puzzle, StringComparer.Ordinal).Take(PerLevel).Select(p => $"{now} {p.Moves} {p.Puzzle}")];
        }

        File.WriteAllText(path, string.Join('\n', made.SelectMany(m => m)) + "\n");
    }

    public static (string Puzzle, int Moves) Make(int level, Random rng)
    {
        var (low, high, few, many) = Levels[level];
        while (true)
        {
            var (cars, start) = Scatter(rng, rng.Next(few, many + 1));
            var far = Distances(cars, start, 20_000);
            if (far is null) continue;
            var fits = far.Where(d => d.Value >= low && d.Value <= high).Select(d => d.Key).Order().ToList();
            if (fits.Count == 0) continue;
            if (level == 2)
            {
                var most = fits.Max(f => far[f]);   // 어려움은 그 배치에서 가장 먼 판
                fits = [.. fits.Where(f => far[f] == most)];
            }

            var pick = rng.Pick(fits);
            return (ParkingLot.Draw(cars, pick), far[pick]);
        }
    }

    private static (ParkingLot.Car[] Cars, ulong State) Scatter(Random rng, int count)
    {
        var cars = new List<ParkingLot.Car> { new(ParkingLot.ExitRow, 2, true) };
        var state = (ulong)rng.Next(3);
        var taken = cars[0].Mask((int)state);
        for (var tries = 0; tries < 200 && cars.Count <= count; tries++)
        {
            var car = new ParkingLot.Car(rng.Next(ParkingLot.Size), rng.Next(4) == 0 ? 3 : 2, rng.Next(2) == 0);
            if (car is { Across: true, Line: ParkingLot.ExitRow }) continue;   // 나가는 길에 가로로 선 차는 비킬 수 없다
            var at = rng.Next(ParkingLot.Size - car.Length + 1);
            if ((taken & car.Mask(at)) != 0) continue;
            taken |= car.Mask(at);
            state |= (ulong)at << (cars.Count * 3);
            cars.Add(car);
        }

        return ([.. cars], state);
    }

    /// <summary>이 배치에서 닿을 수 있는 모든 판의 "나가기까지 움직임". 나갈 수 없거나 판이 너무 많으면 null.</summary>
    private static Dictionary<ulong, int>? Distances(ParkingLot.Car[] cars, ulong start, int most)
    {
        var seen = new HashSet<ulong> { start };
        var queue = new Queue<ulong>([start]);
        while (queue.TryDequeue(out var now))
        {
            foreach (var (to, _, _) in ParkingLot.Steps(cars, now)) if (seen.Add(to)) queue.Enqueue(to);
            if (seen.Count > most) return null;
        }

        // 움직임은 그대로 되돌릴 수 있으니, 나간 판들에서 거꾸로 퍼진다
        var far = seen.Where(ParkingLot.Out).ToDictionary(k => k, _ => 0);
        if (far.Count == 0) return null;
        foreach (var goal in far.Keys) queue.Enqueue(goal);
        while (queue.TryDequeue(out var now))
            foreach (var (to, _, _) in ParkingLot.Steps(cars, now)) if (far.TryAdd(to, far[now] + 1)) queue.Enqueue(to);
        return far;
    }
}
