using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.World;
using Neo.World.Chat;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>
/// 존 서버 끝까지 (M2): 실제 Kestrel + 틱 워커에 원시 TCP 둘 · WebSocket 하나가 개발용 티켓으로 같은 존에 들어가
/// 서로 보이고(Appear), 한 명이 움직이면 나머지가 델타를 받는다. 입장 거절 코드도 확인한다.
/// </summary>
public sealed class WorldZoneEndToEndTests
{
    [Fact]
    public async Task Clients_on_tcp_and_websocket_see_each_other_move()
    {
        await using var host = await ZoneHost.StartAsync();
        await using var a = await host.ConnectTcpAsync();
        await using var b = await host.ConnectTcpAsync();
        await using var c = await host.ConnectWebSocketAsync();

        var ids = new Dictionary<ZoneClient, uint>();
        foreach (var client in new[] { a, b, c })
        {
            await client.SendAsync(new Enter { Ticket = "dev:1:1", SchemaHash = WorldProtocolInfo.SchemaHash });
            var result = await client.WaitForAsync<EnterResult>(_ => true);
            Assert.True(result.Ok, $"입장 실패 코드 {result.Code}");
            var info = await client.WaitForAsync<ZoneInfo>(_ => true);
            Assert.Equal(1, info.MapId);
            Assert.Equal(128, info.Width);
            ids[client] = result.EntityId;
        }

        // 모두 같은 곳에 나타났다 — 서로 보인다
        foreach (var observer in new[] { a, b, c })
        {
            foreach (var other in ids.Where(kv => kv.Key != observer).Select(kv => kv.Value))
            {
                await observer.WaitForAsync<AoiUpdate>(u => u.Appear.Any(e => e.Id == other));
            }
        }

        // A 가 동쪽으로 걷는다 — 확인을 받고, B(TCP) 와 C(WebSocket) 는 바뀐 X 를 받는다
        var spawn = (await a.WaitForAsync<EnterResult>(_ => true)).Spawn;
        var x = Q16.Decode(spawn.X, 0, 128);
        for (ushort seq = 1; seq <= 5; seq++)
        {
            x += 0.3f;
            await a.SendAsync(new MoveInput { Seq = seq, X = Q16.Encode(x, 0, 128), Z = spawn.Z, Yaw = 64 });
            await Task.Delay(60);
        }

        var ack = await a.WaitForAsync<MoveAck>(m => m.Seq == 5);
        Assert.False(ack.Corrected);
        var expected = Q16.Encode(x, 0, 128);
        foreach (var observer in new[] { b, c })
        {
            var delta = await observer.WaitForAsync<AoiUpdate>(u => u.Updates.Any(d => d.Id == ids[a] && d.X == expected));
            Assert.Null(delta.Updates.First(d => d.Id == ids[a] && d.X == expected).Z); // Z 는 그대로 — 보내지 않는다
        }

        // C 가 나가면 A · B 에게서 사라진다
        await c.DisposeAsync();
        await a.WaitForAsync<AoiUpdate>(u => u.Disappear.Contains(ids[c]));
        await b.WaitForAsync<AoiUpdate>(u => u.Disappear.Contains(ids[c]));
        var zone = Assert.Single(host.Zones.Zones);
        await WaitUntilAsync(() => zone.PlayerCount == 2);
    }

    [Theory]
    [InlineData("dev:1:1", 0u, EnterResultCodes.SchemaMismatch)]
    [InlineData("guest", null, EnterResultCodes.InvalidTicket)]
    [InlineData("dev:9:1", null, EnterResultCodes.UnknownZone)]
    public async Task Enter_is_rejected_with_a_reason(string ticket, uint? schemaHash, byte code)
    {
        await using var host = await ZoneHost.StartAsync();
        await using var client = await host.ConnectTcpAsync();
        await client.SendAsync(new Enter { Ticket = ticket, SchemaHash = schemaHash ?? WorldProtocolInfo.SchemaHash });
        var result = await client.WaitForAsync<EnterResult>(_ => true);
        Assert.False(result.Ok);
        Assert.Equal(code, result.Code);
    }

