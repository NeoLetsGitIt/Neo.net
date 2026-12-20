using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Neo.Client.World;

namespace Neo.World.Bots;

/// <summary>샘플 서버 수치 (api/wander/stats).</summary>
public sealed record ServerStats(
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
    long GcHeapMb);

/// <summary>봇 수치 (여러 스레드에서 센다).</summary>
public sealed class BotStats
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static readonly JsonSerializerOptions JsonIndented = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ConcurrentDictionary<string, int> _errors = new();
    private readonly ConcurrentQueue<string> _samples = new();
    private long _entered;
    private long _moves;
    private long _gold;
    private long _pickups;
    private readonly ConcurrentBag<double> _transferMs = [];
    private readonly ConcurrentBag<double> _recoverMs = [];
    private int _dropped;
    private long _skills;
    private long _hits;
    private long _kills;
    private long _deaths;
    private long _exp;
    private long _items;
    private long _levelUps;
    private long _partyInvites;
    private long _partyChats;
    private long _partyVitals;
    private long _instances;
    private readonly ConcurrentBag<double> _partyFormMs = new();
    private readonly ConcurrentDictionary<string, int> _partyResults = new();
    private readonly ConcurrentDictionary<byte, int> _skillCodes = new();

    /// <summary>서버 간 존 이동 하나가 끝났다 (Transfer → 새 서버 입장).</summary>
    public void Transferred(TimeSpan took) => _transferMs.Add(took.TotalMilliseconds);

    /// <summary>재접속 물결로 끊은 봇이 다시 들어왔다.</summary>
    public void Recovered(TimeSpan took) => _recoverMs.Add(took.TotalMilliseconds);

    public void Dropped(int count) => Interlocked.Add(ref _dropped, count);

    public void Entered() => Interlocked.Increment(ref _entered);

    /// <summary>스킬 결과 하나 (코드별로 센다).</summary>
    public void Skill(byte code)
    {
        Interlocked.Increment(ref _skills);
        _skillCodes.AddOrUpdate(code, 1, (_, n) => n + 1);
    }

    public void Hit(bool killed)
    {
        Interlocked.Increment(ref _hits);
        if (killed) Interlocked.Increment(ref _kills);
    }

    public void Died() => Interlocked.Increment(ref _deaths);

    public void Exp(uint gained, bool leveled)
    {
        Interlocked.Add(ref _exp, gained);
        if (leveled) Interlocked.Increment(ref _levelUps);
    }

    public void Loot(int items) => Interlocked.Add(ref _items, items);

    public void Moved() => Interlocked.Increment(ref _moves);

    public void PartyInvite() => Interlocked.Increment(ref _partyInvites);

    public void PartyFormed(TimeSpan took) => _partyFormMs.Add(took.TotalMilliseconds);

    public void PartyResult(byte action, byte code) => _partyResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);

    public void PartyVitals() => Interlocked.Increment(ref _partyVitals);

    public void PartyChat() => Interlocked.Increment(ref _partyChats);

    public void InstanceEntered() => Interlocked.Increment(ref _instances);

    public void Gold(uint amount)
    {
        Interlocked.Increment(ref _pickups);
        Interlocked.Add(ref _gold, amount);
    }

    public void Error(string kind, string detail)
    {
        // 종류마다 앞의 몇 개만 남긴다
        if (_errors.AddOrUpdate(kind, 1, (_, n) => n + 1) <= 3)
        {
            _samples.Enqueue($"{kind}: {detail}");
        }
    }

    public Counters Snapshot() => new(Interlocked.Read(ref _entered), Interlocked.Read(ref _moves), Interlocked.Read(ref _pickups), Interlocked.Read(ref _gold), _errors.Values.Sum(),
        Interlocked.Read(ref _skills), Interlocked.Read(ref _kills), Interlocked.Read(ref _deaths));

    public readonly record struct Counters(long Entered, long Moves, long Pickups, long Gold, int Errors, long Skills = 0, long Kills = 0, long Deaths = 0);

    /// <summary>5초마다 한 줄.</summary>
    public static string Line(TimeSpan at, IReadOnlyList<Bot> bots, Counters now, Counters last, double seconds)
    {
        var live = bots.Select(b => b.Connection).OfType<WorldConnection>().ToList();
        var entered = live.Count(c => c.State == WorldConnectionState.Entered);
        var rtt = live.Where(c => c.RoundTripMilliseconds >= 0).Select(c => c.RoundTripMilliseconds).DefaultIfEmpty(0).Average();
        return $"[{at:mm\\:ss}] 입장 {entered}/{bots.Count} · 이동 {(now.Moves - last.Moves) / seconds:0}/s · 골드 {now.Pickups} · 스킬 {(now.Skills - last.Skills) / seconds:0}/s · 처치 {now.Kills} · 죽음 {now.Deaths} · 존 이동 {live.Sum(c => c.Transfers)} · 재접속 {live.Sum(c => c.Reconnects)} · 오류 {now.Errors} · RTT {rtt:0.0}ms";
    }

    /// <summary>끝 보고 (사람이 읽는 표 + JSON).</summary>
    public (string Text, object Json, bool Failed) Report(BotOptions options, IReadOnlyList<Bot> bots, Counters counters, double seconds, IReadOnlyList<(Uri Url, ServerStats Stats)> servers)
    {
        var live = bots.Select(b => b.Connection).OfType<WorldConnection>().ToList();
        var entered = live.Count(c => c.State == WorldConnectionState.Entered);
        var rtts = live.Where(c => c.RoundTripMilliseconds >= 0).Select(c => c.RoundTripMilliseconds).OrderBy(x => x).ToList();
        var received = live.Sum(c => c.BytesReceived);
        var sent = live.Sum(c => c.BytesSent);
        var sessions = Math.Max(1, live.Count);
        var elapsed = seconds + options.Ramp.TotalSeconds / 2; // 평균 접속 시간 어림 (올리는 동안 절반)
        var corrections = live.Sum(c => c.Movement.Corrections);
        var samples = _samples.ToList();
        var transferMs = _transferMs.OrderBy(x => x).ToList();
        var recoverMs = _recoverMs.OrderBy(x => x).ToList();
        var transfersStarted = live.Sum(c => c.Transfers);
        var notRecovered = bots.Count(b => b.AwaitingRecovery);

        var text = new StringBuilder();
        text.AppendLine("── 결과 ──────────────────────────────");
        text.AppendLine($"봇            {bots.Count} (입장 {entered}, {(options.WebSocket ? "WebSocket" : "TCP")}, {options.Rate}Hz)");
        text.AppendLine($"이동 입력     {counters.Moves:N0} (보정 {corrections:N0} = {(counters.Moves == 0 ? 0 : corrections * 100.0 / counters.Moves):0.00}%)");
        text.AppendLine($"골드 줍기     {counters.Pickups:N0}번 · {counters.Gold:N0} 골드");
        if (Interlocked.Read(ref _skills) > 0)
        {
            text.AppendLine($"전투          스킬 {_skills:N0} ({string.Join(", ", _skillCodes.OrderBy(c => c.Key).Select(c => $"코드 {c.Key} {c.Value}"))}) · 맞힘 {_hits:N0} · 처치 {_kills:N0} · 죽음 {_deaths:N0}");
            text.AppendLine($"보상          경험치 {_exp:N0} · 레벨 업 {_levelUps:N0} · 드롭 아이템 {_items:N0}");
        }

        if (options.PartyFraction > 0)
        {
            var formed = _partyFormMs.OrderBy(x => x).ToList();
            var parties = (int)(options.Bots * options.PartyFraction) / options.PartySize;
            text.AppendLine($"파티          {parties}개 × {options.PartySize}명 · 다 모임 {formed.Count} (p50 {Pct(formed, 0.5):0}ms · p99 {Pct(formed, 0.99):0}ms) · 초대 {_partyInvites:N0} · 결과 {string.Join(", ", _partyResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
            text.AppendLine($"파티 수신      채팅 {_partyChats:N0} · 위치/HP {_partyVitals:N0} · 던전(인스턴스) 입장 {_instances:N0}");
        }

        text.AppendLine($"존 이동       {transfersStarted} (새 서버 입장 {transferMs.Count} · p50 {Pct(transferMs, 0.5):0}ms · p99 {Pct(transferMs, 0.99):0}ms) · 재접속 {live.Sum(c => c.Reconnects)}");
        if (_dropped > 0)
        {
            text.AppendLine($"재접속 물결    끊음 {_dropped} · 돌아옴 {recoverMs.Count} (p50 {Pct(recoverMs, 0.5):0}ms · p99 {Pct(recoverMs, 0.99):0}ms · 최대 {recoverMs.DefaultIfEmpty(0).Max():0}ms) · 못 돌아옴 {notRecovered}");
        }

        text.AppendLine($"RTT           p50 {Pct(rtts, 0.5):0.0}ms · p99 {Pct(rtts, 0.99):0.0}ms");
        text.AppendLine($"세션당 받음    {received / (double)sessions / elapsed / 1024:0.00} KB/s · 보냄 {sent / (double)sessions / elapsed / 1024:0.00} KB/s");
        text.AppendLine($"오류          {counters.Errors} ({string.Join(", ", _errors.Select(e => $"{e.Key} {e.Value}"))})");
        foreach (var sample in samples)
        {
            text.AppendLine("  " + sample);
        }

        foreach (var (url, server) in servers)
        {
            text.AppendLine($"── 서버 {url}");
            text.AppendLine($"서버 틱        p50 {server.TickP50Ms:0.000}ms · p95 {server.TickP95Ms:0.000}ms · p99 {server.TickP99Ms:0.000}ms · 최대 {server.TickMaxMs:0.0}ms ({server.Ticks:N0}틱, 밀림 {server.TickOverruns})");
            text.AppendLine($"서버 CPU      {server.CpuPercent:0}% (코어 {server.Cores}개 — 100% = 코어 하나) · 메모리 {server.WorkingSetMb}MB (GC 힙 {server.GcHeapMb}MB)");
            text.AppendLine($"서버 송신      {server.BytesSent / (double)sessions / elapsed / 1024:0.00} KB/s/세션 (전체 {server.BytesSent / 1024.0 / 1024:0.0}MB)");
        }

        var failed = entered < bots.Count * 0.95;
        var json = new
        {
            options.Bots,
            options.Rate,
            DurationSeconds = seconds,
            Transport = options.WebSocket ? "websocket" : "tcp",
            Entered = entered,
            counters.Moves,
            Corrections = corrections,
            counters.Pickups,
            counters.Gold,
            Transfers = live.Sum(c => c.Transfers),
            Reconnects = live.Sum(c => c.Reconnects),
            RttP50Ms = Pct(rtts, 0.5),
            RttP99Ms = Pct(rtts, 0.99),
            ReceivedKBpsPerSession = received / (double)sessions / elapsed / 1024,
            SentKBpsPerSession = sent / (double)sessions / elapsed / 1024,
            counters.Errors,
            ErrorSamples = samples,
            Skills = Interlocked.Read(ref _skills),
            SkillCodes = _skillCodes.ToDictionary(c => c.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.Value),
            Hits = Interlocked.Read(ref _hits),
            Kills = Interlocked.Read(ref _kills),
            Deaths = Interlocked.Read(ref _deaths),
            Exp = Interlocked.Read(ref _exp),
            LevelUps = Interlocked.Read(ref _levelUps),
            LootItems = Interlocked.Read(ref _items),
            TransfersCompleted = transferMs.Count,
            TransferP50Ms = Pct(transferMs, 0.5),
            TransferP99Ms = Pct(transferMs, 0.99),
            Dropped = _dropped,
            Recovered = recoverMs.Count,
            RecoverP50Ms = Pct(recoverMs, 0.5),
            RecoverP99Ms = Pct(recoverMs, 0.99),
            RecoverMaxMs = recoverMs.DefaultIfEmpty(0).Max(),
            NotRecovered = notRecovered,
            Parties = options.PartyFraction > 0 ? (int)(options.Bots * options.PartyFraction) / options.PartySize : 0,
            PartiesFormed = _partyFormMs.Count,
            PartyFormP50Ms = Pct(_partyFormMs.OrderBy(x => x).ToList(), 0.5),
            PartyFormP99Ms = Pct(_partyFormMs.OrderBy(x => x).ToList(), 0.99),
            PartyInvites = Interlocked.Read(ref _partyInvites),
            PartyResults = _partyResults.ToDictionary(r => r.Key, r => r.Value),
            PartyChats = Interlocked.Read(ref _partyChats),
            PartyVitals = Interlocked.Read(ref _partyVitals),
            InstanceEntries = Interlocked.Read(ref _instances),
            Servers = servers.Select(s => new { Url = s.Url.ToString(), s.Stats }).ToList(),
        };
        return (text.ToString(), json, failed);
    }

    private static double Pct(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}
