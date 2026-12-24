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
    long GcHeapMb,
    int TradesSettled = 0,
    double TradeSettleP50Ms = 0,
    double TradeSettleP95Ms = 0,
    double TradeSettleP99Ms = 0,
    double TradeSettleMaxMs = 0,
    Dictionary<string, long>? TradesClosed = null,
    long QuestsCompleted = 0,
    Dictionary<string, long>? GuildActions = null,
    int GuildBankMoves = 0,
    double GuildBankP50Ms = 0,
    double GuildBankP99Ms = 0,
    double GuildBankMaxMs = 0,
    int StorageMoves = 0,
    double StorageP50Ms = 0,
    double StorageP99Ms = 0,
    double StorageMaxMs = 0,
    Dictionary<string, long>? MailResults = null,
    int MailMoves = 0,
    double MailP50Ms = 0,
    double MailP99Ms = 0,
    double MailMaxMs = 0,
    Dictionary<string, long>? AuctionResults = null,
    int AuctionMoves = 0,
    double AuctionP50Ms = 0,
    double AuctionP99Ms = 0,
    double AuctionMaxMs = 0,
    long AuctionsSettled = 0,
    long AuctionGold = 0);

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
    private readonly ConcurrentBag<double> _crossingMs = [];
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
    private long _tradeRequests;
    private readonly ConcurrentDictionary<string, int> _tradeResults = new();
    private readonly ConcurrentDictionary<byte, int> _tradeClosed = new();
    private readonly ConcurrentBag<double> _tradeOpenMs = [];
    private readonly ConcurrentBag<double> _tradeSettleMs = [];
    private long _questAccepting;
    private readonly ConcurrentDictionary<string, int> _questResults = new();
    private readonly ConcurrentDictionary<ushort, int> _questsCompleted = new();
    private readonly ConcurrentBag<double> _turnInMs = [];
    private long _guildCreating;
    private long _guildInvites;
    private long _guildChats;
    private long _guildPresence;
    private readonly ConcurrentBag<double> _guildFormMs = [];
    private readonly ConcurrentDictionary<string, int> _guildResults = new();
    private readonly ConcurrentBag<double> _guildBankMs = [];
    private long _guildDeposits;
    private long _guildWithdraws;
    private long _storageMoves;
    private readonly ConcurrentDictionary<string, int> _storageResults = new();
    private readonly ConcurrentBag<double> _storageMs = [];
    private readonly ConcurrentBag<double> _storageOpenMs = [];

    private readonly ConcurrentDictionary<string, int> _mailResults = new();
    private readonly ConcurrentBag<double> _mailMs = [];
    private readonly ConcurrentDictionary<string, int> _auctionResults = new();
    private readonly ConcurrentBag<double> _auctionMs = [];
    private readonly ConcurrentBag<double> _auctionSearchMs = [];
    private int _marketTimeouts;

    /// <summary>우편 결과 — 동작:코드. <paramref name="took"/> = 보낸 뒤 성공 결과까지 (봇에서 본 시간).</summary>
    public void MailResult(byte action, byte code, TimeSpan? took)
    {
        _mailResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);
        if (took is { } t) _mailMs.Add(t.TotalMilliseconds);
    }

    /// <summary>경매 결과 — 동작:코드 (찾기는 <see cref="AuctionSearched"/>).</summary>
    public void AuctionResult(byte action, byte code, TimeSpan? took)
    {
        _auctionResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);
        if (took is { } t) _auctionMs.Add(t.TotalMilliseconds);
    }

    public void AuctionSearched(TimeSpan took) => _auctionSearchMs.Add(took.TotalMilliseconds);

    /// <summary>우편 · 경매 요청에 20초 동안 답이 없었다.</summary>
    public void MarketTimeout() => Interlocked.Increment(ref _marketTimeouts);

    public void GuildCreating() => Interlocked.Increment(ref _guildCreating);

    public void GuildInvite() => Interlocked.Increment(ref _guildInvites);

    public void GuildChat() => Interlocked.Increment(ref _guildChats);

    public void GuildPresence() => Interlocked.Increment(ref _guildPresence);

    /// <summary>길드장이 처음 초대한 뒤 길드원이 다 모였다.</summary>
    public void GuildFormed(TimeSpan took) => _guildFormMs.Add(took.TotalMilliseconds);

    /// <summary>길드 결과 — 동작:코드 (성공 0 도 센다: 만들기 · 초대 · 답이 몇 번 되었는지).</summary>
    public void GuildResult(byte action, byte code) => _guildResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);

    /// <summary>내가 보낸 금고 넣기 · 꺼내기의 GuildBank 알림이 왔다 (봇에서 본 원장 반영 시간).</summary>
    public void GuildBank(int delta, TimeSpan took)
    {
        Interlocked.Increment(ref delta > 0 ? ref _guildDeposits : ref _guildWithdraws);
        _guildBankMs.Add(took.TotalMilliseconds);
    }

    public void StorageMove() => Interlocked.Increment(ref _storageMoves);

    public void StorageOpened(TimeSpan took) => _storageOpenMs.Add(took.TotalMilliseconds);

    /// <summary>창고 결과 — 동작:코드. <paramref name="took"/> = 넣기 · 꺼내기를 보낸 뒤 성공 결과까지.</summary>
    public void StorageResult(byte action, byte code, TimeSpan? took)
    {
        _storageResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);
        if (took is { } t) _storageMs.Add(t.TotalMilliseconds);
    }

    public void TradeRequested() => Interlocked.Increment(ref _tradeRequests);

    /// <summary>거래 결과 — 성공(0)이 아닌 것만 센다 (신청 거절 TooFar 등).</summary>
    public void TradeResult(byte action, byte code)
    {
        if (code != 0) _tradeResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);
    }

    /// <summary>거래가 닫혔다 (신청한 쪽만 센다). <paramref name="open"/> = 창이 열린 뒤 닫히기까지, <paramref name="settle"/> = 확정을 보낸 뒤 닫히기까지 (봇에서 본 반영 시간).</summary>
    public void TradeClosed(byte reason, TimeSpan? open, TimeSpan? settle)
    {
        _tradeClosed.AddOrUpdate(reason, 1, (_, n) => n + 1);
        if (reason == WorldTradeCloseReasons.Completed)
        {
            if (open is { } o) _tradeOpenMs.Add(o.TotalMilliseconds);
            if (settle is { } s) _tradeSettleMs.Add(s.TotalMilliseconds);
        }
    }

    public void QuestAccepting() => Interlocked.Increment(ref _questAccepting);

    public void QuestResult(byte action, byte code)
    {
        if (code != WorldQuestResultCodes.Ok) _questResults.AddOrUpdate($"{action}:{code}", 1, (_, n) => n + 1);
    }

    public void QuestCompleted(ushort questId, TimeSpan? turnIn)
    {
        _questsCompleted.AddOrUpdate(questId, 1, (_, n) => n + 1);
        if (turnIn is { } t) _turnInMs.Add(t.TotalMilliseconds);
    }

    /// <summary>심리스 경계를 넘은 앞뒤 이동 확인의 간격 (평소에는 틱 간격).</summary>
    public void Crossed(TimeSpan gap) => _crossingMs.Add(gap.TotalMilliseconds);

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

    // 이동 확인 시간 — 1ms 칸 (마지막 칸 = 그 이상). 수십만 건이라 값을 쌓지 않고 센다
    private readonly long[] _ackMs = new long[2001];

    /// <summary>이동 입력을 보낸 뒤 서버의 확인까지.</summary>
    public void MoveAcked(TimeSpan took) => Interlocked.Increment(ref _ackMs[Math.Min(_ackMs.Length - 1, (int)took.TotalMilliseconds)]);

    private int AckPercentile(double p)
    {
        var target = _ackMs.Sum() * p;
        long seen = 0;
        for (var i = 0; i < _ackMs.Length; i++)
        {
            seen += _ackMs[i];
            if (seen > 0 && seen >= target)
            {
                return i;
            }
        }

        return 0;
    }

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
        return $"[{at:mm\\:ss}] 입장 {entered}/{bots.Count} · 이동 {(now.Moves - last.Moves) / seconds:0}/s · 골드 {now.Pickups} · 스킬 {(now.Skills - last.Skills) / seconds:0}/s · 처치 {now.Kills} · 죽음 {now.Deaths} · 경계 넘기 {live.Sum(c => c.Crossings)} · 존 이동 {live.Sum(c => c.Transfers)} · 재접속 {live.Sum(c => c.Reconnects)} · 오류 {now.Errors} · RTT {rtt:0.0}ms";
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
        var crossingMs = _crossingMs.OrderBy(x => x).ToList();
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

        if (options.TradeFraction > 0)
        {
            var open = _tradeOpenMs.OrderBy(x => x).ToList();
            var settle = _tradeSettleMs.OrderBy(x => x).ToList();
            text.AppendLine($"거래          짝 {(int)(options.Bots * options.TradeFraction) / 2} · 신청 {_tradeRequests:N0} · 닫힘 {string.Join(", ", _tradeClosed.OrderBy(c => c.Key).Select(c => $"사유 {c.Key} {c.Value}"))}");
            text.AppendLine($"거래 시간      창 열림→완료 p50 {Pct(open, 0.5):0}ms · p99 {Pct(open, 0.99):0}ms · 확정→반영(봇) p50 {Pct(settle, 0.5):0}ms · p99 {Pct(settle, 0.99):0}ms · 최대 {settle.DefaultIfEmpty(0).Max():0}ms");
            text.AppendLine($"거래 거절      {string.Join(", ", _tradeResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
        }

        if (options.QuestFraction > 0)
        {
            var turnIn = _turnInMs.OrderBy(x => x).ToList();
            text.AppendLine($"퀘스트        봇 {(int)(options.Bots * options.QuestFraction)} · 받기 시도 {_questAccepting:N0} · 완료 {string.Join(", ", _questsCompleted.OrderBy(q => q.Key).Select(q => $"#{q.Key} {q.Value}"))} · 반납→완료 p50 {Pct(turnIn, 0.5):0}ms · p99 {Pct(turnIn, 0.99):0}ms");
            text.AppendLine($"퀘스트 거절    {string.Join(", ", _questResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
        }

        if (options.GuildFraction > 0)
        {
            var formed = _guildFormMs.OrderBy(x => x).ToList();
            var bank = _guildBankMs.OrderBy(x => x).ToList();
            var guilds = (int)(options.Bots * options.GuildFraction) / options.GuildSize;
            text.AppendLine($"길드          {guilds}개 × {options.GuildSize}명 · 만들기 시도 {_guildCreating:N0} · 다 모임 {formed.Count} (p50 {Pct(formed, 0.5):0}ms · p99 {Pct(formed, 0.99):0}ms) · 초대 {_guildInvites:N0}");
            text.AppendLine($"길드 결과      {string.Join(", ", _guildResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
            text.AppendLine($"길드 수신      채팅 {_guildChats:N0} · 접속 상태 {_guildPresence:N0} · 금고 넣기 {_guildDeposits:N0} · 꺼내기 {_guildWithdraws:N0} (보냄→알림 p50 {Pct(bank, 0.5):0}ms · p99 {Pct(bank, 0.99):0}ms · 최대 {bank.DefaultIfEmpty(0).Max():0}ms)");
        }

        if (options.StorageFraction > 0)
        {
            var moves = _storageMs.OrderBy(x => x).ToList();
            var opens = _storageOpenMs.OrderBy(x => x).ToList();
            text.AppendLine($"계정 창고      봇 {(int)(options.Bots * options.StorageFraction)} · 열기 {opens.Count:N0} (p50 {Pct(opens, 0.5):0}ms · p99 {Pct(opens, 0.99):0}ms) · 넣기/꺼내기 {_storageMoves:N0} · 성공 {moves.Count:N0} (p50 {Pct(moves, 0.5):0}ms · p99 {Pct(moves, 0.99):0}ms · 최대 {moves.DefaultIfEmpty(0).Max():0}ms)");
            text.AppendLine($"창고 결과      {string.Join(", ", _storageResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
        }

        if (options.MailFraction > 0 || options.AuctionFraction > 0)
        {
            var mail = _mailMs.OrderBy(x => x).ToList();
            var auction = _auctionMs.OrderBy(x => x).ToList();
            var search = _auctionSearchMs.OrderBy(x => x).ToList();
            text.AppendLine($"우편          봇 {(int)(options.Bots * options.MailFraction)} · 성공 {mail.Count:N0} (p50 {Pct(mail, 0.5):0}ms · p99 {Pct(mail, 0.99):0}ms · 최대 {mail.DefaultIfEmpty(0).Max():0}ms) · 결과 {string.Join(", ", _mailResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
            text.AppendLine($"경매          봇 {(int)(options.Bots * options.AuctionFraction)} · 성공 {auction.Count:N0} (p50 {Pct(auction, 0.5):0}ms · p99 {Pct(auction, 0.99):0}ms · 최대 {auction.DefaultIfEmpty(0).Max():0}ms) · 찾기 {search.Count:N0} (p50 {Pct(search, 0.5):0}ms · p99 {Pct(search, 0.99):0}ms) · 결과 {string.Join(", ", _auctionResults.OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))} · 답 없음 {_marketTimeouts}");
        }

        text.AppendLine($"경계 넘기     {live.Sum(c => c.Crossings)} (앞뒤 이동 확인 간격 p50 {Pct(crossingMs, 0.5):0}ms · p99 {Pct(crossingMs, 0.99):0}ms · 최대 {(crossingMs.Count == 0 ? 0 : crossingMs[^1]):0}ms)");
        text.AppendLine($"존 이동       {transfersStarted} (새 서버 입장 {transferMs.Count} · p50 {Pct(transferMs, 0.5):0}ms · p99 {Pct(transferMs, 0.99):0}ms) · 재접속 {live.Sum(c => c.Reconnects)}");
        if (_dropped > 0)
        {
            text.AppendLine($"재접속 물결    끊음 {_dropped} · 돌아옴 {recoverMs.Count} (p50 {Pct(recoverMs, 0.5):0}ms · p99 {Pct(recoverMs, 0.99):0}ms · 최대 {recoverMs.DefaultIfEmpty(0).Max():0}ms) · 못 돌아옴 {notRecovered}");
        }

        text.AppendLine($"이동 확인     p50 {AckPercentile(0.5)}ms · p95 {AckPercentile(0.95)}ms · p99 {AckPercentile(0.99)}ms ({_ackMs.Sum():N0}건)");
        text.AppendLine($"UDP           쓰는 중 {live.Count(c => c.IsUdpActive)} / {live.Count} · 보냄 {live.Sum(c => c.UdpDatagramsSent):N0} · 받음 {live.Sum(c => c.UdpDatagramsReceived):N0} 데이터그램");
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
            if (server.TradesSettled > 0 || server.QuestsCompleted > 0)
            {
                text.AppendLine($"서버 거래 반영  {server.TradesSettled:N0}건 (측정 구간) · p50 {server.TradeSettleP50Ms:0.0}ms · p95 {server.TradeSettleP95Ms:0.0}ms · p99 {server.TradeSettleP99Ms:0.0}ms · 최대 {server.TradeSettleMaxMs:0.0}ms · 닫힘 {string.Join(", ", (server.TradesClosed ?? []).Select(c => $"사유 {c.Key} {c.Value}"))} · 퀘스트 완료 {server.QuestsCompleted:N0}");
            }

            if (server.GuildActions is { Count: > 0 } || server.GuildBankMoves > 0 || server.StorageMoves > 0)
            {
                text.AppendLine($"서버 길드 · 창고 쓰기 {string.Join(", ", (server.GuildActions ?? []).Select(a => $"동작 {a.Key} {a.Value}"))} · 금고 {server.GuildBankMoves:N0}건 p50 {server.GuildBankP50Ms:0.0}ms · p99 {server.GuildBankP99Ms:0.0}ms · 최대 {server.GuildBankMaxMs:0.0}ms · 창고 {server.StorageMoves:N0}건 p50 {server.StorageP50Ms:0.0}ms · p99 {server.StorageP99Ms:0.0}ms · 최대 {server.StorageMaxMs:0.0}ms");
            }

            if (server.MailResults is { Count: > 0 } || server.AuctionResults is { Count: > 0 } || server.AuctionsSettled > 0)
            {
                text.AppendLine($"서버 우편      {server.MailMoves:N0}건 p50 {server.MailP50Ms:0.0}ms · p99 {server.MailP99Ms:0.0}ms · 최대 {server.MailMaxMs:0.0}ms · 결과 {string.Join(", ", (server.MailResults ?? []).OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
                text.AppendLine($"서버 경매      {server.AuctionMoves:N0}건 p50 {server.AuctionP50Ms:0.0}ms · p99 {server.AuctionP99Ms:0.0}ms · 최대 {server.AuctionMaxMs:0.0}ms · 정산 {server.AuctionsSettled:N0}건 {server.AuctionGold:N0} 골드 · 결과 {string.Join(", ", (server.AuctionResults ?? []).OrderBy(r => r.Key).Select(r => $"{r.Key} {r.Value}"))}");
            }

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
            MoveAckP50Ms = AckPercentile(0.5),
            MoveAckP95Ms = AckPercentile(0.95),
            MoveAckP99Ms = AckPercentile(0.99),
            UdpActive = live.Count(c => c.IsUdpActive),
            UdpSent = live.Sum(c => c.UdpDatagramsSent),
            UdpReceived = live.Sum(c => c.UdpDatagramsReceived),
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
            Crossings = live.Sum(c => c.Crossings),
            CrossingGapP50Ms = Pct(crossingMs, 0.5),
            CrossingGapP99Ms = Pct(crossingMs, 0.99),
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
            TradePairs = (int)(options.Bots * options.TradeFraction) / 2,
            TradeRequests = Interlocked.Read(ref _tradeRequests),
            TradesClosed = _tradeClosed.ToDictionary(c => c.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), c => c.Value),
            TradeResults = _tradeResults.ToDictionary(r => r.Key, r => r.Value),
            TradeOpenP50Ms = Pct(_tradeOpenMs.OrderBy(x => x).ToList(), 0.5),
            TradeOpenP99Ms = Pct(_tradeOpenMs.OrderBy(x => x).ToList(), 0.99),
            TradeSettleP50Ms = Pct(_tradeSettleMs.OrderBy(x => x).ToList(), 0.5),
            TradeSettleP99Ms = Pct(_tradeSettleMs.OrderBy(x => x).ToList(), 0.99),
            TradeSettleMaxMs = _tradeSettleMs.DefaultIfEmpty(0).Max(),
            Questers = (int)(options.Bots * options.QuestFraction),
            QuestAccepting = Interlocked.Read(ref _questAccepting),
            QuestsCompleted = _questsCompleted.ToDictionary(q => q.Key.ToString(System.Globalization.CultureInfo.InvariantCulture), q => q.Value),
            QuestResults = _questResults.ToDictionary(r => r.Key, r => r.Value),
            TurnInP50Ms = Pct(_turnInMs.OrderBy(x => x).ToList(), 0.5),
            TurnInP99Ms = Pct(_turnInMs.OrderBy(x => x).ToList(), 0.99),
            Guilds = options.GuildFraction > 0 ? (int)(options.Bots * options.GuildFraction) / options.GuildSize : 0,
            GuildCreating = Interlocked.Read(ref _guildCreating),
            GuildsFormed = _guildFormMs.Count,
            GuildFormP50Ms = Pct(_guildFormMs.OrderBy(x => x).ToList(), 0.5),
            GuildFormP99Ms = Pct(_guildFormMs.OrderBy(x => x).ToList(), 0.99),
            GuildInvites = Interlocked.Read(ref _guildInvites),
            GuildResults = _guildResults.ToDictionary(r => r.Key, r => r.Value),
            GuildChats = Interlocked.Read(ref _guildChats),
            GuildPresence = Interlocked.Read(ref _guildPresence),
            GuildDeposits = Interlocked.Read(ref _guildDeposits),
            GuildWithdraws = Interlocked.Read(ref _guildWithdraws),
            GuildBankP50Ms = Pct(_guildBankMs.OrderBy(x => x).ToList(), 0.5),
            GuildBankP99Ms = Pct(_guildBankMs.OrderBy(x => x).ToList(), 0.99),
            Storers = (int)(options.Bots * options.StorageFraction),
            StorageOpens = _storageOpenMs.Count,
            StorageMoves = Interlocked.Read(ref _storageMoves),
            StorageResults = _storageResults.ToDictionary(r => r.Key, r => r.Value),
            StorageP50Ms = Pct(_storageMs.OrderBy(x => x).ToList(), 0.5),
            StorageP99Ms = Pct(_storageMs.OrderBy(x => x).ToList(), 0.99),
            Mailers = (int)(options.Bots * options.MailFraction),
            MailResults = _mailResults.ToDictionary(r => r.Key, r => r.Value),
            MailP50Ms = Pct(_mailMs.OrderBy(x => x).ToList(), 0.5),
            MailP99Ms = Pct(_mailMs.OrderBy(x => x).ToList(), 0.99),
            Auctioneers = (int)(options.Bots * options.AuctionFraction),
            AuctionResults = _auctionResults.ToDictionary(r => r.Key, r => r.Value),
            AuctionP50Ms = Pct(_auctionMs.OrderBy(x => x).ToList(), 0.5),
            AuctionP99Ms = Pct(_auctionMs.OrderBy(x => x).ToList(), 0.99),
            AuctionSearches = _auctionSearchMs.Count,
            AuctionSearchP50Ms = Pct(_auctionSearchMs.OrderBy(x => x).ToList(), 0.5),
            AuctionSearchP99Ms = Pct(_auctionSearchMs.OrderBy(x => x).ToList(), 0.99),
            MarketTimeouts = _marketTimeouts,
            Servers = servers.Select(s => new { Url = s.Url.ToString(), s.Stats }).ToList(),
        };
        return (text.ToString(), json, failed);
    }

    private static double Pct(List<double> sorted, double p) => sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(p * sorted.Count) - 1)];
}
