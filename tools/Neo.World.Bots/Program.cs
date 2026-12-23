using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Neo.Client;
using Neo.Client.World;
using Neo.World.Bots;

// neo-world-bots — 월드 봇 · 부하 도구.
//   dotnet run -c Release --project tools/Neo.World.Bots -- --server http://localhost:5090 --bots 1000 --duration 120 --ramp 30
Neo.Samples.ProcessSpeed.UseAllCores();   // 백그라운드 · 최소화된 창으로 띄워도 저전력 코어에만 몰리지 않게 (Windows)
var options = BotOptions.Parse(args);
if (options is null)
{
    Console.WriteLine(BotOptions.Usage);
    return 2;
}

Console.WriteLine($"봇 {options.Bots}개 → {options.Server} ({(options.WebSocket ? "WebSocket" : "TCP")}, {options.Rate}Hz, {options.Duration.TotalSeconds:0}초, 올리기 {options.Ramp.TotalSeconds:0}초)");
var run = Guid.NewGuid().ToString("N")[..5];
var stats = new BotStats();
using var stop = new CancellationTokenSource(options.Ramp + options.Duration);
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

var bots = new List<Bot>();
var clock = Stopwatch.StartNew();

// 1) 올리기: 봇을 고르게 나눠 들여보낸다 (로그인 · 캐릭터 · 입장)
var starting = new List<Task>();
for (var i = 0; i < options.Bots && !stop.IsCancellationRequested; i++)
{
    var bot = new Bot(i, run, options, stats);
    bots.Add(bot);
    starting.Add(bot.StartAsync(stop.Token));
    var due = TimeSpan.FromTicks(options.Ramp.Ticks * (i + 1) / options.Bots);
    var wait = due - clock.Elapsed;
    if (wait > TimeSpan.Zero)
    {
        try
        {
            await Task.Delay(wait, stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
    }
}

// 2) 틱: 모든 봇을 한 타이머로 (봇마다 타이머를 두지 않는다)
var reporter = Task.Run(async () =>
{
    var last = stats.Snapshot();
    while (!stop.IsCancellationRequested)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), stop.Token);
        }
        catch (OperationCanceledException)
        {
            break;
        }

        var now = stats.Snapshot();
        Console.WriteLine(BotStats.Line(clock.Elapsed, bots, now, last, 5));
        last = now;
    }
});

var dropDue = options.DropAt is { } dropAt ? options.Ramp + dropAt : (TimeSpan?)null;
using (var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / options.Rate)))
{
    try
    {
        while (await timer.WaitForNextTickAsync(stop.Token))
        {
            if (dropDue is { } due && clock.Elapsed >= due)
            {
                // 재접속 물결: 들어와 있는 봇 일부를 한꺼번에 끊는다
                dropDue = null;
                var random = new Random(42);
                var dropped = bots.Where(_ => random.NextDouble() < options.DropFraction).Count(b => b.Drop());
                stats.Dropped(dropped);
                Console.WriteLine($"[{clock.Elapsed:mm\\:ss}] 재접속 물결: {dropped}개 끊음");
            }

            foreach (var bot in bots)
            {
                bot.Tick();
            }
        }
    }
    catch (OperationCanceledException)
    {
    }
}

await reporter;
var measured = options.Duration.TotalSeconds;
var final = stats.Snapshot();

// 3) 서버 수치 (샘플 서버 api/wander/stats — 올린 뒤 측정 구간, 프로세스마다)
var servers = new List<(Uri, ServerStats)>();
foreach (var url in options.Stats.Count > 0 ? options.Stats : [options.Server])
{
    try
    {
        using var http = new HttpClient { BaseAddress = url, Timeout = TimeSpan.FromSeconds(10) };
        if (await http.GetFromJsonAsync<ServerStats>($"api/wander/stats?seconds={measured.ToString(CultureInfo.InvariantCulture)}", BotStats.Json) is { } s)
        {
            servers.Add((url, s));
        }
    }
    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
    {
        Console.WriteLine($"서버 수치를 읽지 못했습니다 ({url}: {ex.Message}) — 샘플 서버(api/wander/stats)가 아니면 건너뛴다.");
    }
}

var report = stats.Report(options, bots, final, measured, servers);
Console.WriteLine();
Console.WriteLine(report.Text);
if (options.Output is { } output)
{
    await File.WriteAllTextAsync(output, JsonSerializer.Serialize(report.Json, BotStats.JsonIndented));
    Console.WriteLine($"결과: {output}");
}

await Task.WhenAll(bots.Select(b => b.StopAsync()));
await Task.WhenAll(starting).WaitAsync(TimeSpan.FromSeconds(10)).ContinueWith(_ => { });
return report.Failed ? 1 : 0;
