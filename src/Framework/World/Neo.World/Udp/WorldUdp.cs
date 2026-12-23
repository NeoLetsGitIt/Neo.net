using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Udp;

/// <summary>
/// UDP 이동 채널 서버: 소켓 하나로 모든 세션을 받는다 (IOCP / epoll). 존이 세션을 들일 때 채널을 열고(<see cref="Open"/>), 세션이 끊기면 닫는다.
/// 서명 · 소켓 보내기는 존 틱 스레드가 아닌 보내기 작업에서 한다 — 채널마다 같은 작업이 맡아 보낸 순서가 유지된다.
/// </summary>
internal sealed class WorldUdp : IHostedService, IUdpOutput, IDisposable
{
    private const int QueueCapacity = 16384;

    private readonly ConcurrentDictionary<uint, UdpChannel> _channels = new();
    private readonly ConcurrentDictionary<long, UdpChannel> _bySession = new();
    private readonly ConcurrentQueue<byte[]> _pool = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly WorldOptions _options;
    private readonly WorldServer _server;
    private readonly WorldZones _zones;
    private readonly ILogger<WorldUdp> _logger;
    private readonly MoveInput _move = new();
    private Socket? _socket;
    private Channel<Outgoing>[] _queues = [];
    private Task[] _tasks = [];

    public WorldUdp(IOptions<WorldOptions> options, WorldServer server, WorldZones zones, ILogger<WorldUdp> logger)
    {
        _options = options.Value;
        _server = server;
        _zones = zones;
        _logger = logger;
    }

    private readonly record struct Outgoing(UdpChannel Channel, byte[] Buffer, int Length);

    public int ChannelCount => _channels.Count;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        var udp = _options.Udp;
        if (udp.Port == 0)
        {
            return Task.CompletedTask;
        }

        var address = IPAddress.Parse(string.IsNullOrEmpty(udp.Address) ? _options.TcpAddress : udp.Address);
        var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (address.Equals(IPAddress.IPv6Any))
            {
                socket.DualMode = true;
            }

            if (OperatingSystem.IsWindows())
            {
                // SIO_UDP_CONNRESET 끔 — 나간 클라이언트의 ICMP(포트 없음)가 받기를 예외로 끝내지 않게
                socket.IOControl(unchecked((int)0x9800000C), [0], null);
            }

            socket.ReceiveBufferSize = 4 * 1024 * 1024;
            socket.SendBufferSize = 4 * 1024 * 1024;
            socket.Bind(new IPEndPoint(address, udp.Port));
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        _socket = socket;
        var senders = udp.Senders > 0 ? udp.Senders : Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
        _queues = new Channel<Outgoing>[senders];
        _tasks = new Task[senders + 1];
        for (var i = 0; i < senders; i++)
        {
            var queue = Channel.CreateBounded<Outgoing>(new BoundedChannelOptions(QueueCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
            _queues[i] = queue;
            _tasks[i] = Task.Run(() => SendLoopAsync(queue.Reader), CancellationToken.None);
        }

        _tasks[senders] = Task.Run(ReceiveLoopAsync, CancellationToken.None);
        _server.SessionClosed += Close;
        _zones.OpenUdp = Open;
        _logger.LogInformation("월드 UDP 이동 채널: {Address}:{Port}", address, udp.Port);
        if (!_options.TcpUsesTls)
        {
            _logger.LogWarning("UDP 서명 키가 평문 TCP 로 갑니다 — 공용 망에서는 Neo:World:TlsCertificatePath 로 TLS 를 켜세요.");
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _zones.OpenUdp = null;
        _server.SessionClosed -= Close;
        await _stopping.CancelAsync();
        foreach (var queue in _queues)
        {
            queue.Writer.TryComplete();
        }

        await Task.WhenAll(_tasks);
        _socket?.Dispose();
    }

    public void Dispose()
    {
        _socket?.Dispose();
        _stopping.Dispose();
    }

    /// <summary>세션이 존에 들어갔다 (존 스레드) — 새 채널을 만들고 TCP 로 알려 준다. TCP 세션이 아니면 null.</summary>
    private UdpChannel? Open(IWorldSession session)
    {
        if (session.Transport != "tcp" || !session.IsConnected)
        {
            return null;
        }

        var key = RandomNumberGenerator.GetBytes(WorldDatagram.KeySize);
        UdpChannel channel;
        do
        {
            // 번호는 비밀이 아니다 (서명이 지킨다) — 세션 수를 드러내지 않게 무작위로
            var id = BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4));
            channel = new UdpChannel(id, key, session, _options, this, Stopwatch.GetTimestamp());
        }
        while (!_channels.TryAdd(channel.Id, channel));

        if (_bySession.TryGetValue(session.Id, out var previous))
        {
            Remove(previous);
        }

        _bySession[session.Id] = channel;
        if (!session.IsConnected)
        {
            Close(session.Id); // 그 사이 끊겼다 — SessionClosed 가 먼저 지나갔을 수 있다
            return null;
        }

        var udp = _options.Udp;
        session.Send(new UdpOffer { Port = (ushort)(udp.PublicPort > 0 ? udp.PublicPort : udp.Port), ChannelId = channel.Id, Key = Convert.ToBase64String(key) });
        return channel;
    }

