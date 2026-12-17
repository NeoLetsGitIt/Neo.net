using System.Globalization;
using Neo.Client;
using Neo.Client.World;

namespace Neo.World.Bots;

/// <summary>실행 설정.</summary>
public sealed class BotOptions
{
    public const string Usage = """
        neo-world-bots [옵션]
          --server <url>        게이트웨이 주소 (기본 http://localhost:5090)
          --bots <n>            봇 수 (기본 100)
          --rate <hz>           이동 입력 빈도 (기본 20)
          --duration <초>       올린 뒤 측정 시간 (기본 60)
          --ramp <초>           봇을 고르게 들여보내는 시간 (기본 20)
          --speed <m/s>         걷는 속도 (기본 5 — 서버 최대 7)
          --exit-chance <0~1>   1분에 출구(존 이동)로 향할 확률 (기본 0.2)
          --websocket           TCP 대신 WebSocket
          --drop-at <초>        올린 뒤 이 시각에 재접속 물결 — 봇 일부의 연결을 갑자기 끊는다 (SDK 가 유예 안에 다시 들어온다)
          --drop-fraction <0~1> 재접속 물결에서 끊을 봇 비율 (기본 0.3)
          --stats <url>         서버 수치(api/wander/stats)를 읽을 프로세스 (여러 번 — 존 서버 프로세스마다. 기본 --server)
          --out <파일>          결과 JSON
        """;

    public Uri Server { get; private set; } = new("http://localhost:5090/");
    public int Bots { get; private set; } = 100;
    public double Rate { get; private set; } = 20;
    public TimeSpan Duration { get; private set; } = TimeSpan.FromSeconds(60);
    public TimeSpan Ramp { get; private set; } = TimeSpan.FromSeconds(20);
    public float Speed { get; private set; } = 5;
    public double ExitChancePerMinute { get; private set; } = 0.2;
    public bool WebSocket { get; private set; }
    public string? Output { get; private set; }
    public TimeSpan? DropAt { get; private set; }
    public double DropFraction { get; private set; } = 0.3;
    public List<Uri> Stats { get; } = [];

    public static BotOptions? Parse(string[] args)
    {
        var o = new BotOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} 에 값이 필요합니다.");
            double Number() => double.Parse(Next(), CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--server": o.Server = new Uri(Next().TrimEnd('/') + "/"); break;
                case "--bots": o.Bots = (int)Number(); break;
                case "--rate": o.Rate = Number(); break;
                case "--duration": o.Duration = TimeSpan.FromSeconds(Number()); break;
                case "--ramp": o.Ramp = TimeSpan.FromSeconds(Number()); break;
                case "--speed": o.Speed = (float)Number(); break;
                case "--exit-chance": o.ExitChancePerMinute = Number(); break;
                case "--websocket": o.WebSocket = true; break;
                case "--out": o.Output = Next(); break;
                case "--drop-at": o.DropAt = TimeSpan.FromSeconds(Number()); break;
                case "--drop-fraction": o.DropFraction = Number(); break;
                case "--stats": o.Stats.Add(new Uri(Next().TrimEnd('/') + "/")); break;
                default: return null;
            }
        }

        return o.Bots > 0 && o.Rate > 0 ? o : null;
    }
}

/// <summary>
/// 봇 하나: 게스트 로그인 → 캐릭터 만들기 → 입장 → 틱마다 목표 쪽으로 한 걸음. 목표는 가까운 골드(보이면), 없으면 아무 곳,
/// 가끔은 출구(샘플 Neo Wander 의 맵 동 · 서쪽 끝 — 존 이동). 메시지는 봇의 잠금 안에서 처리한다 (틱과 겹치지 않게).
/// </summary>
public sealed class Bot
{
    // 샘플 Neo Wander 의 출구 (appsettings.json) — 다른 서버면 출구로 가는 대신 돌아다니기만 한다
    private static readonly Dictionary<int, (float X, float Z)> Exits = new() { [1] = (190.5f, 96), [2] = (1.5f, 96) };

