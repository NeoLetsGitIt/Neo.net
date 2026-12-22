using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>
/// UDP 이동 채널의 클라이언트 쪽 (docs/MMORPG_SERVER_DESIGN.md §4.3). 서버가 <c>UdpOffer</c> 를 줄 때마다(존에 들어갈 때) 하나씩 만든다.
/// 서명한 데이터그램으로 이동 입력을 보내고, 받은 순번을 확인해 준다. 서로의 확인이 오가는 동안만 <see cref="IsActive"/> —
/// UDP 가 막혔거나 끊기면 이동 입력은 TCP 로 간다. 뒤에서 계속 두드려 보고, 통하면 돌아온다.
/// </summary>
internal sealed class WorldUdpLink : IDisposable
{
    private const int TimerMs = 50;
    private const int AckDelayMs = 100;        // 보낼 이동이 없으면 이만큼 뒤에 확인만 보낸다
    private const int MoveResendMs = 100;      // 확인되지 않은 마지막 이동을 다시 보내기까지
    private const int KeepAliveMs = 500;
    private const int TimeoutMs = 1500;
    private const int HelloMs = 250;           // 처음 두드리는 간격
    private const int HelloFastMs = 3000;      // 이 시간이 지나도 통하지 않으면 느리게
    private const int HelloSlowMs = 2000;

    private readonly object _gate = new();
    private readonly uint _channelId;
    private readonly WorldDatagramSigner _signer;
    private readonly WorldDatagramSigner _verifier;
    private readonly Func<uint> _reliableTick;
    private readonly Action<WorldUdpLink, IReadOnlyList<IWorldMessage>, int> _received;
    private readonly Action<MoveInput> _sendReliable;
    private readonly CancellationTokenSource _closing = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly byte[] _buffer = new byte[WorldDatagram.MaxSize];
    private Socket? _socket;
    private WorldDatagramWindow _window;
    private uint _sequence;
    private uint _ackedByServer;
    private long _progressAt = -TimeoutMs;
    private long _sentAt = -HelloSlowMs;
    private bool _ackDue;
    private MoveInput? _lastMove;              // 서버가 아직 확인하지 않은 마지막 이동
    private long _lastMoveAt;
    private bool _disposed;

    public WorldUdpLink(UdpOffer offer, Func<uint> reliableTick, Action<WorldUdpLink, IReadOnlyList<IWorldMessage>, int> received, Action<MoveInput> sendReliable)
    {
        _channelId = offer.ChannelId;
        var key = Convert.FromBase64String(offer.Key);
        _signer = new WorldDatagramSigner(key);
        _verifier = new WorldDatagramSigner(key);
        _reliableTick = reliableTick;
        _received = received;
        _sendReliable = sendReliable;
    }

    /// <summary>내가 보낸 데이터그램을 서버가 계속 확인해 주고 있다.</summary>
    public bool IsActive
    {
        get
        {
            lock (_gate)
            {
                return Active;
            }
        }
    }

    private bool Active => !_disposed && _ackedByServer != 0 && _clock.ElapsedMilliseconds - _progressAt <= TimeoutMs;

    public long Sent { get; private set; }

    public long Received { get; private set; }

    public async Task RunAsync(string host, int port)
    {
        try
        {
            if (!IPAddress.TryParse(host, out var address))
            {
                var addresses = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                address = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork) ?? (addresses.Length > 0 ? addresses[0] : null);
            }

            if (address is null)
            {
                return;
            }

            var socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
            lock (_gate)
            {
                if (_disposed)
                {
                    socket.Dispose();
                    return;
                }

                socket.Connect(new IPEndPoint(address, port)); // 이 주소에서 온 것만 받는다
                _socket = socket;
            }

            _ = ReceiveLoopAsync(socket);
            while (!_closing.IsCancellationRequested)
            {
                OnTimer();
                await Task.Delay(TimerMs, _closing.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException or OperationCanceledException or ArgumentException)
        {
            // UDP 를 쓸 수 없는 환경 · 닫힘 — TCP 로 계속한다
        }
    }

    /// <summary>이동 입력을 보낸다. UDP 가 살아 있지 않으면 false (TCP 로 보낸다).</summary>
    public bool TrySendMove(MoveInput move)
    {
        lock (_gate)
        {
            if (!Active)
            {
                _lastMove = null;
                return false;
            }

            _lastMove = move;
            _lastMoveAt = _clock.ElapsedMilliseconds;
            return Transmit(move);
        }
    }

    /// <summary>서버의 MoveAck (UDP · TCP 어느 쪽이든).</summary>
    public void Acknowledge(ushort seq)
    {
        lock (_gate)
        {
            if (_lastMove is { } move && unchecked((short)(move.Seq - seq)) <= 0)
            {
                _lastMove = null;
            }
        }
    }

    private void OnTimer()
    {
        MoveInput? fallback = null;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = _clock.ElapsedMilliseconds;
            var idle = now - _sentAt;
            if (!Active)
            {
                // 보내던 마지막 이동이 확인되지 않은 채 UDP 가 끊겼다 — TCP 로 한 번
                fallback = _lastMove;
                _lastMove = null;
                if (idle >= (now < HelloFastMs ? HelloMs : HelloSlowMs) || _ackDue)
                {
                    Transmit(null);
                }
            }
            else if (_lastMove is { } move && now - _lastMoveAt >= MoveResendMs)
            {
                _lastMoveAt = now;
                Transmit(move);
            }
            else if (idle >= KeepAliveMs || (_ackDue && idle >= AckDelayMs))
            {
                Transmit(null);
            }
        }

        if (fallback is not null)
        {
            _sendReliable(fallback);
        }
    }

