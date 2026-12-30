using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Neo.World;
using Neo.World.Protocol;
using Neo.Tests.Shared;

namespace Neo.Framework.Tests;

/// <summary>
/// 존 서버 전송 (docs/MMORPG_SERVER_DESIGN.md §4.2) — 실제 Kestrel 에 원시 TCP · WebSocket 으로 붙는다.
/// 에코 · Ping 왕복, 조각난 / 붙어 온 프레임, 크기 초과 · 잘못된 프레임 끊기, 속도 제한, 송신 대기 상한, 서버 경로 할당 0, TLS.
/// </summary>
public sealed class WorldServerTests
{
    /// <summary>테스트 처리기: 받은 메시지를 그대로 돌려준다. <see cref="KickId"/> 는 세션을 끊는다.</summary>
    private sealed class EchoHandler : IWorldMessageHandler
    {
        public const ushort KickId = 0x7FFF;

        public void OnMessage(IWorldSession session, ushort messageId, ref WorldReader body)
        {
            if (messageId == KickId)
            {
                session.Close(WorldDisconnectReason.Kicked);
                return;
            }

            session.SendRaw(messageId, body.ReadBytes(body.Remaining));
        }
    }

    [Fact]
    public async Task Tcp_echo_and_ping_round_trip()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var client = await host.ConnectTcpAsync();

        await client.SendAsync(WorldProtocolTests.Encode(new Ping { ClientTime = 42 }));
        var pong = await client.ReadAsync<Pong>();
        Assert.Equal(42u, pong.ClientTime);

