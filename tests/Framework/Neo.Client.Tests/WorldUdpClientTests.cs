using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using Neo.Client.World;
using Neo.World;
using Neo.World.Protocol;
using Neo.World.Zones;
using Xunit.Abstractions;

namespace Neo.Client.Tests;

/// <summary>
/// UDP 이동 채널 끝까지 (docs/MMORPG_SERVER_DESIGN.md §4.3): 실제 존 서버 · SDK 사이에 잃고 · 뒤바꾸고 · 겹쳐 보내고 · 막는 중계기를 둔다.
/// </summary>
public sealed class WorldUdpClientTests(ITestOutputHelper output) : IAsyncDisposable
{
    private readonly WorldTestHost _host = new();
    private readonly List<LossyRelay> _relays = [];

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        foreach (var relay in _relays)
        {
            relay.Dispose();
        }
    }

    private async Task<LossyRelay> StartZoneAsync(string id, ushort[] maps, (ushort, ZoneExit)[]? exits = null)
    {
        var port = FreeUdpPort();
        var relay = new LossyRelay(port);
        _relays.Add(relay);
        await _host.StartZoneAsync(id, maps, exits: exits, world: o =>
        {
            o.Udp.Port = port;
            o.Udp.PublicPort = relay.Port;
        });
        return relay;
    }

    private async Task<WorldConnection> EnterAsync(string user, Action<WorldConnectionOptions>? options = null)
    {
        var (_, world) = await _host.SignInAsync(user, options);
        var character = await world.CreateCharacterAsync(user);
        Assert.True(character.IsSuccess, character.Error?.ToString());
        var entered = await world.EnterAsync(character.Value.Id);
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        return entered.Value;
    }

    private async Task WalkAsync(WorldConnection who, float from, int steps)
    {
        for (var i = 1; i <= steps; i++)
        {
            _host.Read(() => who.Move(from + i * 0.25f, 64, yaw: (byte)(i + 1)));
            await Task.Delay(50);
        }
    }

    private Task SeesAsync(WorldConnection observer, WorldConnection other, float x, byte yaw) =>
        _host.WaitUntilAsync(() => _host.Read(() => observer.Entities.TryGet(other.EntityId, out var e) && Math.Abs(e.X - x) < 0.01 && e.Yaw == yaw));

    [Fact]
    public async Task Movement_flows_over_udp_and_survives_loss_reordering_and_duplicates()
    {
        var relay = await StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        await using var a = await EnterAsync("alice");
        await using var b = await EnterAsync("bobby");
        await _host.WaitUntilAsync(() => a.IsUdpActive && b.IsUdpActive);

        // 깨끗한 길: 이동 확인이 UDP 로 온다
        var sent = a.UdpDatagramsSent;
        await WalkAsync(a, 64, 10);
        await SeesAsync(b, a, 66.5f, 11);
        Assert.True(a.UdpDatagramsSent - sent >= 10);

        // 25% 를 잃고, 20% 는 늦게(순서 뒤바뀜), 10% 는 두 번
        (relay.Loss, relay.Reorder, relay.Duplicate) = (0.25, 0.2, 0.1);
        await WalkAsync(a, 66.5f, 40);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0)); // 마지막 이동을 잃어도 다시 보낸다
        await SeesAsync(b, a, 76.5f, 41);                                            // 멈춘 뒤의 마지막 값도 닿는다
        Assert.True(relay.Lost > 10, $"잃은 것 {relay.Lost}");
        Assert.Equal(0, _host.Read(() => a.Movement.Corrections));
        Assert.Equal(76.5f, _host.Read(() => a.Movement.ConfirmedX), 0.01);

        // 너무 멀리 뛰면 보정 — 잃는 길에서도 한 번만 적용된다
        _host.Read(() => a.Move(120, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Corrections == 1));
        await Task.Delay(400);
        Assert.Equal(1, _host.Read(() => a.Movement.Corrections));
        Assert.Equal(76.5f, _host.Read(() => a.Movement.X), 0.01);
    }

    [Fact]
    public async Task Blocked_udp_never_stops_the_game_and_udp_returns_when_it_opens()
    {
        var relay = await StartZoneAsync("zone-a", [1]);
        relay.Blocked = true;
        await _host.StartGatewayAsync();
        await using var a = await EnterAsync("alice");
        await using var b = await EnterAsync("bobby");

        // 처음부터 막힘 — TCP 로 한다
        await WalkAsync(a, 64, 5);
        await SeesAsync(b, a, 65.25f, 6);
        Assert.False(a.IsUdpActive);
        Assert.Equal(0, a.UdpDatagramsReceived);

        // 열리면 UDP 로
        relay.Blocked = false;
        await _host.WaitUntilAsync(() => a.IsUdpActive && b.IsUdpActive);
        await WalkAsync(a, 65.25f, 5);
        await SeesAsync(b, a, 66.5f, 6);

        // 걷는 도중에 막힌다 — 마지막 위치까지 TCP 로 맞는다
        relay.Blocked = true;
        await WalkAsync(a, 66.5f, 8);
        await SeesAsync(b, a, 68.5f, 9);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        await _host.WaitUntilAsync(() => !a.IsUdpActive);
        Assert.Equal(0, _host.Read(() => a.Movement.Corrections));
        Assert.Equal((0, 0), (a.Reconnects, b.Reconnects));
    }

    /// <summary>심리스 대륙 (§13): 맵 1 · 2 가 x = 128 에서 맞닿고 서로 다른 존 서버에 있다. 걸어서 오가는 동안 화면이 끊기지 않는다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Walking_between_servers_keeps_the_screen(bool udp)
    {
        async Task StartAsync(string id, ushort map)
        {
            var port = FreeUdpPort();
            await _host.StartZoneAsync(id, [1, 2], world: o =>
            {
                (o.Udp.Port, o.Udp.PublicPort) = (port, port);
                o.Maps = [map];
                o.Continents = [new WorldContinentDefinition { Id = 1, Zones = [new ContinentZone { MapId = 1 }, new ContinentZone { MapId = 2, X = 128 }] }];
                o.Zones[0].SpawnX = 112;
                o.Zones[1].Npcs = 20;
            });
        }

        await StartAsync("zone-a", 1);
        await StartAsync("zone-b", 2);
        await _host.StartGatewayAsync();
        await using var a = await EnterAsync("alice", o => o.EnableUdp = udp);
        await using var b = await EnterAsync("bobby", o => o.EnableUdp = udp);
        var id = a.EntityId;
        var log = new List<string>();
        var gone = 0;
        _host.Read(() =>
        {
            a.Entered += _ => log.Add("entered");
            a.ZoneChanged += _ => log.Add("zone");
            a.ZoneCrossed += z => log.Add($"crossed {z.MapId}");
            a.Transferring += _ => log.Add("transfer");
            a.Reconnecting += () => log.Add("reconnecting");
            a.Entities.Disappeared += e => gone += e.Id == b.EntityId || e.Id == a.EntityId ? 1 : 0;
            b.Entities.Disappeared += e => gone += e.Id == id ? 1 : 0;
            return 0;
        });

        var x = 112f;
        async Task WalkToAsync(float to)
        {
            while (Math.Abs(to - x) > 0.01f)
            {
                x += Math.Clamp(to - x, -0.3f, 0.3f);
                _host.Read(() => a.Move(x, 64));
                await Task.Delay(50);
            }
        }

        await WalkToAsync(136);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.Equal(["crossed 2"], _host.Read(() => log.ToList()));
        Assert.True(_host.Host("zone-b").TryGetPlayer("alice", out _));
        if (udp)
        {
            await _host.WaitUntilAsync(() => a.IsUdpActive); // 새 서버의 UDP 채널
        }

        await _host.WaitUntilAsync(() => _host.Read(() => b.Entities.TryGet(id, out var e) && Math.Abs(e.X - 136) < 0.05));
        await WalkToAsync(120);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.Equal(["crossed 2", "crossed 1"], _host.Read(() => log.ToList()));
        Assert.Equal((id, 0, 0, 0), (a.EntityId, a.Transfers, a.Reconnects, _host.Read(() => a.Movement.Corrections)));
        Assert.Equal(0, gone);
        Assert.Equal(120, _host.Read(() => a.Movement.ConfirmedX), 0.05);
        output.WriteLine($"엔터티 {a.Entities.Count}, 넘은 횟수 {a.Crossings}");
    }

    [Fact]
    public async Task Changing_servers_opens_a_new_channel()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 64 };
        await StartZoneAsync("zone-a", [1], [((ushort)1, exit)]);
        var second = await StartZoneAsync("zone-b", [2]);
        await _host.StartGatewayAsync();
        await using var a = await EnterAsync("alice");
        await _host.WaitUntilAsync(() => a.IsUdpActive);

        _host.Read(() => a.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => a.Zone?.MapId == 2 && a.State == WorldConnectionState.Entered));
        await _host.WaitUntilAsync(() => second.Passed > 0 && a.IsUdpActive);
        await WalkAsync(a, 10, 5);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.Equal(11.25f, _host.Read(() => a.Movement.ConfirmedX), 0.01);
        Assert.Equal(0, _host.Read(() => a.Movement.Corrections));
    }

    [Fact]
    public async Task Same_server_zone_change_and_opting_out()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 64 };
        await StartZoneAsync("zone-a", [1, 2], [((ushort)1, exit)]);
        await _host.StartGatewayAsync();
        await using var a = await EnterAsync("alice");
        await using var off = await EnterAsync("bobby", o => o.EnableUdp = false);
        await using var web = await EnterAsync("carol", o => o.PreferWebSocket = true);
        await _host.WaitUntilAsync(() => a.IsUdpActive);

        _host.Read(() => a.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => _host.Read(() => a.Zone?.MapId == 2));
        await _host.WaitUntilAsync(() => a.IsUdpActive);
        await WalkAsync(a, 10, 5);
        await _host.WaitUntilAsync(() => _host.Read(() => a.Movement.Pending == 0));
        Assert.Equal(11.25f, _host.Read(() => a.Movement.ConfirmedX), 0.01);

        foreach (var c in new[] { off, web })
        {
            Assert.False(c.IsUdpActive);
            Assert.Equal(0, c.UdpDatagramsSent);
        }

        // 서쪽으로 (동쪽 바로 옆은 출구)
        for (var i = 1; i <= 3; i++)
        {
            _host.Read(() => off.Move(64 - i * 0.25f, 64, yaw: (byte)(i + 1)));
            await Task.Delay(50);
        }

        await SeesAsync(web, off, 63.25f, 4);
    }

    /// <summary>
    /// 잃는 망에서 이동 확인(Move → MoveAck)까지의 시간, TCP 와 UDP. 실제 망이 아니라 모형이다: TCP 는 방향마다 확률로 200ms(재전송 시간 하한) 멈추고
    /// 그 뒤의 모든 것이 기다린다, UDP 는 같은 확률로 데이터그램을 잃는다. CI 기준 아님.
    /// </summary>
    [Fact]
    [Trait("Category", "Benchmark")]
    public async Task Move_confirmation_latency_under_loss()
    {
        const double loss = 0.02;
        var relay = await StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        async Task<List<double>> MeasureAsync(string user, bool udp)
        {
            var stall = new StallTransport(udp ? 1 : 2);
            await using var c = await EnterAsync(user, o =>
            {
                o.EnableUdp = udp;
                o.PingInterval = TimeSpan.FromSeconds(2);
                o.TransportFactory = _ => stall;
            });
            if (udp)
            {
                await _host.WaitUntilAsync(() => c.IsUdpActive);
            }

            var at = new ConcurrentDictionary<ushort, long>();
            var took = new ConcurrentBag<double>();
            using var acks = c.On<MoveAck>(m =>
            {
                foreach (var (seq, started) in at)
                {
                    if ((short)(seq - m.Seq) <= 0 && at.TryRemove(seq, out _))
                    {
                        took.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                    }
                }
            });
            stall.Loss = loss;
            relay.Loss = loss;
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            for (var i = 0; i < 600 && await timer.WaitForNextTickAsync(); i++)
            {
                _host.Read(() =>
                {
                    at[(ushort)(i + 1)] = System.Diagnostics.Stopwatch.GetTimestamp();
                    return c.Move(64 + (i % 40 < 20 ? i % 20 : 20 - i % 20) * 0.2f, 64);
                });
            }

            await Task.Delay(500);
            Assert.Equal(0, _host.Read(() => c.Movement.Corrections));
            return [.. took.Order()];
        }

        var both = await Task.WhenAll(MeasureAsync("tcpuser", false), MeasureAsync("udpuser", true));
        foreach (var (name, ms) in new[] { ("TCP", both[0]), ("UDP", both[1]) })
        {
            double P(double p) => ms[(int)Math.Min(ms.Count - 1, ms.Count * p)];
            output.WriteLine($"{name}: {ms.Count}건 · p50 {P(0.5):0} · p95 {P(0.95):0} · p99 {P(0.99):0} · 최대 {ms[^1]:0}ms · 100ms 넘음 {ms.Count(m => m > 100) * 100.0 / ms.Count:0.0}%");
        }
    }

    /// <summary>잃은 TCP 조각의 재전송을 흉내 낸다: 확률로 200ms 멈추고 그 뒤의 바이트도 함께 늦는다.</summary>
    private sealed class StallTransport(int seed) : IWorldTransport
    {
        private readonly TcpWorldTransport _inner = new();
        private readonly Random _in = new(seed);
        private readonly Random _out = new(seed + 100);

        public double Loss { get; set; }

        public Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken) => _inner.ConnectAsync(endpoint, cancellationToken);

        public async Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            await StallAsync(_out, cancellationToken);
            await _inner.SendAsync(data, cancellationToken);
        }

        public async Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            var read = await _inner.ReceiveAsync(buffer, cancellationToken);
            await StallAsync(_in, cancellationToken);
            return read;
        }

        private Task StallAsync(Random random, CancellationToken cancellationToken) =>
            random.NextDouble() < Loss ? Task.Delay(200, cancellationToken) : Task.CompletedTask;

        public void Dispose() => _inner.Dispose();
    }

    [Fact]
    public void Older_values_never_overwrite_newer_ones()
    {
        var entities = new WorldEntities();
        entities.Reset(new ZoneInfo { Width = 128, Height = 128, TickRate = 20 });
        ushort Q(float v) => Q16.Encode(v, 0, 128);
        AoiUpdate Delta(uint tick, float? x = null, float? z = null, byte? yaw = null)
        {
            var u = new AoiUpdate { Tick = tick };
            u.Updates.Add(new EntityDelta { Id = 5, X = x is { } vx ? Q(vx) : null, Z = z is { } vz ? Q(vz) : null, Yaw = yaw });
            return u;
        }

        var appear = new AoiUpdate { Tick = 10 };
        appear.Appear.Add(new EntityState { Id = 5, X = Q(1), Z = Q(1), Kind = 1 });
        entities.Apply(appear);
        entities.Apply(Delta(13, x: 4));
        entities.Apply(Delta(12, x: 3, z: 9, yaw: 7)); // 늦게 왔다: X 는 옛것, Z · Yaw 는 새것
        Assert.True(entities.TryGet(5, out var e));
        Assert.Equal((4, 9, 7), ((int)MathF.Round(e.X), (int)MathF.Round(e.Z), e.Yaw));
        Assert.Equal(13u, e.LastTick);
        entities.Apply(Delta(9, z: 2)); // 나타나기 전의 값
        Assert.Equal(9, MathF.Round(e.Z));
    }

    [Fact]
    public void Repeated_or_late_acknowledgements_are_applied_once()
    {
        var movement = new MovementPredictor();
        movement.Reset(0, 0);
        var first = movement.Predict(1, 0);
        var second = movement.Predict(50, 0);
        movement.Acknowledge(second, 1, 0, corrected: true);
        movement.Acknowledge(second, 1, 0, corrected: true);
        movement.Acknowledge(first, 1, 0, corrected: true);
        Assert.Equal((1, 1f, 0), (movement.Corrections, movement.X, movement.Pending));
        movement.Acknowledge(movement.Predict(2, 0), 2, 0, corrected: false);
        Assert.Equal((2f, 0), (movement.ConfirmedX, movement.Pending));
    }

    private static int FreeUdpPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    /// <summary>클라이언트마다 소켓 하나로 서버에 잇는 UDP 중계기 — 양방향에 같은 손실을 준다.</summary>
    private sealed class LossyRelay : IDisposable
    {
        private readonly UdpClient _front = new(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly ConcurrentDictionary<IPEndPoint, UdpClient> _clients = new();
        private readonly IPEndPoint _server;
        private readonly Random _random = new(11);
        private int _lost;
        private int _passed;

        public LossyRelay(int serverPort)
        {
            _server = new IPEndPoint(IPAddress.Loopback, serverPort);
            IgnoreReset(_front);
            _ = PumpAsync(_front, async (data, from) =>
            {
                var up = _clients.GetOrAdd(from, key =>
                {
                    var client = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                    IgnoreReset(client);
                    _ = PumpAsync(client, (reply, _) => ForwardAsync(_front, reply, key));
                    return client;
                });
                await ForwardAsync(up, data, _server);
            });
        }

        public int Port => ((IPEndPoint)_front.Client.LocalEndPoint!).Port;

        public volatile bool Blocked;

        public double Loss { get; set; }

        public double Reorder { get; set; }

        public double Duplicate { get; set; }

        public int Lost => Volatile.Read(ref _lost);

        public int Passed => Volatile.Read(ref _passed);

        private double Roll()
        {
            lock (_random)
            {
                return _random.NextDouble();
            }
        }

        private Task ForwardAsync(UdpClient via, byte[] data, IPEndPoint to)
        {
            if (Blocked || Roll() < Loss)
            {
                Interlocked.Increment(ref _lost);
                return Task.CompletedTask;
            }

            Interlocked.Increment(ref _passed);
            if (Roll() < Reorder)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(120);
                    await SendAsync(via, data, to);
                });
                return Task.CompletedTask;
            }

            return Roll() < Duplicate ? Task.WhenAll(SendAsync(via, data, to), SendAsync(via, data, to)) : SendAsync(via, data, to);
        }

        private static async Task SendAsync(UdpClient via, byte[] data, IPEndPoint to)
        {
            try
            {
                await via.SendAsync(data, to);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or SocketException)
            {
            }
        }

        private static async Task PumpAsync(UdpClient socket, Func<byte[], IPEndPoint, Task> handle)
        {
            while (true)
            {
                try
                {
                    var received = await socket.ReceiveAsync();
                    await handle(received.Buffer, received.RemoteEndPoint);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (SocketException ex) when (ex.SocketErrorCode is SocketError.OperationAborted or SocketError.Interrupted)
                {
                    return;
                }
                catch (SocketException)
                {
                }
            }
        }

        private static void IgnoreReset(UdpClient socket)
        {
            if (OperatingSystem.IsWindows())
            {
                socket.Client.IOControl(unchecked((int)0x9800000C), [0], null);
            }
        }

        public void Dispose()
        {
            _front.Dispose();
            foreach (var client in _clients.Values)
            {
                client.Dispose();
            }
        }
    }
}
