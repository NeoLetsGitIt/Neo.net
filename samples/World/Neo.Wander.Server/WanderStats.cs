using System.Diagnostics;
using System.Diagnostics.Metrics;
using Neo.World;
using Neo.World.Entry;
using Neo.World.Trade;

namespace Neo.Wander.Server;

/// <summary>
/// 부하 측정용 서버 수치 — 월드 미터(<c>Neo.World</c>)를 프로세스 안에서 듣는다: 틱 처리 시간(존별 최근 값), 송수신 바이트, 밀린 틱.
/// 운영에서는 OpenTelemetry(ARCHITECTURE §6.3)로 같은 미터를 내보낸다 — 이것은 봇 · 부하 측정이 바로 읽는 요약.
/// </summary>
public sealed class WanderStats : IDisposable
{
    private const int Capacity = 200_000;
    private readonly MeterListener _listener = new();
    private readonly object _gate = new();
    private readonly double[] _ticks = new double[Capacity];
    private readonly long[] _at = new long[Capacity];
    private readonly Process _process = Process.GetCurrentProcess();
    private long _count;
    private long _sent;
    private long _received;
    private long _overruns;
    private readonly List<(long At, double Ms)> _settles = [];
    private readonly long[] _tradeClosed = new long[16];
    private long _questsCompleted;
    private TimeSpan _cpuMark;
    private long _cpuMarkAt;

    public void Start()
    {
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == WorldMetrics.MeterName
                && instrument.Name is "neo.world.tick.duration" or "neo.world.sent" or "neo.world.received" or "neo.world.tick.overruns")
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<double>((instrument, value, _, _) =>
        {
            lock (_gate)
            {
                var i = (int)(_count++ % Capacity);
                _ticks[i] = value;
                _at[i] = Stopwatch.GetTimestamp();
            }
        });
        _listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            switch (instrument.Name)
            {
                case "neo.world.sent":
                    Interlocked.Add(ref _sent, value);
                    break;
                case "neo.world.received":
                    Interlocked.Add(ref _received, value);
                    break;
                default:
                    Interlocked.Add(ref _overruns, value);
                    break;
            }
        });
        _listener.Start();
        _process.Refresh();
        _cpuMark = _process.TotalProcessorTime;
        _cpuMarkAt = Stopwatch.GetTimestamp();
    }

    /// <summary>존 서버(<see cref="WorldEntryHost"/>)의 거래 · 퀘스트 이벤트를 듣는다 (M8 — 거래 반영 시간 · 닫힌 사유 · 퀘스트 완료).</summary>
    public void Watch(WorldEntryHost host)
    {
        host.TradeClosed += OnTradeClosed;
        host.QuestCompleted += (_, _) => Interlocked.Increment(ref _questsCompleted);
    }

    private void OnTradeClosed(WorldTradeOutcome outcome)
    {
        Interlocked.Increment(ref _tradeClosed[Math.Min(outcome.Reason, (byte)15)]);
        if (outcome.Reason == TradeCloseReasons.Completed)
        {
            lock (_gate)
            {
                _settles.Add((Stopwatch.GetTimestamp(), outcome.SettleMilliseconds));
            }
        }
    }

    /// <summary>최근 <paramref name="seconds"/> 초의 요약. CPU 는 지난 호출 이후 평균 (코어 하나 = 100%).</summary>
    public WanderStatsDto Snapshot(double seconds, int players)
    {
        var since = Stopwatch.GetTimestamp() - (long)(seconds * Stopwatch.Frequency);
        List<double> window;
        lock (_gate)
        {
            var n = (int)Math.Min(_count, Capacity);
            window = new List<double>(n);
            for (var i = 0; i < n; i++)
            {
                if (_at[i] >= since)
                {
                    window.Add(_ticks[i]);
                }
            }
        }

        window.Sort();
        List<double> settles;
        lock (_gate)
        {
            settles = _settles.Where(s => s.At >= since).Select(s => s.Ms).ToList();
        }

        settles.Sort();
        var closed = new Dictionary<string, long>();
        for (var reason = 1; reason < _tradeClosed.Length; reason++)
        {
            if (Interlocked.Read(ref _tradeClosed[reason]) is > 0 and var count)
            {
                closed[reason.ToString(System.Globalization.CultureInfo.InvariantCulture)] = count;
            }
        }

        _process.Refresh();
        var now = Stopwatch.GetTimestamp();
        var cpu = _process.TotalProcessorTime;
        var elapsed = (now - _cpuMarkAt) / (double)Stopwatch.Frequency;
        var cpuPercent = elapsed > 0 ? (cpu - _cpuMark).TotalSeconds / elapsed * 100 : 0;
        _cpuMark = cpu;
        _cpuMarkAt = now;
        return new WanderStatsDto(
            players,
            window.Count,
            Percentile(window, 0.50),
            Percentile(window, 0.95),
            Percentile(window, 0.99),
            window.Count == 0 ? 0 : window[^1],
            Interlocked.Read(ref _overruns),
            Interlocked.Read(ref _sent),
            Interlocked.Read(ref _received),
            Math.Round(cpuPercent, 1),
            Environment.ProcessorCount,
            _process.WorkingSet64 / (1024 * 1024),
            GC.GetTotalMemory(false) / (1024 * 1024),
            settles.Count,
            Percentile(settles, 0.50),
            Percentile(settles, 0.95),
            Percentile(settles, 0.99),
            settles.Count == 0 ? 0 : Math.Round(settles[^1], 3),
            closed,
            Interlocked.Read(ref _questsCompleted));
    }

    private static double Percentile(List<double> sorted, double p)
        => sorted.Count == 0 ? 0 : Math.Round(sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)], 3);

    public void Dispose() => _listener.Dispose();
}

/// <summary>서버 수치 요약. 거래: 측정 구간에 완료된 거래의 확정 → 원장 반영 시간, 닫힌 사유별 수(시작부터 — 키는 TradeCloseReasons), 퀘스트 완료 수(시작부터).</summary>
public sealed record WanderStatsDto(
    int Players,
    int Ticks,
    double TickP50Ms,
    double TickP95Ms,
    double TickP99Ms,
    double TickMaxMs,
    long TickOverruns,
    long BytesSent,
    long BytesReceived,
    double CpuPercent,
    int Cores,
    long WorkingSetMb,
    long GcHeapMb,
    int TradesSettled = 0,
    double TradeSettleP50Ms = 0,
    double TradeSettleP95Ms = 0,
    double TradeSettleP99Ms = 0,
    double TradeSettleMaxMs = 0,
    IReadOnlyDictionary<string, long>? TradesClosed = null,
    long QuestsCompleted = 0);

public static class WanderStatsEndpoints
{
    public const string Route = "api/wander/stats";

    /// <summary><c>GET api/wander/stats?seconds=30</c> — 인증 없음 (샘플 · 측정용. 운영에서는 내부망 · 관리자 정책으로).</summary>
    public static IEndpointRouteBuilder MapWanderStats(this IEndpointRouteBuilder endpoints)
    {
        // 게이트웨이만인 프로세스(Wander:Role = Gateway)에는 존 서버(WorldEntryHost)가 없다 — 플레이어 0
        endpoints.MapGet(Route, (double? seconds, WanderStats stats, IServiceProvider services)
                => Results.Ok(stats.Snapshot(Math.Clamp(seconds ?? 30, 1, 3600), services.GetService<WorldEntryHost>()?.PlayerCount ?? 0)))
            .WithTags("Wander").WithName("GetWanderStats").AllowAnonymous();
        return endpoints;
    }
}
