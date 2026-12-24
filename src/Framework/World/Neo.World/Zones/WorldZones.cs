using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 틱 워커 (§8.1): 전용 스레드 하나가 존 여러 개를 고정 간격으로 돌린다.
/// 다음 틱 시각을 "지난 예정 시각 + 간격"으로 잡아 오차가 쌓이지 않게 하고(드리프트 보정),
/// 남은 시간이 길면 잠들고 짧으면 양보 · 스핀으로 기다린다. 한 간격 이상 밀리면 따라잡지 않고 초과로 센다.
/// </summary>
internal sealed class TickWorker
{
    private readonly ConcurrentQueue<Zone> _incoming = new();
    private readonly ConcurrentQueue<Zone> _removing = new();
    private readonly List<Scheduled> _zones = [];
    private readonly Thread _thread;
    private readonly WorldMetrics _metrics;
    private readonly ILogger _logger;
    private volatile bool _stopping;

    public TickWorker(int index, WorldMetrics metrics, ILogger logger)
    {
        Index = index;
        _metrics = metrics;
        _logger = logger;
        _thread = new Thread(Run) { IsBackground = true, Name = $"neo-world-tick-{index}", Priority = ThreadPriority.AboveNormal };
    }

    public int Index { get; }

    /// <summary>맡은 존 수 (배치용).</summary>
    public int Load => Volatile.Read(ref _load);

    private int _load;

    public void Start() => _thread.Start();

    public void Add(Zone zone)
    {
        Interlocked.Increment(ref _load);
        _incoming.Enqueue(zone);
    }

    /// <summary>존을 뺀다 (닫힌 인스턴스) — 다음 틱 경계에서.</summary>
    public void Remove(Zone zone) => _removing.Enqueue(zone);

    public void Stop()
    {
        _stopping = true;
        _thread.Join(TimeSpan.FromSeconds(5));
    }

    private void Run()
    {
        var frequency = Stopwatch.Frequency;
        while (!_stopping)
        {
            while (_incoming.TryDequeue(out var added))
            {
                _zones.Add(new Scheduled(added, frequency / added.Definition.TickRate, Stopwatch.GetTimestamp()));
            }

            while (_removing.TryDequeue(out var removed))
            {
                if (_zones.RemoveAll(z => z.Zone == removed) > 0)
                {
                    Interlocked.Decrement(ref _load);
                }
            }

            if (_zones.Count == 0)
            {
                Thread.Sleep(5);
                continue;
            }

            // 가장 이른 예정 시각까지 기다린다
            var due = long.MaxValue;
            foreach (var z in _zones)
            {
                due = Math.Min(due, z.NextDue);
            }

            Wait(due);

            var now = Stopwatch.GetTimestamp();
            for (var i = 0; i < _zones.Count; i++)
            {
                var z = _zones[i];
                if (now < z.NextDue)
                {
                    continue;
                }

                var started = Stopwatch.GetTimestamp();
                try
                {
                    z.Zone.RunTick();
                }
                catch (Exception ex)
                {
                    // 존 하나의 예외로 워커(다른 존)가 멈추지 않게 한다
                    _logger.LogError(ex, "존 {Zone} 틱 {Tick} 처리 중 예외", z.Zone.Id, z.Zone.Tick);
                }

                var finished = Stopwatch.GetTimestamp();
                var milliseconds = (finished - started) * 1000.0 / frequency;
                z.Zone.LastTickMilliseconds = milliseconds;
                _metrics.TickDuration(z.Zone, milliseconds);

                z.NextDue += z.Period;
                if (finished - z.NextDue > z.Period)
                {
                    // 한 간격 넘게 밀렸다 — 따라잡기(연속 틱)로 부하를 키우지 않고 지금부터 다시 맞춘다
                    _metrics.TickOverrun(z.Zone);
                    z.NextDue = finished + z.Period;
                }

                _zones[i] = z;
            }
        }
    }

    /// <summary>고해상도 대기: 2ms 넘게 남으면 잠들고(1ms), 그 아래는 양보, 마지막 0.2ms 는 스핀.</summary>
    private static void Wait(long due)
    {
        var frequency = Stopwatch.Frequency;
        var spinner = new SpinWait();
        while (true)
        {
            var remaining = due - Stopwatch.GetTimestamp();
            if (remaining <= 0)
            {
                return;
            }

            if (remaining > frequency / 500)
            {
                Thread.Sleep(1);
            }
            else if (remaining > frequency / 5000)
            {
                Thread.Yield();
            }
            else
            {
                spinner.SpinOnce(sleep1Threshold: -1);
            }
        }
    }

