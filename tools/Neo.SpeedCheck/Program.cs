using System.Diagnostics;
using System.Text;
using Neo.SpeedCheck;

// 웹 API 와 보드게임 서버의 속도를 1분 안에 잰다. 고치기 전과 뒤에 같은 PC 에서 돌려 비교한다 (다른 PC 의 수치와는 비교하지 않는다).
//   dotnet run -c Release --project tools/Neo.SpeedCheck [-- web|board] [--clients=32] [--rooms=25] [--seconds=4]
Neo.Samples.ProcessSpeed.UseAllCores();
Console.OutputEncoding = Encoding.UTF8;
var only = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
int Option(string name, int value) => args.FirstOrDefault(a => a.StartsWith($"--{name}=", StringComparison.Ordinal)) is { } a ? int.Parse(a[(name.Length + 3)..]) : value;
var seconds = TimeSpan.FromSeconds(Option("seconds", 4));
var total = Stopwatch.StartNew();
var failed = false;

#if DEBUG
Console.WriteLine("주의: Debug 빌드입니다. 수치를 비교하려면 -c Release 로 실행하세요.");
#endif

if (only is null or "web")
{
    await using var server = await ServerProcess.StartAsync("src/Services/Sample/Neo.Sample.Web");
    var clients = Option("clients", 32);
    Print($"웹 API (동시 {clients}명)", await WebApiCheck.RunAsync(server, clients, seconds), server);
}

if (only is null or "board")
{
    var database = Path.Combine(Path.GetTempPath(), $"neo-speed-{Guid.NewGuid():N}.db");
    try
    {
        await using var server = await ServerProcess.StartAsync("samples/Board/Neo.Board.Server", ("Board__Database", database));
        Print("보드게임 (4명씩, 0.1초 생각하고 한 수)", await BoardCheck.RunAsync(server, Option("rooms", 25), TimeSpan.FromMilliseconds(100), seconds * 2), server);
    }
    finally
    {
        foreach (var end in new[] { "", "-wal", "-shm" }) File.Delete(database + end);
    }
}

Console.WriteLine($"\n모두 {total.Elapsed.TotalSeconds:0}초");
return failed ? 1 : 0;

void Print(string title, List<Result> results, ServerProcess server)
{
    Console.WriteLine($"\n## {title}\n\n| 항목 | 초당 | p50 | p99 | 오류 |\n|---|---:|---:|---:|---:|");
    foreach (var r in results) Console.WriteLine($"| {r.Name} | {r.PerSecond:N0} | {r.P50:0.0} ms | {r.P99:0.0} ms | {r.Errors} |");
    Console.WriteLine($"\n서버 CPU {server.CpuSeconds:0}초 · 메모리 {server.MemoryMb:0} MB");
    failed |= results.Any(r => r.Errors > 0 || r.PerSecond == 0);
}