    /// <summary>데이터그램 하나 (잠금 안에서).</summary>
    private bool Transmit(MoveInput? move)
    {
        if (_socket is null)
        {
            return false;
        }

        var length = WorldDatagram.HeaderSize;
        if (move is not null)
        {
            length += WorldFrame.Write(_buffer.AsSpan(length), move);
        }

        length += WorldDatagram.TagSize;
        var datagram = _buffer.AsSpan(0, length);
        WorldDatagram.WriteHeader(datagram, new WorldDatagramHeader
        {
            Direction = WorldDatagram.ToServer, ChannelId = _channelId, Sequence = ++_sequence, Ack = _window.Latest, AckBits = _window.Bits, ReliableTick = _reliableTick(),
        });
        _signer.Sign(datagram);
        _sentAt = _clock.ElapsedMilliseconds;
        _ackDue = false;
        try
        {
            _socket.Send(datagram, SocketFlags.None);
            Sent++;
            BytesSent += length;
        }
        catch (SocketException)
        {
            // 잃은 것과 같다 — 확인이 오지 않으면 다시 보내거나 TCP 로 돌아간다
        }

        return true;
    }

    public long BytesSent { get; private set; }

    private async Task ReceiveLoopAsync(Socket socket)
    {
        var buffer = new byte[2048];
        while (!_closing.IsCancellationRequested)
        {
            int length;
            try
            {
                length = await socket.ReceiveAsync(new Memory<byte>(buffer), SocketFlags.None, _closing.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // 서버 포트가 닫혀 있다는 ICMP 등 — 쉬었다 계속 (두드리기는 타이머가 한다)
                try
                {
                    await Task.Delay(TimerMs, _closing.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
            {
                return;
            }

            try
            {
                OnDatagram(buffer.AsSpan(0, length));
            }
            catch (WorldProtocolException)
            {
                // 서명은 맞지만 읽을 수 없다 — 버린다
            }
        }
    }

    private void OnDatagram(ReadOnlySpan<byte> datagram)
    {
        if (!WorldDatagram.TryReadHeader(datagram, WorldDatagram.ToClient, out var header) || header.ChannelId != _channelId || !_verifier.Verify(datagram))
        {
            return;
        }

        List<IWorldMessage>? messages = null;
        var frames = WorldDatagram.Frames(datagram);
        while (WorldFrame.TryRead(ref frames, WorldFrame.MaxLength, out var id, out var body, out _))
        {
            IWorldMessage? message = id switch
            {
                WorldMessageIds.MoveAck => new MoveAck(),
                WorldMessageIds.AoiUpdate => new AoiUpdate(),
                _ => null,
            };
            if (message is null)
            {
                continue;
            }

            var reader = new WorldReader(body);
            message.Read(ref reader);
            (messages ??= new List<IWorldMessage>(2)).Add(message);
        }

        lock (_gate)
        {
            if (_disposed || !_window.TryAccept(header.Sequence))
            {
                return;
            }

            Received++;
            if (header.Ack > _ackedByServer && header.Ack <= _sequence)
            {
                _ackedByServer = header.Ack;
                _progressAt = _clock.ElapsedMilliseconds;
            }

            // 확인은 다음 이동 입력에 실려 간다. 멈춰 있으면 타이머가 보낸다
            _ackDue = true;
        }

        _received(this, (IReadOnlyList<IWorldMessage>?)messages ?? Array.Empty<IWorldMessage>(), datagram.Length);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _closing.Cancel();
        _socket?.Dispose();
    }
}