    private record struct Scheduled(Zone Zone, long Period, long NextDue);
}

/// <summary>
/// 존 관리: 틱 워커(<c>Neo:World:Workers</c>, 기본 = 코어 수)를 띄우고, 존 · 채널 · 인스턴스를 만들어 가장 한가한 워커에 붙인다.
/// 어느 존이 어느 서버에 있는지는 디렉터리(<c>IWorldDirectory</c>) — 입장 · 존 이동은 <c>WorldEntryHost</c> 가 맡는다.
/// </summary>
public sealed class WorldZones : IHostedService, IDisposable
{
    private readonly ConcurrentDictionary<ZoneId, Zone> _zones = new();
    private readonly ConcurrentDictionary<long, Zone> _sessionZone = new();
    private readonly Lock _create = new();
    private readonly WorldOptions _options;
    private readonly WorldMetrics _metrics;
    private readonly ILogger<WorldZones> _logger;
    private TickWorker[] _workers = [];

    /// <summary>존에 들어온 세션의 UDP 채널을 연다 (<c>WorldUdp</c> 가 켜져 있을 때).</summary>
    internal Func<IWorldSession, Neo.World.Udp.UdpChannel?>? OpenUdp { get; set; }

    public WorldZones(IOptions<WorldOptions> options, WorldMetrics metrics, ILogger<WorldZones> logger, IHostEnvironment environment)
    {
        _options = options.Value;
        _metrics = metrics;
        _logger = logger;
        if (_options.AllowDevTickets && environment.IsProduction())
        {
            throw new InvalidOperationException("Neo:World:AllowDevTickets 는 개발 · 테스트 전용입니다 — Production 환경에서는 켤 수 없습니다.");
        }

        foreach (var d in _options.Zones)
        {
            d.Validate();
        }

        ContinentPlace.Build(_options);

        metrics.ObserveZones(this);
    }

    public IEnumerable<Zone> Zones => _zones.Values;

    public int WorkerCount => _workers.Length;

    /// <summary>이 서버가 띄울 수 있는 맵 (<c>Neo:World:Maps</c>, 비우면 <c>Neo:World:Zones</c> 전부).</summary>
    public IReadOnlyList<ushort> Maps => _options.Zones.Select(z => z.MapId).Distinct().Where(_options.Hosts).ToList();

    /// <summary>
    /// 대륙의 존이 떴다: 존, 아직 이어지지 않은 이웃 존들. 정하면(입장 호스트 — 디렉터리에서 이웃 채널이 어느 서버의 것인지 정한다) 그쪽이 이웃을 띄우거나 잇고,
    /// 비우면 이 서버의 이웃을 바로 띄운다 (개발용 티켓 · 한 대).
    /// </summary>
    internal Action<Zone, IReadOnlyList<ZoneId>>? NeighborsNeeded { get; set; }

    /// <summary>다른 서버의 이웃에 다가갔다 · 멀어졌다 · 넘어갔다 (존 틱 스레드 — 넘기기만 한다). <see cref="Zone.BorderApproached"/> 등.</summary>
    internal Func<Zone, long, ushort, bool>? BorderApproached { get; set; }

    internal Action<Zone, long, ushort>? BorderLeft { get; set; }

    internal Action<Zone, long, ushort, PlayerHandoff>? BorderCrossed { get; set; }

    internal Action<Zone, long, ushort, float, float>? BorderTransfer { get; set; }

    /// <summary>걸어서 이웃 존으로 넘어갔다 (옛 존 틱 스레드 — 넘기기만 한다): 세션 ID, 새 존.</summary>
    internal event Action<long, Zone>? SessionCrossed;

    /// <summary>
    /// 틱 여유 (0~1): 1 - 가장 바쁜 존의 (마지막 틱 시간 / 틱 간격). 디렉터리가 새 채널 · 인스턴스를 놓을 서버를 고를 때 쓴다.
    /// </summary>
    public double TickHeadroom => _zones.IsEmpty ? 1 : Math.Clamp(1 - _zones.Values.Max(z => z.LastTickMilliseconds * z.Definition.TickRate / 1000.0), 0, 1);

