using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Neo.Client.World;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.Client.Tests;

/// <summary>
/// 존 서버 TCP 의 TLS (docs/MMORPG_SERVER_DESIGN.md §4.2): 서버가 인증서를 가지면 SDK 가 입장 · 존 이동 · 재접속을 모두 TLS 로 하고,
/// 믿을 수 없는 인증서 · 평문 서버(RequireTls)에는 붙지 않는다.
/// </summary>
public sealed class WorldTlsClientTests : IAsyncDisposable
{
    private readonly WorldTestHost _host = new();
    private readonly string _pfx = Path.Combine(Path.GetTempPath(), $"neo-world-tls-{Guid.NewGuid():N}.pfx");
    private readonly string _fingerprint;

    public WorldTlsClientTests()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=zone.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        File.WriteAllBytes(_pfx, certificate.Export(X509ContentType.Pfx, "pw"));
        _fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        File.Delete(_pfx);
    }

    private Task StartTlsZoneAsync(string id, ushort[] maps, (ushort, ZoneExit)[]? exits = null, int udpPort = 0) =>
        _host.StartZoneAsync(id, maps, exits: exits, world: o =>
        {
            o.TlsCertificatePath = _pfx;
            o.TlsCertificatePassword = "pw";
            o.Udp.Port = udpPort;
        });

    private async Task<ApiResult<WorldConnection>> EnterAsync(string user, Action<WorldConnectionOptions>? options = null)
    {
        var (_, world) = await _host.SignInAsync(user, options);
        var character = await world.CreateCharacterAsync(user);
        Assert.True(character.IsSuccess, character.Error?.ToString());
        return await world.EnterAsync(character.Value.Id);
    }

    [Fact]
    public async Task Enter_udp_and_transfer_run_over_tls()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 2, TargetX = 10, TargetZ = 20 };
        await StartTlsZoneAsync("zone-a", [1], [(1, exit)], FreeUdpPort());
        await StartTlsZoneAsync("zone-b", [2]);
        await _host.StartGatewayAsync();

        // 지문은 openssl 이 보여 주는 꼴(AB:CD:…)로도 받는다. RequireTls — 평문이면 입장 · 존 이동이 실패한다
        var colons = string.Join(":", _fingerprint.Chunk(2).Select(c => new string(c))).ToLowerInvariant();
        var entered = await EnterAsync("alice", o => (o.RequireTls, o.TlsPinnedCertificates) = (true, [colons]));
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        await using var alice = entered.Value;
        await _host.WaitUntilAsync(() => alice.IsUdpActive); // 키를 TLS 로 받아 UDP 채널이 열린다

        _host.Read(() => alice.Move(64.3f, 64));
        await _host.WaitUntilAsync(() => alice.Transfers == 1 && alice.State == WorldConnectionState.Entered);
        Assert.Equal((ushort?)2, _host.Read(() => alice.Zone?.MapId));
        Assert.Equal(0, alice.Reconnects); // Transfer 의 tls 로 바로 (게이트웨이를 다시 거치지 않고)
    }

    [Fact]
    public async Task Reconnect_after_a_drop_uses_tls_again()
    {
        await StartTlsZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        var transports = new List<IWorldTransport>();
        var endpoints = new List<WorldEndpoint>();
        var entered = await EnterAsync("bobby", o => o.TransportFactory = endpoint =>
        {
            endpoints.Add(endpoint);
            transports.Add(new TcpWorldTransport([_fingerprint]));
            return transports[^1];
        });
        Assert.True(entered.IsSuccess, entered.Error?.ToString());
        await using var bobby = entered.Value;
        var id = bobby.EntityId;

        transports[0].Dispose();
        await _host.WaitUntilAsync(() => bobby.Reconnects == 1 && bobby.State == WorldConnectionState.Entered);
        Assert.Equal(id, bobby.EntityId);
        Assert.True(endpoints.Count >= 2);
        Assert.All(endpoints, e => Assert.True(e.Tls));
    }

    [Fact]
    public async Task Untrusted_or_unexpected_certificates_are_refused()
    {
        await StartTlsZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();

        var untrusted = await EnterAsync("carol"); // 자체 서명 — 운영체제가 믿지 않는다
        Assert.Equal(WorldErrorCodes.TlsFailed, untrusted.Error?.Code);

        var otherPin = await EnterAsync("david", o => o.TlsPinnedCertificates = [new string('0', 64)]);
        Assert.Equal(WorldErrorCodes.TlsFailed, otherPin.Error?.Code);
        Assert.Equal(0, _host.Host("zone-a").PlayerCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Require_tls_refuses_plaintext_servers(bool webSocket)
    {
        await _host.StartZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        var refused = await EnterAsync("erica", o => (o.RequireTls, o.PreferWebSocket) = (true, webSocket));
        Assert.Equal(WorldErrorCodes.TlsFailed, refused.Error?.Code);
        Assert.Equal(0, _host.Host("zone-a").PlayerCount);
    }

    [Fact]
    public async Task Tls_port_does_not_answer_plaintext()
    {
        await StartTlsZoneAsync("zone-a", [1]);
        await _host.StartGatewayAsync();
        var plain = await EnterAsync("frank", o => o.TransportFactory = _ => new PlainTransport());
        Assert.True(plain.IsFailure);
        Assert.Equal(0, _host.Host("zone-a").PlayerCount);
    }

    [Fact]
    public async Task Handshake_stops_when_cancelled()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0); // 받기만 하고 TLS 에 답하지 않는 서버
        silent.Start();
        using var transport = new TcpWorldTransport();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var endpoint = new WorldEndpoint("127.0.0.1", ((IPEndPoint)silent.LocalEndpoint).Port, null, tls: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transport.ConnectAsync(endpoint, timeout.Token).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    /// <summary>localhost 는 보통 ::1 과 127.0.0.1 이다 — 어느 쪽에서만 듣는 서버든 붙는다.</summary>
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    public async Task Connects_to_whichever_address_of_the_name_answers(string listen)
    {
        var address = IPAddress.Parse(listen);
        var resolved = await Dns.GetHostAddressesAsync("localhost");
        if (!resolved.Contains(address))
        {
            return; // 이 PC 의 localhost 에는 이 주소가 없다 (IPv6 를 끈 환경)
        }

        using var server = new TcpListener(address, 0);
        server.Start();
        using var transport = new TcpWorldTransport();
        var endpoint = new WorldEndpoint("localhost", ((IPEndPoint)server.LocalEndpoint).Port, null);
        await transport.ConnectAsync(endpoint, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        using var accepted = await server.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
        await transport.SendAsync(new byte[] { 42 }, CancellationToken.None);
        Assert.Equal(42, accepted.GetStream().ReadByte());
    }

    [Fact]
    public async Task Refused_connection_is_a_socket_error()
    {
        using var closed = new TcpListener(IPAddress.Loopback, 0);
        closed.Start();
        var port = ((IPEndPoint)closed.LocalEndpoint).Port;
        closed.Stop();
        using var transport = new TcpWorldTransport();
        await Assert.ThrowsAsync<SocketException>(() => transport.ConnectAsync(new WorldEndpoint("127.0.0.1", port, null), CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20)));
    }

    [Fact]
    public void Fingerprints_must_be_sha256_hex_with_optional_separators()
    {
        Assert.Throws<ArgumentException>(() => new TcpWorldTransport(["not-a-fingerprint"]));
        new TcpWorldTransport([BitConverter.ToString(new byte[32])]).Dispose(); // AB-CD-…
    }

    private static int FreeUdpPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    /// <summary>서버가 TLS 라고 알려도 평문으로 말한다.</summary>
    private sealed class PlainTransport : IWorldTransport
    {
        private readonly TcpWorldTransport _inner = new();

        public Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
            => _inner.ConnectAsync(new WorldEndpoint(endpoint.Host, endpoint.Port, null), cancellationToken);

        public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => _inner.SendAsync(data, cancellationToken);

        public Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken) => _inner.ReceiveAsync(buffer, cancellationToken);

        public void Dispose() => _inner.Dispose();
    }
}