    private void Close(long sessionId)
    {
        if (_bySession.TryRemove(sessionId, out var channel))
        {
            Remove(channel);
        }
    }

    private void Remove(UdpChannel channel)
    {
        channel.Close();
        _channels.TryRemove(channel.Id, out _);
    }

    // ── 받기 ──

    private async Task ReceiveLoopAsync()
    {
        var buffer = GC.AllocateArray<byte>(2048, pinned: true);
        var from = new SocketAddress(_socket!.AddressFamily);
        while (!_stopping.IsCancellationRequested)
        {
            int length;
            try
            {
                length = await _socket.ReceiveFromAsync(buffer.AsMemory(), SocketFlags.None, from, _stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                continue; // 너무 큰 데이터그램 · ICMP — 다음 것을 받는다
            }

            try
            {
                Receive(buffer.AsSpan(0, length), from);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "UDP 데이터그램 처리 중 예외");
            }
        }
    }

    private void Receive(ReadOnlySpan<byte> datagram, SocketAddress from)
    {
        if (!WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToServer, out var header))
        {
            _server.Metrics.UdpDropped(UdpReceiveResult.Malformed);
            return;
        }

        if (!_channels.TryGetValue(header.ChannelId, out var channel))
        {
            _server.Metrics.UdpDropped(UdpReceiveResult.UnknownChannel);
            return;
        }

        var result = channel.TryReceive(datagram, header, from, Stopwatch.GetTimestamp());
        if (result != UdpReceiveResult.Ok)
        {
            _server.Metrics.UdpDropped(result);
            if (result == UdpReceiveResult.Abusive)
            {
                channel.Session.Close(WorldDisconnectReason.RateLimited);
            }

            return;
        }

        _server.Metrics.UdpReceived(datagram.Length);
        var frames = WorldDatagram.Frames(datagram);
        while (WorldFrame.TryRead(ref frames, _options.MaxInboundFrameLength, out var messageId, out var body, out _))
        {
            // 이동 입력만 받는다 — 나머지는 순서 · 도착이 필요해 TCP 로 온다
            if (messageId != WorldMessageIds.MoveInput)
            {
                continue;
            }

            try
            {
                var reader = new WorldReader(body);
                _move.Read(ref reader);
            }
            catch (WorldProtocolException)
            {
                channel.Session.Close(WorldDisconnectReason.ProtocolError); // 서명이 맞는데 본문이 잘못됐다
                return;
            }

            _zones.ZoneOf(channel.Session.Id)?.TryEnqueue(ZoneCommand.Move(channel.Session, _move));
        }
    }

    // ── 보내기 ──

    public byte[] Rent() => _pool.TryDequeue(out var buffer) ? buffer : new byte[WorldDatagram.MaxSize];

    public void Return(byte[] buffer) => _pool.Enqueue(buffer);

    public void Enqueue(UdpChannel channel, byte[] buffer, int length)
    {
        if (channel.Remote is null || !_queues[channel.Id % (uint)_queues.Length].Writer.TryWrite(new Outgoing(channel, buffer, length)))
        {
            Return(buffer);
            _server.Metrics.UdpSendDropped();
        }
    }

    private async Task SendLoopAsync(ChannelReader<Outgoing> reader)
    {
        while (await reader.WaitToReadAsync())
        {
            while (reader.TryRead(out var item))
            {
                try
                {
                    if (!item.Channel.IsClosed && item.Channel.Remote is { } remote)
                    {
                        var datagram = item.Buffer.AsSpan(0, item.Length);
                        item.Channel.Sign(datagram);
                        _socket!.SendTo(datagram, SocketFlags.None, remote);
                        _server.Metrics.UdpSent(item.Length);
                    }
                }
                catch (SocketException)
                {
                    _server.Metrics.UdpSendDropped(); // 갈 수 없는 주소 · 버퍼 부족 — 확인이 없으면 TCP 로 돌아간다
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                finally
                {
                    Return(item.Buffer);
                }
            }
        }
    }
}