    /// <summary>플레이어가 존 출구에 들어갔다 (존 스레드에서 불린다 — 넘기기만 한다).</summary>
    internal event Action<Zone, long, ZoneExit>? ExitReached;

    /// <summary>플레이어가 골드를 주웠다 (존 틱 스레드): 존, 세션 ID, 양.</summary>
    internal event Action<Zone, long, int>? GoldPicked;

    /// <summary>플레이어가 몬스터를 잡았다 (존 스레드 — <see cref="Zone.MonsterKilled"/>): 존, 세션, 몬스터 종류, 몬스터 엔터티 ID.</summary>
    internal event Action<Zone, long, MonsterDefinition, uint, IReadOnlyList<long>>? MonsterKilled;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var count = _options.Workers > 0 ? _options.Workers : Environment.ProcessorCount;
        _workers = Enumerable.Range(0, count).Select(i => new TickWorker(i, _metrics, _logger)).ToArray();
        foreach (var w in _workers)
        {
            w.Start();
        }

        if (_options.AllowDevTickets)
        {
            _logger.LogWarning("Neo:World:AllowDevTickets 가 켜져 있습니다 — 'dev:' 티켓으로 누구나 입장할 수 있습니다. 운영에서는 끄세요.");
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var w in _workers)
        {
            w.Stop();
        }