    [Fact]
    public async Task Chat_goes_through_length_check_and_filter_and_reaches_nearby_players()
    {
        await using var host = await ZoneHost.StartAsync(settings: new() { ["Neo:World:Chat:MaxLength"] = "10", ["Neo:World:Chat:Burst"] = "20" }, world: w => w.UseChatFilter<TestChatFilter>());
        await using var a = await EnterDevAsync(host);
        await using var b = await EnterDevAsync(host);

        await a.SendAsync(new ChatSend { Channel = ChatChannels.Say, Text = "  안녕  " });
        foreach (var client in new[] { a, b })
        {
            var said = await client.WaitForAsync<ChatMessage>(m => m.Text == "안녕"); // 앞뒤 공백은 뺀다
            Assert.Equal(ChatChannels.Say, said.Channel);
            Assert.StartsWith("Player", said.From); // 개발용 티켓 세션은 캐릭터 이름이 없다
        }

        await a.SendAsync(new ChatSend { Channel = ChatChannels.Zone, Text = "나쁜 말" });
        await b.WaitForAsync<ChatMessage>(m => m.Text == "** 말" && m.Channel == ChatChannels.Zone); // 필터가 가린 본문

        async Task Rejected(ChatSend send, byte code)
        {
            await a.SendAsync(send);
            await a.WaitForAsync<ChatResult>(r => r.Code == code && r.Channel == send.Channel);
        }

        await Rejected(new ChatSend { Channel = ChatChannels.Say, Text = "금칙어" }, ChatResultCodes.Blocked);
        await Rejected(new ChatSend { Channel = ChatChannels.Say, Text = "열한 글자가 넘는 문장" }, ChatResultCodes.TooLong);
        await Rejected(new ChatSend { Channel = ChatChannels.Say, Text = "   " }, ChatResultCodes.Empty);
        await Rejected(new ChatSend { Channel = ChatChannels.Party, Text = "파티" }, ChatResultCodes.NoParty); // 개발용 티켓 세션은 파티가 없다
        await Rejected(new ChatSend { Channel = 9, Text = "모르는 채널" }, ChatResultCodes.Unsupported);
        await Rejected(new ChatSend { Channel = ChatChannels.Whisper, Target = "없는사람", Text = "귓" }, ChatResultCodes.TargetNotFound);
        await a.SendAsync(new ChatSend { Channel = ChatChannels.Say, Text = "끝" });
        await b.WaitForAsync<ChatMessage>(m => m.Text == "끝"); // 거절된 것들보다 뒤에 보냈다
        Assert.DoesNotContain(b.Received.OfType<ChatMessage>(), m => m.Text is "금칙어" or "파티" or "귓");
    }

    [Fact]
    public async Task Chat_is_rate_limited_per_session()
    {
        await using var host = await ZoneHost.StartAsync(settings: new() { ["Neo:World:Chat:Burst"] = "3", ["Neo:World:Chat:MessagesPerSecond"] = "0.01" });
        await using var a = await EnterDevAsync(host);
        await using var b = await EnterDevAsync(host);
        for (var i = 1; i <= 4; i++)
        {
            await a.SendAsync(new ChatSend { Channel = ChatChannels.Say, Text = $"a{i}" });
        }

        await a.WaitForAsync<ChatResult>(r => r.Code == ChatResultCodes.RateLimited);
        await a.WaitForAsync<ChatMessage>(m => m.Text == "a3");
        Assert.DoesNotContain(a.Received.OfType<ChatMessage>(), m => m.Text == "a4");

        // 다른 세션은 따로 센다
        await b.SendAsync(new ChatSend { Channel = ChatChannels.Say, Text = "b1" });
        await a.WaitForAsync<ChatMessage>(m => m.Text == "b1");
    }

    private static async Task<ZoneClient> EnterDevAsync(ZoneHost host)
    {
        var client = await host.ConnectTcpAsync();
        await client.SendAsync(new Enter { Ticket = "dev:1:1", SchemaHash = WorldProtocolInfo.SchemaHash });
        Assert.True((await client.WaitForAsync<EnterResult>(_ => true)).Ok);
        return client;
    }