    private readonly int _index;
    private readonly string _run;
    private readonly BotOptions _options;
    private readonly BotStats _stats;
    private readonly BotDispatcher _dispatcher = new();
    private readonly Random _random;
    private NeoClient? _client;
    private WorldConnection? _connection;
    private (float X, float Z) _target;
    private bool _heading;
    private uint _goldTarget;
    private int _corrections;
    private DroppableTransport? _transport;
    private long _transferStarted;  // Stopwatch 틱 (0 = 존 이동 중 아님)
    private long _dropped;          // 끊은 시각 (0 = 끊지 않았거나 이미 돌아왔다)

    public Bot(int index, string run, BotOptions options, BotStats stats)
    {
        _index = index;
        _run = run;
        _options = options;
        _stats = stats;
        _random = new Random(HashCode.Combine(run, index));
    }

    public WorldConnection? Connection => _connection;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            _client = new NeoClient(new NeoClientOptions
            {
                BaseUrl = _options.Server,
                ClientVersion = "neo-world-bots/1.0",
                DeviceName = "bot",
                Dispatcher = _dispatcher,
                DeviceCredentialStore = new MemoryDeviceCredentialStore(),
                TokenStore = new MemoryTokenStore(),
                RateLimitRetries = 3,
                MaxRateLimitDelay = TimeSpan.FromSeconds(30),
            });
            var login = await _client.Auth.LoginAsGuestAsync(cancellationToken);
            if (login.IsFailure)
            {
                _stats.Error("login", login.Error!.ToString());
                return;
            }

            var world = new NeoWorld(_client, new WorldConnectionOptions
            {
                ClientVersion = "neo-world-bots/1.0",
                PreferWebSocket = _options.WebSocket,
                // 재접속 물결용 — 지금 연결을 갑자기 끊을 수 있게 감싼다
                TransportFactory = endpoint => _transport = new DroppableTransport(_options.WebSocket && endpoint.WebSocketUrl is not null ? new WebSocketWorldTransport() : new TcpWorldTransport()),
            });
            var created = await world.CreateCharacterAsync($"b{_run}_{_index}", cancellationToken);
            if (created.IsFailure)
            {
                _stats.Error("character", created.Error!.ToString());
                return;
            }

            var entered = await world.EnterAsync(created.Value.Id, cancellationToken);
            if (entered.IsFailure)
            {
                _stats.Error("enter", entered.Error!.ToString());
                return;
            }

            var connection = entered.Value;
            connection.GoldPicked += g =>
            {
                _stats.Gold(g.Amount);
                _heading = false;
            };
            connection.ZoneChanged += _ => _heading = false;
            connection.Transferring += _ => Interlocked.Exchange(ref _transferStarted, System.Diagnostics.Stopwatch.GetTimestamp());
            connection.Entered += _ =>
            {
                if (Interlocked.Exchange(ref _transferStarted, 0) is var t and > 0)
                {
                    _stats.Transferred(System.Diagnostics.Stopwatch.GetElapsedTime(t));
                }

                if (Interlocked.Exchange(ref _dropped, 0) is var d and > 0)
                {
                    _stats.Recovered(System.Diagnostics.Stopwatch.GetElapsedTime(d));
                }
            };
            connection.Disconnected += d => _stats.Error("disconnected", d.ToString());
            lock (_dispatcher.Gate)
            {
                _connection = connection;
            }