        return Task.CompletedTask;
    }

    public bool TryGet(ZoneId id, out Zone? zone) => _zones.TryGetValue(id, out zone);

    /// <summary>존을 찾거나 만든다 (맵 정의는 <c>Neo:World:Zones</c>). 정의가 없으면 null.</summary>
    public Zone? GetOrCreate(ZoneId id)
    {
        if (_zones.TryGetValue(id, out var existing))
        {
            return existing;
        }

        var definition = _options.Hosts(id.MapId) ? _options.Zones.Find(z => z.MapId == id.MapId) : null;
        if (definition is null)
        {
            return null;
        }

        Zone zone;
        lock (_create)
        {
            if (_zones.TryGetValue(id, out existing))
            {
                return existing;
            }

            zone = new Zone(id, definition, _options, seed: HashCode.Combine(id.MapId, id.Channel, id.Instance))
            {
                Metrics = _metrics,
                OpenUdp = session => OpenUdp?.Invoke(session),
                ExitReached = (z, session, exit) => ExitReached?.Invoke(z, session, exit),
                GoldPicked = (z, session, amount) => GoldPicked?.Invoke(z, session, amount),
                MonsterKilled = (z, session, monster, entity, shares) => MonsterKilled?.Invoke(z, session, monster, entity, shares),
                SessionCrossed = OnSessionCrossed,
                BorderApproached = BorderApproached,
                BorderLeft = BorderLeft,
                BorderTransfer = BorderTransfer,
                BorderCrossed = (z, session, map, player) =>
                {
                    _sessionZone.TryRemove(new KeyValuePair<long, Zone>(session, z));
                    BorderCrossed?.Invoke(z, session, map, player);
                },
            };
            _zones[id] = zone;
            foreach (var neighbor in zone.Place?.Neighbors ?? [])
            {
                if (_zones.TryGetValue(id with { MapId = neighbor.MapId }, out var linked))
                {
                    Zone.Link(zone, linked);
                }
            }

            if (_workers.Length > 0)
            {
                var worker = _workers.MinBy(w => w.Load)!;
                zone.Worker = worker;
                worker.Add(zone);
            }

            _logger.LogInformation("존 {Zone} 시작 ({Rate}Hz, {Width}×{Height}m, NPC {Npcs}, 골드 {Gold})", id, definition.TickRate, definition.Width, definition.Height, definition.Npcs, definition.GoldPickups);
        }

        BringUpNeighbors(zone);
        return zone;
    }

    /// <summary>대륙의 이웃 존을 같은 채널 번호로 띄운다 — 경계 너머가 비어 보이지 않게.</summary>
    private void BringUpNeighbors(Zone zone)
    {
        if (zone.Place is not { Neighbors.Length: > 0 } place)
        {
            return;
        }

        var missing = place.Neighbors.Where(n => zone.BorderOf(n.MapId)!.Peer is null).Select(n => zone.Id with { MapId = n.MapId }).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        if (NeighborsNeeded is { } needed)
        {
            needed(zone, missing);
            return;
        }

        foreach (var id in missing)
        {
            GetOrCreate(id);
        }
    }

    private void OnSessionCrossed(long sessionId, Zone from, Zone to)
    {
        // 그 사이 나갔거나(LeaveAsync) 세션이 바뀌었으면 그대로 둔다 — 그 명령이 옛 존에 오면 새 존으로 보내 준다
        if (_sessionZone.TryUpdate(sessionId, to, from))
        {
            SessionCrossed?.Invoke(sessionId, to);
        }
    }

    /// <summary>세션을 존에 넣는다 (I/O 스레드). 실제 입장은 존 틱에서 — 결과는 EnterResult · ZoneInfo 로 간다.</summary>
    public bool TryJoin(IWorldSession session, ZoneId id) => TryJoin(session, id, null, null);

    /// <summary>입장 위치를 정해 넣는다 (존 이동 · 티켓). 위치가 막혔거나 범위 밖이면 맵의 입장 위치.</summary>
    public bool TryJoin(IWorldSession session, ZoneId id, float? x, float? z)
    {
        var zone = GetOrCreate(id);
        if (zone is null || !_sessionZone.TryAdd(session.Id, zone))
        {
            return false;
        }

        if (zone.IsClosed)
        {
            // 막 닫힌 인스턴스 — 새로 띄운 같은 번호의 존으로
            _sessionZone.TryRemove(session.Id, out _);
            zone = GetOrCreate(id);
            if (zone is null || !_sessionZone.TryAdd(session.Id, zone))
            {
                return false;
            }
        }

        var request = x is null && z is null ? null : new ZoneJoinRequest(x, z);
        if (!zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session, Payload = request }))
        {
            _sessionZone.TryRemove(session.Id, out _);
            return false;
        }

        return true;
    }

    /// <summary>다른 서버의 이웃 존에서 걸어온 플레이어를 새 세션으로 맡는다. 결과는 EnterResult · ZoneInfo 로 간다.</summary>
    internal bool TryAdopt(IWorldSession session, ZoneId id, PlayerHandoff player)
    {
        var zone = GetOrCreate(id);
        if (zone is null || !_sessionZone.TryAdd(session.Id, zone))
        {
            return false;
        }

        Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Adopt, Session = session, Payload = player });
        return true;
    }

    /// <summary>세션이 다른 서버의 이웃 존(<paramref name="mapId"/>)에 미리 붙었다.</summary>
    internal void BorderReady(long sessionId, ushort mapId)
    {
        if (ZoneOf(sessionId) is { } zone)
        {
            Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.BorderReady, Session = new SessionRef(sessionId), Target = mapId });
        }
    }

    /// <summary>
    /// 빈 인스턴스 존을 닫는다: 세션이 하나도 없고(재접속 유예 중인 캐릭터 포함) 플레이어가 0 이면 틱을 멈추고 뺀다. 닫았으면 true.
    /// 그 뒤 같은 번호로 들어오면 새 존이 뜬다 (주인 기록은 부르는 쪽이 지운다).
    /// </summary>
    public bool TryClose(ZoneId id)
    {
        lock (_create)
        {
            if (!id.IsInstance || !_zones.TryGetValue(id, out var zone) || zone.PlayerCount > 0 || _sessionZone.Values.Any(z => z == zone))
            {
                return false;
            }

            _zones.TryRemove(id, out _);
            zone.IsClosed = true;
            zone.Worker?.Remove(zone);
            _logger.LogInformation("인스턴스 존 {Zone} 닫음 (비었다)", id);
            return true;
        }
    }

    /// <summary>세션이 있는 존 (없으면 null).</summary>
    public Zone? FindZone(long sessionId) => ZoneOf(sessionId);

    /// <summary>존에서 내보낸다. 존 틱이 처리하면 끝나고 마지막 위치를 준다 (캐릭터 저장용). 존에 없으면 바로 null.</summary>
    public Task<ZonePosition?> LeaveAsync(long sessionId)
    {
        if (!_sessionZone.TryRemove(sessionId, out var zone))
        {
            return Task.FromResult<ZonePosition?>(null);
        }

        var done = new TaskCompletionSource<ZonePosition?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Leave, Session = new SessionRef(sessionId), Payload = done });
        return done.Task;
    }

    /// <summary>세션 캐릭터의 지금 위치 (존 틱이 읽는다 — 주기 저장용). 존에 없으면 null.</summary>
    public Task<ZonePosition?> GetPositionAsync(long sessionId)
    {
        if (ZoneOf(sessionId) is not { } zone)
        {
            return Task.FromResult<ZonePosition?>(null);
        }

        var done = new TaskCompletionSource<ZonePosition?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Position, Session = new SessionRef(sessionId), Payload = done });
        return done.Task;
    }

    /// <summary>캐릭터는 그대로 두고 세션만 바꾼다 (끊김 → 자리 표시 세션, 재접속 → 새 세션). 새 세션은 입장처럼 EnterResult · ZoneInfo 를 받는다.</summary>
    public Task<bool> ReattachAsync(long oldSessionId, IWorldSession session)
    {
        if (!_sessionZone.TryRemove(oldSessionId, out var zone))
        {
            return Task.FromResult(false);
        }

        _sessionZone[session.Id] = zone;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Reattach, Session = session, Payload = new ZoneReattachRequest(oldSessionId, done) });
        return done.Task;
    }

    /// <summary>세션 캐릭터의 전투 능력치를 바꾼다 (레벨 · 장비). 존에 없으면 무시.</summary>
    public void SetStats(long sessionId, ZonePlayerStats stats)
    {
        if (ZoneOf(sessionId) is { } zone)
        {
            Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Stats, Session = new SessionRef(sessionId), Payload = stats });
        }
    }

    /// <summary>파티 연결을 바꾼다 (null = 파티 없음). 존에 없으면 아무것도 하지 않는다 — 존에 들어간 뒤 다시 부른다.</summary>
    public void SetParty(long sessionId, PartyLink? link)
    {
        if (ZoneOf(sessionId) is { } zone)
        {
            Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Party, Session = new SessionRef(sessionId), Payload = link });
        }
    }

    /// <summary>세션이 있는 존을 거쳐 메시지를 보낸다 (그 존의 입장 응답 뒤에 간다). 존에 없으면 false.</summary>
    public bool Deliver(long sessionId, IWorldMessage message)
    {
        if (ZoneOf(sessionId) is not { } zone)
        {
            return false;
        }

        Enqueue(zone, new ZoneCommand { Kind = ZoneCommandKind.Deliver, Session = new SessionRef(sessionId), Payload = message });
        return true;
    }

    /// <summary>나가기 · 바꾸기는 빠뜨리면 안 된다 — 큐가 가득 차면 잠깐 기다려 넣는다.</summary>
    internal static void Enqueue(Zone zone, ZoneCommand command)
    {
        var spinner = new SpinWait();
        while (!zone.TryEnqueue(command) && spinner.Count < 1000)
        {
            spinner.SpinOnce();
        }
    }

    internal Zone? ZoneOf(long sessionId) => _sessionZone.TryGetValue(sessionId, out var zone) ? zone : null;

    internal void Leave(IWorldSession session)
    {
        if (_sessionZone.TryRemove(session.Id, out var zone))
        {
            // 큐가 가득 차도 나가기는 빠뜨리면 안 된다 — 잠깐 기다려 넣는다
            var spinner = new SpinWait();
            while (!zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Leave, Session = session }) && spinner.Count < 200)
            {
                spinner.SpinOnce();
            }
        }
    }

    public void Dispose()
    {
        foreach (var w in _workers)
        {
            w.Stop();
        }
    }
}