    private sealed class TestChatFilter : IChatFilter
    {
        public string? Filter(in ChatFilterContext context)
            => context.Text.Contains("금칙", StringComparison.Ordinal) ? null : context.Text.Replace("나쁜", "**", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Dev_tickets_are_refused_when_not_enabled()
    {
        await using var host = await ZoneHost.StartAsync(allowDevTickets: false);
        await using var client = await host.ConnectTcpAsync();
        await client.SendAsync(new Enter { Ticket = "dev:1:1", SchemaHash = WorldProtocolInfo.SchemaHash });
        Assert.Equal(EnterResultCodes.InvalidTicket, (await client.WaitForAsync<EnterResult>(_ => true)).Code);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "조건이 10초 안에 맞지 않았습니다.");
            await Task.Delay(10);
        }
    }

    private static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private sealed class ZoneHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private ZoneHost(WebApplication app, int httpPort, int tcpPort)
        {
            _app = app;
            HttpPort = httpPort;
            TcpPort = tcpPort;
            Zones = app.Services.GetRequiredService<WorldZones>();
        }

        public int HttpPort { get; }

        public int TcpPort { get; }

        public WorldZones Zones { get; }

        public static async Task<ZoneHost> StartAsync(bool allowDevTickets = true, Dictionary<string, string?>? settings = null, Action<WorldBuilder>? world = null)
        {
            var httpPort = FreePort();
            var tcpPort = FreePort();
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Neo:World:TcpAddress"] = "127.0.0.1",
                ["Neo:World:TcpPort"] = tcpPort.ToString(),
                ["Neo:World:Workers"] = "2",
                ["Neo:World:AllowDevTickets"] = allowDevTickets ? "true" : "false",
                ["Neo:World:Zones:0:MapId"] = "1",
                ["Neo:World:Zones:0:Name"] = "시작 마을",
                ["Neo:World:Zones:0:Width"] = "128",
                ["Neo:World:Zones:0:Height"] = "128",
                ["Neo:World:Zones:0:Npcs"] = "0",
            });
            builder.Configuration.AddInMemoryCollection(settings ?? []);
            var worldBuilder = builder.Services.AddNeoWorld(builder.Configuration).AddZones();
            world?.Invoke(worldBuilder);
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, httpPort));

            var app = builder.Build();
            app.UseNeoWorld();
            await app.StartAsync();
            return new ZoneHost(app, httpPort, tcpPort);
        }

        public async Task<ZoneClient> ConnectTcpAsync()
        {
            var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(IPAddress.Loopback, TcpPort);
            return new TcpZoneClient(tcp);
        }

        public async Task<ZoneClient> ConnectWebSocketAsync()
        {
            var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{HttpPort}/world"), Timeout());
            return new WebSocketZoneClient(ws);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private static int FreePort()
        {
            using var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
    }

    /// <summary>받은 메시지를 모두 쌓아 두고, 조건에 맞는 것을 기다린다 (이미 받은 것도 본다).</summary>
    private abstract class ZoneClient : IAsyncDisposable
    {
        private readonly List<IWorldMessage> _received = [];
        private readonly Channel<IWorldMessage> _incoming = Channel.CreateUnbounded<IWorldMessage>();
        private readonly CancellationTokenSource _stop = new();
        private Task? _reader;
        private int _disposed;

        protected CancellationToken Stopping => _stop.Token;

        protected void StartReading() => _reader = Task.Run(async () =>
        {
            try
            {
                await ReadLoopAsync();
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
            }
            catch (IOException)
            {
            }
            catch (WebSocketException)
            {
            }
            finally
            {
                _incoming.Writer.TryComplete();
            }
        });

        protected abstract Task ReadLoopAsync();

        protected abstract Task SendBytesAsync(byte[] frame);

        protected abstract ValueTask CloseAsync();

        public Task SendAsync<T>(T message) where T : IWorldMessage
        {
            var frame = new byte[WorldFrame.HeaderSize + message.GetSize()];
            WorldFrame.Write(frame, message);
            return SendBytesAsync(frame);
        }

        /// <summary>지금까지 받은 메시지 전부 (아직 기다리지 않은 것 포함).</summary>
        public IReadOnlyList<IWorldMessage> Received
        {
            get
            {
                while (_incoming.Reader.TryRead(out var message))
                {
                    _received.Add(message);
                }

                return _received;
            }
        }

        public async Task<T> WaitForAsync<T>(Func<T, bool> match) where T : IWorldMessage
        {
            var found = _received.OfType<T>().FirstOrDefault(match);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (found is null)
            {
                IWorldMessage next;
                try
                {
                    next = await _incoming.Reader.ReadAsync(timeout.Token);
                }
                catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
                {
                    throw new Xunit.Sdk.XunitException($"{typeof(T).Name} 를 받지 못했습니다 (받은 것: {string.Join(", ", _received.Select(m => m.GetType().Name))}).");
                }

                _received.Add(next);
                if (next is T t && match(t))
                {
                    found = t;
                }
            }

            return found;
        }

        protected void OnFrames(ref ReadOnlySpan<byte> span)
        {
            while (WorldFrame.TryRead(ref span, WorldFrame.MaxLength, out var id, out var body, out _))
            {
                IWorldMessage message = id switch
                {
                    EnterResult.TypeId => new EnterResult(),
                    ZoneInfo.TypeId => new ZoneInfo(),
                    MoveAck.TypeId => new MoveAck(),
                    AoiUpdate.TypeId => new AoiUpdate(),
                    Pong.TypeId => new Pong(),
                    Disconnect.TypeId => new Disconnect(),
                    ChatMessage.TypeId => new ChatMessage(),
                    ChatResult.TypeId => new ChatResult(),
                    Vitals.TypeId => new Vitals(),
                    _ => throw new InvalidOperationException($"모르는 메시지 0x{id:X4}"),
                };
                var reader = new WorldReader(body);
                message.Read(ref reader);
                reader.EnsureEnd();
                _incoming.Writer.TryWrite(message);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            await _stop.CancelAsync();
            await CloseAsync();
            if (_reader is not null)
            {
                await _reader;
            }

            _stop.Dispose();
        }
    }

    private sealed class TcpZoneClient : ZoneClient
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;

        public TcpZoneClient(TcpClient tcp)
        {
            _tcp = tcp;
            _stream = tcp.GetStream();
            StartReading();
        }

        protected override async Task ReadLoopAsync()
        {
            var buffer = new byte[64 * 1024];
            var filled = 0;
            while (true)
            {
                var read = await _stream.ReadAsync(buffer.AsMemory(filled), Stopping);
                if (read == 0)
                {
                    return;
                }

                filled += read;
                var consumed = Parse(buffer.AsSpan(0, filled));
                buffer.AsSpan(consumed, filled - consumed).CopyTo(buffer);
                filled -= consumed;
            }
        }

        private int Parse(Span<byte> data)
        {
            ReadOnlySpan<byte> span = data;
            OnFrames(ref span);
            return data.Length - span.Length;
        }

        protected override Task SendBytesAsync(byte[] frame) => _stream.WriteAsync(frame, Timeout()).AsTask();

        protected override ValueTask CloseAsync()
        {
            _tcp.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class WebSocketZoneClient : ZoneClient
    {
        private readonly ClientWebSocket _ws;

        public WebSocketZoneClient(ClientWebSocket ws)
        {
            _ws = ws;
            StartReading();
        }

        protected override async Task ReadLoopAsync()
        {
            var buffer = new ArrayBufferWriter<byte>();
            while (true)
            {
                buffer.ResetWrittenCount();
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await _ws.ReceiveAsync(buffer.GetMemory(4096), Stopping);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    buffer.Advance(result.Count);
                }
                while (!result.EndOfMessage);

                var span = buffer.WrittenSpan;
                OnFrames(ref span);
                Assert.True(span.IsEmpty, "WebSocket 메시지는 프레임 경계에서 끝나야 합니다.");
            }
        }

        protected override Task SendBytesAsync(byte[] frame) => _ws.SendAsync(frame, WebSocketMessageType.Binary, true, Timeout());

        protected override async ValueTask CloseAsync()
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
            }

            _ws.Abort();
            _ws.Dispose();
        }
    }
}