            _stats.Entered();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _stats.Error("start", ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>한 걸음 (틱 타이머 스레드).</summary>
    public void Tick()
    {
        lock (_dispatcher.Gate)
        {
            var c = _connection;
            if (c is null || c.State != WorldConnectionState.Entered || c.Zone is null)
            {
                return;
            }

            var me = c.Movement;
            // 보정을 받았으면 (장애물 · 맵 끝에 막힘) 다른 곳으로 — 같은 목표로 계속 밀면 틱마다 보정된다
            var blocked = me.Corrections != _corrections;
            _corrections = me.Corrections;
            if (blocked || !_heading || Distance(me.X, me.Z, _target) < 0.3f || (_goldTarget != 0 && !c.Entities.TryGet(_goldTarget, out _)))
            {
                PickTarget(c);
            }

            var dx = _target.X - me.X;
            var dz = _target.Z - me.Z;
            var distance = MathF.Sqrt(dx * dx + dz * dz);
            var step = MathF.Min(_options.Speed / (float)_options.Rate, distance);
            if (distance > 0.001f)
            {
                var yaw = (byte)((MathF.Atan2(dz, dx) / (MathF.PI * 2) * 256 + 256) % 256);
                c.Move(me.X + dx / distance * step, me.Z + dz / distance * step, yaw, flags: 0);
                _stats.Moved();
            }
        }
    }

    private void PickTarget(WorldConnection c)
    {
        _heading = true;
        _goldTarget = 0;
        var me = c.Movement;

        // 가끔 출구로 (분당 확률 → 틱당)
        if (Exits.TryGetValue(c.Zone!.MapId, out var exit) && _random.NextDouble() < _options.ExitChancePerMinute / 60 * 3)
        {
            _target = exit;
            return;
        }

        // 보이는 가장 가까운 골드
        var best = float.MaxValue;
        foreach (var entity in c.Entities.All.Values)
        {
            if (entity.Kind != WorldEntityKinds.Gold)
            {
                continue;
            }

            var d = Distance(me.X, me.Z, (entity.X, entity.Z));
            if (d < best && d < 16)
            {
                best = d;
                _goldTarget = entity.Id;
                _target = (entity.X, entity.Z);
            }
        }

        if (_goldTarget == 0)
        {
            // 아무 곳 (10~30m 앞)
            var angle = _random.NextDouble() * Math.PI * 2;
            var length = 10 + _random.NextDouble() * 20;
            _target = (
                Math.Clamp(me.X + (float)(Math.Cos(angle) * length), 4, c.Entities.Width - 5),
                Math.Clamp(me.Z + (float)(Math.Sin(angle) * length), 4, c.Entities.Height - 5));
        }
    }

    /// <summary>재접속 물결: 들어와 있으면 지금 연결을 갑자기 끊는다 (네트워크가 끊긴 것처럼 — 서버는 닫기 없이 끊김을 본다).</summary>
    public bool Drop()
    {
        lock (_dispatcher.Gate)
        {
            if (_connection is not { State: WorldConnectionState.Entered } || _transport is null)
            {
                return false;
            }

            Interlocked.Exchange(ref _dropped, System.Diagnostics.Stopwatch.GetTimestamp());
            _transport.Drop();
            return true;
        }
    }

    public bool AwaitingRecovery => Interlocked.Read(ref _dropped) > 0;

    private static float Distance(float x, float z, (float X, float Z) to) => MathF.Sqrt((to.X - x) * (to.X - x) + (to.Z - z) * (to.Z - z));

    public async Task StopAsync()
    {
        if (_connection is { } connection)
        {
            await connection.DisposeAsync();
        }

        _client?.Dispose();
    }

    /// <summary>실제 전송을 감싸 갑자기 끊을 수 있게 한다.</summary>
    private sealed class DroppableTransport(IWorldTransport inner) : IWorldTransport
    {
        public Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken) => inner.ConnectAsync(endpoint, cancellationToken);

        public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => inner.SendAsync(data, cancellationToken);

        public Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) => inner.ReceiveAsync(buffer, cancellationToken);

        public void Drop() => inner.Dispose();

        public void Dispose() => inner.Dispose();
    }

    /// <summary>받은 메시지를 봇의 잠금 안에서 처리한다 (틱과 겹치지 않게 — 게임의 메인 스레드 대신).</summary>
    private sealed class BotDispatcher : IMainThreadDispatcher
    {
        public object Gate { get; } = new();

        public void Post(Action action)
        {
            lock (Gate)
            {
                action();
            }
        }
    }
}