/// <summary>세션 번호만 가진 자리 표시 — 나가기처럼 세션 객체 없이 번호로 존 명령을 보낼 때, 그리고 끊긴 플레이어(재접속 유예)의 세션.</summary>
internal sealed class SessionRef(long id) : IWorldSession
{
    private static long s_next = long.MinValue / 2;

    /// <summary>끊긴 플레이어용 새 번호 (실제 세션 번호와 겹치지 않는 음수 범위).</summary>
    public static SessionRef NewDetached() => new(Interlocked.Increment(ref s_next));

    public long Id { get; } = id;

    public string Transport => "detached";

    public System.Net.EndPoint? RemoteEndPoint => null;

    public bool IsConnected => false;

    public int PendingOutboundBytes => 0;

    public object? State { get; set; }

    public bool Send<T>(T message) where T : IWorldMessage => false;

    public bool SendRaw(ushort messageId, ReadOnlySpan<byte> body) => false;

    public void Flush()
    {
    }

    public void Close(WorldDisconnectReason reason)
    {
    }
}

/// <summary>
/// 존 메시지 처리기 (<c>AddNeoWorld(...).AddZones()</c>): I/O 스레드에서 파싱해 존 입력 큐에 넣기만 한다.
/// <c>Enter</c> 는 지금 개발용 티켓(<c>dev:{맵}:{채널}</c>, <c>AllowDevTickets</c>)만 받는다 — 게이트웨이 티켓 검증은 M3.
/// </summary>
public sealed class ZoneMessageHandler(WorldZones zones, IOptions<WorldOptions> options, IServiceProvider services, Neo.World.Chat.WorldChat chat) : IWorldMessageHandler
{
    private readonly WorldOptions _options = options.Value;
    private readonly Lazy<Neo.World.Entry.WorldEntryHost?> _entry = new(() => (Neo.World.Entry.WorldEntryHost?)services.GetService(typeof(Neo.World.Entry.WorldEntryHost)));