        var chat = WorldProtocolTests.Samples.Chat();
        await client.SendAsync(WorldProtocolTests.Encode(chat));
        var echoed = await client.ReadAsync<ChatMessage>();
        Assert.Equal((chat.Text, chat.From, chat.SpeakerId), (echoed.Text, echoed.From, echoed.SpeakerId));
        Assert.Equal(1, host.Server.SessionCount);
        Assert.Equal("tcp", Assert.Single(host.Server.Sessions).Transport);
    }

    [Fact]
    public async Task Tcp_frames_split_byte_by_byte_and_coalesced_in_one_write_are_processed()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var client = await host.ConnectTcpAsync();

        // 조각: 1바이트씩 보낸다
        foreach (var b in WorldProtocolTests.Encode(new Ping { ClientTime = 7 }))
        {
            await client.SendAsync([b]);
            await Task.Delay(2);
        }

        Assert.Equal(7u, (await client.ReadAsync<Pong>()).ClientTime);

        // 붙음: 프레임 세 개를 한 번에 쓴다 → 세 개 모두 처리, 응답은 한 배치로
        var three = WorldProtocolTests.Encode(new MoveInput { Seq = 1 })
            .Concat(WorldProtocolTests.Encode(new MoveInput { Seq = 2 }))
            .Concat(WorldProtocolTests.Encode(new MoveInput { Seq = 3 }))
            .ToArray();
        await client.SendAsync(three);
        Assert.Equal(1, (await client.ReadAsync<MoveInput>()).Seq);
        Assert.Equal(2, (await client.ReadAsync<MoveInput>()).Seq);
        Assert.Equal(3, (await client.ReadAsync<MoveInput>()).Seq);
    }

    [Fact]
    public async Task WebSocket_echo_and_ping_round_trip_with_the_same_frames()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{host.HttpPort}/world"), Timeout());

        // 바이너리 메시지 하나에 프레임 두 개
        var batch = WorldProtocolTests.Encode(new Ping { ClientTime = 9 }).Concat(WorldProtocolTests.Encode(new MoveInput { Seq = 77 })).ToArray();
        await ws.SendAsync(batch, WebSocketMessageType.Binary, true, Timeout());

        var frames = new List<(ushort Id, byte[] Body)>();
        while (frames.Count < 2)
        {
            frames.AddRange(await ReceiveFramesAsync(ws));
        }

        Assert.Equal(Pong.TypeId, frames[0].Id);
        Assert.Equal(9u, Decode<Pong>(frames[0].Body).ClientTime);
        Assert.Equal(77, Decode<MoveInput>(frames[1].Body).Seq);
        Assert.Equal("websocket", Assert.Single(host.Server.Sessions).Transport);

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, null, Timeout());
        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task WebSocket_close_delivers_the_last_messages_and_a_close_frame()
    {
        // 세션을 닫을 때 받기를 취소하면 WebSocket 이 끊겨(Abort) 마지막 메시지(Kicked · Transfer · Disconnect)가 가끔 사라졌다.
        // 응답과 닫기를 같은 배치로 일으켜 여러 번 되풀이한다 — 매번 Pong · Disconnect 뒤 닫기 프레임이 와야 한다.
        await using var host = await WorldTestHost.StartAsync();
        for (var i = 0; i < 30; i++)
        {
            using var ws = new ClientWebSocket();
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{host.HttpPort}/world"), Timeout());
            var batch = WorldProtocolTests.Encode(new Ping { ClientTime = (uint)i }).Concat(Raw(EchoHandler.KickId, [])).ToArray();
            await ws.SendAsync(batch, WebSocketMessageType.Binary, true, Timeout());

            var frames = new List<(ushort Id, byte[] Body)>();
            while (ws.State == WebSocketState.Open)
            {
                var received = await ReceiveFramesAsync(ws);
                frames.AddRange(received);
            }

            Assert.Equal([Pong.TypeId, Disconnect.TypeId], frames.Select(f => f.Id));
            Assert.Equal((byte)WorldDisconnectReason.Kicked, Decode<Disconnect>(frames[1].Body).Reason);
            Assert.Equal(WebSocketCloseStatus.PolicyViolation, ws.CloseStatus);
        }

        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task WebSocket_text_message_is_a_protocol_error()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{host.HttpPort}/world"), Timeout());
        await ws.SendAsync("hello"u8.ToArray(), WebSocketMessageType.Text, true, Timeout());

        var frames = await ReceiveFramesAsync(ws);
        Assert.Equal((byte)WorldDisconnectReason.ProtocolError, Decode<Disconnect>(Assert.Single(frames).Body).Reason);
        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task Oversize_frame_is_disconnected_before_the_body_arrives()
    {
        await using var host = await WorldTestHost.StartAsync(new() { ["Neo:World:MaxInboundFrameLength"] = "64" });
        using var client = await host.ConnectTcpAsync();

        await client.SendAsync([0x00, 0x01, 0x01, 0x00]); // 길이 256 — 본문은 보내지 않는다
        var disconnect = await client.ReadAsync<Disconnect>();
        Assert.Equal((byte)WorldDisconnectReason.FrameTooLarge, disconnect.Reason);
        Assert.Equal(-1, disconnect.RetryAfterMs);
        Assert.True(await client.IsClosedAsync());
        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task Malformed_frame_is_a_protocol_error()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var client = await host.ConnectTcpAsync();

        await client.SendAsync([0x01, 0x00, 0x00, 0x00]); // 길이 1
        Assert.Equal((byte)WorldDisconnectReason.ProtocolError, (await client.ReadAsync<Disconnect>()).Reason);
        Assert.True(await client.IsClosedAsync());
    }

    [Fact]
    public async Task Rate_limit_drops_excess_messages_and_then_disconnects()
    {
        await using var host = await WorldTestHost.StartAsync(new()
        {
            ["Neo:World:RateLimit:MessagesPerSecond"] = "1",
            ["Neo:World:RateLimit:MessageBurst"] = "5",
            ["Neo:World:RateLimit:MaxViolations"] = "3",
        });
        using var client = await host.ConnectTcpAsync();

        var burst = Enumerable.Range(1, 20).SelectMany(i => WorldProtocolTests.Encode(new MoveInput { Seq = (ushort)i })).ToArray();
        await client.SendAsync(burst);

        // 버킷 5개만 통과 → 4번째 위반에서 끊긴다
        for (var i = 1; i <= 5; i++)
        {
            Assert.Equal(i, (await client.ReadAsync<MoveInput>()).Seq);
        }

        Assert.Equal((byte)WorldDisconnectReason.RateLimited, (await client.ReadAsync<Disconnect>()).Reason);
        Assert.True(await client.IsClosedAsync());
    }

    [Fact]
    public async Task Handler_can_kick_and_sessions_are_removed()
    {
        await using var host = await WorldTestHost.StartAsync();
        using var client = await host.ConnectTcpAsync();
        await client.SendAsync(Raw(EchoHandler.KickId, []));

        Assert.Equal((byte)WorldDisconnectReason.Kicked, (await client.ReadAsync<Disconnect>()).Reason);
        Assert.True(await client.IsClosedAsync());
        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task Client_disconnect_removes_the_session()
    {
        await using var host = await WorldTestHost.StartAsync();
        var client = await host.ConnectTcpAsync();
        await client.SendAsync(WorldProtocolTests.Encode(new Ping()));
        await client.ReadAsync<Pong>();
        await host.WaitForSessionsAsync(1);

        client.Dispose();
        await host.WaitForSessionsAsync(0);
    }

    [Fact]
    public async Task Tcp_over_tls_works_with_the_same_handler()
    {
        using var certificate = SelfSigned();
        await using var host = await WorldTestHost.StartAsync(tls: certificate);

        using var tcp = new TcpClient();
        await tcp.ConnectAsync(IPAddress.Loopback, host.TcpPort);
        await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
        await ssl.AuthenticateAsClientAsync("localhost");

        await ssl.WriteAsync(WorldProtocolTests.Encode(new Ping { ClientTime = 5 }));
        var header = new byte[4];
        await ssl.ReadExactlyAsync(header);
        var body = new byte[BinaryPrimitives.ReadUInt16LittleEndian(header) - 2];
        await ssl.ReadExactlyAsync(body);
        Assert.Equal(Pong.TypeId, BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2)));
        Assert.Equal(5u, Decode<Pong>(body).ClientTime);
    }

    /// <summary>PFX 에 든 중간 인증서를 함께 보낸다 (공인 인증서는 이것이 없으면 클라이언트가 발급자를 찾지 못한다).</summary>
    [Fact]
    public async Task Tls_sends_the_intermediate_certificates_in_the_pfx()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows 는 중간 인증서를 사용자 인증서 저장소에 넣는다 — 개발 PC 를 건드리지 않게 Linux(CI)에서만
        }

        var now = DateTimeOffset.UtcNow;
        using var rootKey = RSA.Create(2048);
        using var middleKey = RSA.Create(2048);
        using var leafKey = RSA.Create(2048);
        CertificateRequest Request(string name, RSA key, bool ca)
        {
            var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, false, 0, true));
            return request;
        }

        using var root = Request("CN=neo-root", rootKey, true).CreateSelfSigned(now.AddMinutes(-5), now.AddHours(3));
        using var middleOnly = Request("CN=neo-middle", middleKey, true).Create(root, now.AddMinutes(-5), now.AddHours(2), [1, 2]);
        using var middle = middleOnly.CopyWithPrivateKey(middleKey);
        using var leafOnly = Request("CN=localhost", leafKey, false).Create(middle, now.AddMinutes(-5), now.AddHours(1), [3, 4]);
        using var leaf = leafOnly.CopyWithPrivateKey(leafKey);
        var pfx = Path.Combine(Path.GetTempPath(), $"neo-world-{Guid.NewGuid():N}.pfx");
        await File.WriteAllBytesAsync(pfx, new X509Certificate2Collection { leaf, middleOnly }.Export(X509ContentType.Pfx, "pw")!);
        try
        {
            await using var host = await WorldTestHost.StartAsync(new Dictionary<string, string?>
            {
                ["Neo:World:TlsCertificatePath"] = pfx,
                ["Neo:World:TlsCertificatePassword"] = "pw",
            });
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, host.TcpPort);
            List<string> sent = [];
            await using var ssl = new SslStream(tcp.GetStream(), false, (_, _, chain, _) =>
            {
                sent.AddRange(chain!.ChainPolicy.ExtraStore.Select(c => c.Subject));
                return true;
            });
            await ssl.AuthenticateAsClientAsync("localhost");
            Assert.Contains("CN=neo-middle", sent);
        }
        finally
        {
            File.Delete(pfx);
        }
    }

    /// <summary>TLS 를 켠 존 포트를 HTTPS 리디렉션이 웹 포트로 알면, 같은 프로세스의 게이트웨이 API 가 모두 존 포트로 간다.</summary>
    [Fact]
    public async Task Tls_on_the_world_port_does_not_redirect_http_requests_to_it()
    {
        var pfx = Path.Combine(Path.GetTempPath(), $"neo-world-{Guid.NewGuid():N}.pfx");
        using (var certificate = SelfSigned())
        {
            await File.WriteAllBytesAsync(pfx, certificate.Export(X509ContentType.Pfx, "pw"));
        }

        try
        {
            var (httpPort, tcpPort) = (FreePorts.Tcp(), FreePorts.Tcp());
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls($"http://127.0.0.1:{httpPort}");
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Neo:World:TcpAddress"] = "127.0.0.1",
                ["Neo:World:TcpPort"] = tcpPort.ToString(),
                ["Neo:World:TlsCertificatePath"] = pfx,
                ["Neo:World:TlsCertificatePassword"] = "pw",
            });
            builder.Services.AddNeoWorld(builder.Configuration).UseHandler<EchoHandler>();
            await using var app = builder.Build();
            app.UseHttpsRedirection();
            app.MapGet("/api", () => "ok");
            await app.StartAsync();

            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            Assert.Equal("ok", await http.GetStringAsync($"http://127.0.0.1:{httpPort}/api"));
        }
        finally
        {
            File.Delete(pfx);
        }
    }

    /// <summary>.NET 컨테이너 이미지는 주소를 ASPNETCORE_HTTP_PORTS 로 준다. 월드 TCP 포트를 열어도 그 웹 포트가 열려야 한다.</summary>
    [Fact]
    public async Task Http_ports_setting_stays_open_next_to_the_world_port()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // 모든 주소에서 듣는 설정이라 개발 PC 에서는 방화벽 창이 뜬다 — Linux(CI)에서만
        }

        var (httpPort, tcpPort) = (FreePorts.Tcp(), FreePorts.Tcp());
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseSetting("http_ports", httpPort.ToString());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Neo:World:TcpAddress"] = "127.0.0.1",
            ["Neo:World:TcpPort"] = tcpPort.ToString(),
        });
        builder.Services.AddNeoWorld(builder.Configuration).UseHandler<EchoHandler>();
        await using var app = builder.Build();
        app.MapGet("/api", () => "ok");
        await app.StartAsync();

        using var http = new HttpClient();
        Assert.Equal("ok", await http.GetStringAsync($"http://127.0.0.1:{httpPort}/api"));
    }

    [Fact]
    public void Outbound_buffer_rejects_writes_past_the_pending_limit()
    {
        using var buffer = new OutboundBuffer(limit: 100);
        var move = new MoveInput(); // 프레임 12바이트
        for (var i = 0; i < 8; i++)
        {
            Assert.True(buffer.TryWrite(move));
        }

        Assert.False(buffer.TryWrite(move)); // 96 + 12 > 100
        var taken = buffer.Take();
        Assert.Equal(96, taken.Length);
        Assert.False(buffer.TryWrite(move)); // 보내는 중인 바이트도 센다
        buffer.Complete();
        Assert.True(buffer.TryWrite(move));
    }

    [Fact]
    public void Server_receive_and_send_path_does_not_allocate()
    {
        using var provider = TestServices(new Dictionary<string, string?> { ["Neo:World:RateLimit:Enabled"] = "false" });
        var server = provider.GetRequiredService<WorldServer>();
        using var session = new NullTransportSession(server);
        var handler = (CountingHandler)provider.GetRequiredService<IWorldMessageHandler>();

        // 프레임 100개: MoveInput 과 Ping 을 번갈아, 세그먼트 경계에 걸치게
        var frames = Enumerable.Range(0, 100)
            .SelectMany(i => i % 2 == 0 ? WorldProtocolTests.Encode(new MoveInput { Seq = (ushort)i }) : WorldProtocolTests.Encode(new Ping { ClientTime = (uint)i }))
            .ToArray();
        var sequence = WorldProtocolTests.Segments(frames.Chunk(50).ToArray());
        var snapshot = WorldProtocolTests.Samples.EntitySnapshot(count: 30);

        void Run()
        {
            for (var round = 0; round < 20; round++)
            {
                var buffer = sequence;
                Assert.Null(session.ProcessFrames(ref buffer));
                session.Send(snapshot);
                session.Drain();
            }
        }

        Run();
        Assert.Equal(0, Allocations.OnFreshThread(Run));
        Assert.Equal(50 * 40, handler.Moves);
        Assert.Equal(98, handler.LastMove.Seq);
        Assert.Equal(0, session.PendingOutboundBytes);
    }

    // ── 도우미 ───────────────────────────────────────────────────────────

    private sealed class CountingHandler : IWorldMessageHandler
    {
        public readonly MoveInput LastMove = new();
        public int Moves;

        public void OnMessage(IWorldSession session, ushort messageId, ref WorldReader body)
        {
            if (messageId == MoveInput.TypeId)
            {
                LastMove.Read(ref body);
                Moves++;
            }
        }
    }

    /// <summary>전송 없이 세션 경로만 (보낼 바이트는 버린다).</summary>
    private sealed class NullTransportSession(WorldServer server) : WorldSession(server, null)
    {
        public override string Transport => "test";

        /// <summary>전송이 바로 끝나므로 Flush 가 동기로 끝난다 (비동기 상태 기계도 할당되지 않는다).</summary>
        public void Drain() => Flush();

        protected override ValueTask WriteAsync(ReadOnlyMemory<byte> data) => ValueTask.CompletedTask;

        protected override Task CloseTransportAsync(WorldDisconnectReason reason) => Task.CompletedTask;

        protected override void Abort()
        {
        }
    }

    private static ServiceProvider TestServices(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddSingleton<IHostApplicationLifetime>(new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance));
        services.AddNeoWorld(configuration).UseHandler<CountingHandler>();
        return services.BuildServiceProvider();
    }

    private static T Decode<T>(byte[] body) where T : IWorldMessage, new()
    {
        var message = new T();
        var reader = new WorldReader(body);
        message.Read(ref reader);
        reader.EnsureEnd();
        return message;
    }

    private static byte[] Raw(ushort id, byte[] body)
    {
        var frame = new byte[WorldFrame.HeaderSize + body.Length];
        WorldFrame.WriteRaw(frame, id, body);
        return frame;
    }

    private static async Task<List<(ushort Id, byte[] Body)>> ReceiveFramesAsync(ClientWebSocket ws)
    {
        var buffer = new ArrayBufferWriter<byte>();
        WebSocketReceiveResult result;
        do
        {
            var memory = buffer.GetMemory(4096);
            var segment = System.Runtime.InteropServices.MemoryMarshal.TryGetArray<byte>(memory, out var array) ? array : throw new InvalidOperationException();
            result = await ws.ReceiveAsync(segment, Timeout());
            buffer.Advance(result.Count);
        }
        while (!result.EndOfMessage);

        var frames = new List<(ushort, byte[])>();
        var span = buffer.WrittenSpan;
        while (WorldFrame.TryRead(ref span, WorldFrame.MaxLength, out var id, out var body, out _))
        {
            frames.Add((id, body.ToArray()));
        }

        Assert.True(span.IsEmpty, "WebSocket 메시지는 프레임 경계에서 끝나야 합니다.");
        return frames;
    }

    private static CancellationToken Timeout() => new CancellationTokenSource(TimeSpan.FromSeconds(10)).Token;

    private static X509Certificate2 SelfSigned()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>실제 Kestrel: HTTP(WebSocket) 포트 + 원시 TCP 포트 (설정 Neo:World:TcpPort 로).</summary>
    private sealed class WorldTestHost : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private WorldTestHost(WebApplication app, int httpPort, int tcpPort)
        {
            _app = app;
            HttpPort = httpPort;
            TcpPort = tcpPort;
            Server = app.Services.GetRequiredService<WorldServer>();
        }

        public int HttpPort { get; }

        public int TcpPort { get; }

        public WorldServer Server { get; }

        public static async Task<WorldTestHost> StartAsync(Dictionary<string, string?>? settings = null, X509Certificate2? tls = null)
        {
            var httpPort = FreePorts.Tcp();
            var tcpPort = FreePorts.Tcp();
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Neo:World:TcpAddress"] = "127.0.0.1",
                ["Neo:World:TcpPort"] = tls is null ? tcpPort.ToString() : "0",
            });
            if (settings is not null)
            {
                builder.Configuration.AddInMemoryCollection(settings);
            }

            builder.Services.AddNeoWorld(builder.Configuration).UseHandler<EchoHandler>();
            builder.WebHost.ConfigureKestrel(k =>
            {
                k.Listen(IPAddress.Loopback, httpPort);
                if (tls is not null)
                {
                    // 코드로 여는 방법 + TLS (설정의 Neo:World:TlsCertificatePath 와 같은 경로)
                    k.Listen(IPAddress.Loopback, tcpPort, o => o.UseNeoWorld(tls));
                }
            });

            var app = builder.Build();
            app.UseNeoWorld();
            await app.StartAsync();
            return new WorldTestHost(app, httpPort, tcpPort);
        }

        public async Task<TestClient> ConnectTcpAsync()
        {
            var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(IPAddress.Loopback, TcpPort);
            return new TestClient(tcp);
        }

        public async Task WaitForSessionsAsync(int count)
        {
            var until = DateTime.UtcNow.AddSeconds(10);
            while (Server.SessionCount != count)
            {
                Assert.True(DateTime.UtcNow < until, $"세션 수가 {count} 가 되지 않았습니다 (지금 {Server.SessionCount}).");
                await Task.Delay(10);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    private sealed class TestClient(TcpClient tcp) : IDisposable
    {
        private readonly NetworkStream _stream = tcp.GetStream();

        public Task SendAsync(byte[] bytes) => _stream.WriteAsync(bytes, Timeout()).AsTask();

        public async Task<T> ReadAsync<T>() where T : IWorldMessage, new()
        {
            var header = new byte[4];
            await _stream.ReadExactlyAsync(header, Timeout());
            var id = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(2));
            var body = new byte[BinaryPrimitives.ReadUInt16LittleEndian(header) - 2];
            await _stream.ReadExactlyAsync(body, Timeout());
            var expected = new T().MessageId;
            Assert.True(id == expected, $"메시지 0x{expected:X4} 를 기대했는데 0x{id:X4} 를 받았습니다.");
            return Decode<T>(body);
        }

        /// <summary>서버가 연결을 닫았는지 (더 읽을 것 없이 EOF).</summary>
        public async Task<bool> IsClosedAsync()
        {
            try
            {
                return await _stream.ReadAsync(new byte[1], Timeout()) == 0;
            }
            catch (IOException)
            {
                return true;
            }
        }

        public void Dispose() => tcp.Dispose();
    }
}