    // I/O 스레드는 세션마다 하나씩 동시에 돈다 → 파싱용 객체는 스레드마다
    [ThreadStatic]
    private static MoveInput? t_move;

    [ThreadStatic]
    private static UseSkill? t_skill;

    [ThreadStatic]
    private static TargetSelect? t_target;

    [ThreadStatic]
    private static Equip? t_equip;

    [ThreadStatic]
    private static Unequip? t_unequip;

    public void OnMessage(IWorldSession session, ushort messageId, ref WorldReader body)
    {
        switch (messageId)
        {
            case WorldMessageIds.MoveInput:
                var move = t_move ??= new MoveInput();
                move.Read(ref body);
                zones.ZoneOf(session.Id)?.TryEnqueue(ZoneCommand.Move(session, move));
                break;

            case WorldMessageIds.UseSkill:
                var skill = t_skill ??= new UseSkill();
                skill.Read(ref body);
                zones.ZoneOf(session.Id)?.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.UseSkill, Session = session, Seq = skill.Seq, Skill = skill.SkillId, Target = skill.TargetId });
                break;

            case WorldMessageIds.TargetSelect:
                var target = t_target ??= new TargetSelect();
                target.Read(ref body);
                zones.ZoneOf(session.Id)?.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.SelectTarget, Session = session, Target = target.TargetId });
                break;

            case WorldMessageIds.Respawn:
                zones.ZoneOf(session.Id)?.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Respawn, Session = session });
                break;

            case WorldMessageIds.Equip:
                var equip = t_equip ??= new Equip();
                equip.Read(ref body);
                _entry.Value?.Equip(session, equip.ItemId);
                break;

            case WorldMessageIds.Unequip:
                var unequip = t_unequip ??= new Unequip();
                unequip.Read(ref body);
                _entry.Value?.Unequip(session, unequip.Slot);
                break;

            case WorldMessageIds.PartyInvite:
                var invite = new PartyInvite();
                invite.Read(ref body);
                _entry.Value?.OnPartyInvite(session, invite.Target);
                break;

            case WorldMessageIds.PartyRespond:
                var respond = new PartyRespond();
                respond.Read(ref body);
                _entry.Value?.OnPartyRespond(session, respond.From, respond.Accept);
                break;

            case WorldMessageIds.PartyLeave:
                _entry.Value?.OnPartyLeave(session);
                break;

            case WorldMessageIds.PartyKick:
                var kick = new PartyKick();
                kick.Read(ref body);
                _entry.Value?.OnPartyKick(session, kick.MemberId);
                break;

            case WorldMessageIds.PartyPromote:
                var promote = new PartyPromote();
                promote.Read(ref body);
                _entry.Value?.OnPartyPromote(session, promote.MemberId);
                break;

            case WorldMessageIds.PartySetLoot:
                var loot = new PartySetLoot();
                loot.Read(ref body);
                _entry.Value?.OnPartySetLoot(session, loot.Rule);
                break;

            case WorldMessageIds.TradeRequest:
                var request = new TradeRequest();
                request.Read(ref body);
                _entry.Value?.OnTradeRequest(session, request.Target);
                break;

            case WorldMessageIds.TradeRespond:
                var answer = new TradeRespond();
                answer.Read(ref body);
                _entry.Value?.OnTradeRespond(session, answer.TradeId, answer.Accept);
                break;

            case WorldMessageIds.TradeOffer:
                var offer = new TradeOffer();
                offer.Read(ref body);
                _entry.Value?.OnTradeOffer(session, offer.Gold, offer.Items);
                break;

            case WorldMessageIds.TradeLock:
                _entry.Value?.OnTradeLock(session);
                break;

            case WorldMessageIds.TradeConfirm:
                _entry.Value?.OnTradeConfirm(session);
                break;

            case WorldMessageIds.TradeCancel:
                _entry.Value?.OnTradeCancel(session);
                break;

            case WorldMessageIds.QuestTalk:
                var questTalk = new QuestTalk();
                questTalk.Read(ref body);
                _entry.Value?.OnQuestTalk(session, questTalk.NpcId);
                break;

            case WorldMessageIds.QuestAccept:
                var questAccept = new QuestAccept();
                questAccept.Read(ref body);
                _entry.Value?.OnQuestAccept(session, questAccept.QuestId);
                break;

            case WorldMessageIds.QuestAbandon:
                var questAbandon = new QuestAbandon();
                questAbandon.Read(ref body);
                _entry.Value?.OnQuestAbandon(session, questAbandon.QuestId);
                break;

            case WorldMessageIds.QuestTurnIn:
                var questTurnIn = new QuestTurnIn();
                questTurnIn.Read(ref body);
                _entry.Value?.OnQuestTurnIn(session, questTurnIn.QuestId);
                break;

            case WorldMessageIds.StorageOpen:
                var storageOpen = new StorageOpen();
                storageOpen.Read(ref body);
                _entry.Value?.OnStorageOpen(session, storageOpen.NpcId);
                break;

            case WorldMessageIds.StorageDeposit:
                var storageDeposit = new StorageDeposit();
                storageDeposit.Read(ref body);
                _entry.Value?.OnStorageDeposit(session, storageDeposit.Gold, storageDeposit.Items);
                break;

            case WorldMessageIds.StorageWithdraw:
                var storageWithdraw = new StorageWithdraw();
                storageWithdraw.Read(ref body);
                _entry.Value?.OnStorageWithdraw(session, storageWithdraw.Gold, storageWithdraw.Items);
                break;

            case WorldMessageIds.GuildCreate:
                var guildCreate = new GuildCreate();
                guildCreate.Read(ref body);
                _entry.Value?.OnGuildCreate(session, guildCreate.Name);
                break;

            case WorldMessageIds.GuildInvite:
                var guildInvite = new GuildInvite();
                guildInvite.Read(ref body);
                _entry.Value?.OnGuildInvite(session, guildInvite.Target);
                break;

            case WorldMessageIds.GuildRespond:
                var guildRespond = new GuildRespond();
                guildRespond.Read(ref body);
                _entry.Value?.OnGuildRespond(session, guildRespond.GuildId, guildRespond.Accept);
                break;

            case WorldMessageIds.GuildLeave:
                _entry.Value?.OnGuildLeave(session);
                break;

            case WorldMessageIds.GuildKick:
                var guildKick = new GuildKick();
                guildKick.Read(ref body);
                _entry.Value?.OnGuildKick(session, guildKick.MemberId);
                break;

            case WorldMessageIds.GuildSetRank:
                var guildRank = new GuildSetRank();
                guildRank.Read(ref body);
                _entry.Value?.OnGuildSetRank(session, guildRank.MemberId, guildRank.Rank);
                break;

            case WorldMessageIds.GuildTransfer:
                var guildTransfer = new GuildTransfer();
                guildTransfer.Read(ref body);
                _entry.Value?.OnGuildTransfer(session, guildTransfer.MemberId);
                break;

            case WorldMessageIds.GuildDisband:
                _entry.Value?.OnGuildDisband(session);
                break;

            case WorldMessageIds.GuildDeposit:
                var guildDeposit = new GuildDeposit();
                guildDeposit.Read(ref body);
                _entry.Value?.OnGuildDeposit(session, guildDeposit.Gold);
                break;

            case WorldMessageIds.GuildWithdraw:
                var guildWithdraw = new GuildWithdraw();
                guildWithdraw.Read(ref body);
                _entry.Value?.OnGuildWithdraw(session, guildWithdraw.Gold);
                break;

            case WorldMessageIds.MailListRequest:
                _entry.Value?.OnMailList(session);
                break;

            case WorldMessageIds.MailOpen:
                var mailOpen = new MailOpen();
                mailOpen.Read(ref body);
                _entry.Value?.OnMailOpen(session, mailOpen.MailId);
                break;

            case WorldMessageIds.MailSend:
                var mailSend = new MailSend();
                mailSend.Read(ref body);
                _entry.Value?.OnMailSend(session, mailSend);
                break;

            case WorldMessageIds.MailClaim:
                var mailClaim = new MailClaim();
                mailClaim.Read(ref body);
                _entry.Value?.OnMailClaim(session, mailClaim.MailId);
                break;

            case WorldMessageIds.MailDelete:
                var mailDelete = new MailDelete();
                mailDelete.Read(ref body);
                _entry.Value?.OnMailDelete(session, mailDelete.MailId);
                break;

            case WorldMessageIds.AuctionSearch:
                var auctionSearch = new AuctionSearch();
                auctionSearch.Read(ref body);
                _entry.Value?.OnAuctionSearch(session, auctionSearch);
                break;

            case WorldMessageIds.AuctionCreate:
                var auctionCreate = new AuctionCreate();
                auctionCreate.Read(ref body);
                _entry.Value?.OnAuctionCreate(session, auctionCreate);
                break;

            case WorldMessageIds.AuctionBid:
                var auctionBid = new AuctionBid();
                auctionBid.Read(ref body);
                _entry.Value?.OnAuctionBid(session, auctionBid.AuctionId, auctionBid.Amount);
                break;

            case WorldMessageIds.AuctionBuyout:
                var auctionBuyout = new AuctionBuyout();
                auctionBuyout.Read(ref body);
                _entry.Value?.OnAuctionBuyout(session, auctionBuyout.AuctionId);
                break;

            case WorldMessageIds.AuctionCancel:
                var auctionCancel = new AuctionCancel();
                auctionCancel.Read(ref body);
                _entry.Value?.OnAuctionCancel(session, auctionCancel.AuctionId);
                break;

            case WorldMessageIds.ChatSend:
                var send = new ChatSend();
                send.Read(ref body);
                chat.OnSend(session, send);
                break;

            case WorldMessageIds.Enter:
                var enter = new Enter();
                enter.Read(ref body);
                OnEnter(session, enter);
                break;
        }
    }

    public void OnDisconnected(IWorldSession session, WorldDisconnectReason reason)
    {
        chat.Forget(session);

        // 입장(M3)으로 들어온 세션은 재접속 유예 — 캐릭터를 남긴다. 개발용 티켓 세션은 바로 나간다
        if (_entry.Value?.OnDisconnected(session) != true)
        {
            zones.Leave(session);
        }
    }

    private void OnEnter(IWorldSession session, Enter enter)
    {
        if (enter.SchemaHash != WorldProtocolInfo.SchemaHash)
        {
            Reject(session, EnterResultCodes.SchemaMismatch);
            return;
        }

        if (zones.ZoneOf(session.Id) is not null)
        {
            Reject(session, EnterResultCodes.AlreadyInZone);
            return;
        }

        if (!enter.Ticket.StartsWith("dev:", StringComparison.Ordinal) && _entry.Value is { } entry)
        {
            _ = entry.EnterAsync(session, enter.Ticket); // 티켓 소비 · 세션 잠금은 Redis — I/O 스레드를 막지 않는다
            return;
        }

        if (!_options.AllowDevTickets || !TryParseDevTicket(enter.Ticket, out var id))
        {
            Reject(session, EnterResultCodes.InvalidTicket);
            return;
        }

        if (!zones.TryJoin(session, id))
        {
            Reject(session, EnterResultCodes.UnknownZone);
        }
    }

    /// <summary><c>dev:{맵}:{채널}</c> 또는 <c>dev:{맵}:{채널}:{인스턴스}</c>.</summary>
    internal static bool TryParseDevTicket(string ticket, out ZoneId id)
    {
        id = default;
        var parts = ticket.Split(':');
        if (parts.Length is < 3 or > 4 || parts[0] != "dev"
            || !ushort.TryParse(parts[1], out var map) || !ushort.TryParse(parts[2], out var channel))
        {
            return false;
        }

        uint instance = 0;
        if (parts.Length == 4 && !uint.TryParse(parts[3], out instance))
        {
            return false;
        }

        id = new ZoneId(map, channel, instance);
        return true;
    }

    private static void Reject(IWorldSession session, byte code)
    {
        session.Send(new EnterResult { Ok = false, Code = code });
        session.Flush();
    }
}
