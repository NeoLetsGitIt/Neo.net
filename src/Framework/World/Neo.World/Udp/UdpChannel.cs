using System.Net;
using Neo.World.Protocol;

namespace Neo.World.Udp;

/// <summary>채운 데이터그램을 내보내는 곳 (서명 · 소켓 보내기). 버퍼는 넘겨받아 다 쓰면 <see cref="Return"/> 한다.</summary>
internal interface IUdpOutput
{
    byte[] Rent();

    void Return(byte[] buffer);

    /// <summary>존 틱 스레드에서 — 기다리지 않는다. 밀렸으면 버린다 (비신뢰 채널이라 확인되지 않은 값은 다시 간다).</summary>
    void Enqueue(UdpChannel channel, byte[] buffer, int length);
}

/// <summary>클라이언트가 알려 준 확인 (틱마다 한 번 읽는다).</summary>
internal readonly record struct UdpAcks(WorldDatagramWindow Acked, uint ReliableTick, uint Received);

/// <summary>
/// 세션 하나의 UDP 이동 채널. 존에 들어갈 때마다 새 번호 · 새 키로 만든다 — 앞 존의 늦은 데이터그램이 섞이지 않는다.
/// 받기(소켓 루프)는 <see cref="TryReceive"/>, 쓰기(존 스레드 하나)는 <see cref="TryWrite{T}"/> · <see cref="Commit"/>.
/// </summary>
internal sealed class UdpChannel
{
    private readonly Lock _gate = new();
    private readonly IUdpOutput _output;
    private readonly WorldDatagramSigner _verifier;
    private readonly WorldDatagramSigner _signer;
    private RateLimiter _rateLimiter;
    private WorldDatagramWindow _received;
    private WorldDatagramWindow _acked;
    private uint _reliableTick;
    private uint _sentSequence;
    private SocketAddress? _remote;
    private byte[]? _buffer;
    private int _length;
    private volatile bool _closed;

    public UdpChannel(uint id, byte[] key, IWorldSession session, WorldOptions options, IUdpOutput output, long now)
    {
        Id = id;
        Session = session;
        _output = output;
        _rateLimiter = new RateLimiter(options.RateLimit, now);

        // 닫을 때 Dispose 하지 않는다 — 보내기 · 받기 스레드가 쓰는 중일 수 있다 (종료자가 정리)
        _verifier = new WorldDatagramSigner(key);
        _signer = new WorldDatagramSigner(key);
    }

    public uint Id { get; }

    public IWorldSession Session { get; }

    public bool IsClosed => _closed;

    /// <summary>서명이 맞는 데이터그램이 마지막으로 온 주소. 그 전에는 null — 확인되지 않은 주소로는 아무것도 보내지 않는다.</summary>
    public SocketAddress? Remote => Volatile.Read(ref _remote);

    /// <summary>다음 <see cref="Commit"/> 이 쓸 순번 (존 스레드).</summary>
    public uint NextSequence => _sentSequence + 1;

    public void Close() => _closed = true;

    // ── 받기 (소켓 루프 한 곳) ──

    /// <summary>서명 · 중복 · 속도 제한을 확인하고 확인 상태를 적는다. 받아들이면 프레임을 읽어도 된다.</summary>
    public UdpReceiveResult TryReceive(ReadOnlySpan<byte> datagram, in WorldDatagramHeader header, SocketAddress from, long now)
    {
        if (_closed)
        {
            return UdpReceiveResult.UnknownChannel;
        }

        if (!_verifier.Verify(datagram))
        {
            return UdpReceiveResult.BadSignature;
        }

        lock (_gate)
        {
            var latest = _received.Latest;
            if (!_received.TryAccept(header.Sequence))
            {
                return UdpReceiveResult.Duplicate;
            }

            // NAT 가 주소를 바꾸면 따라간다 — 가장 새 순번일 때만 (잡아 둔 옛 데이터그램으로 가로채지 못하게)
            if (header.Sequence > latest && (_remote is null || !_remote.Equals(from)))
            {
                var copy = new SocketAddress(from.Family, from.Size);
                from.Buffer.Span[..from.Size].CopyTo(copy.Buffer.Span);
                Volatile.Write(ref _remote, copy);
            }

            // 보내지 않은 순번의 확인은 믿지 않는다. 늦게 온 데이터그램의 옛 확인은 버린다
            if (header.Ack <= Volatile.Read(ref _sentSequence) && header.Ack >= _acked.Latest)
            {
                _acked = new WorldDatagramWindow { Latest = header.Ack, Bits = header.Ack == _acked.Latest ? _acked.Bits | header.AckBits : header.AckBits };
            }

            if (header.ReliableTick > _reliableTick)
            {
                _reliableTick = header.ReliableTick;
            }
        }

        if (!_rateLimiter.TryAccept(datagram.Length, now, out var disconnect))
        {
            return disconnect ? UdpReceiveResult.Abusive : UdpReceiveResult.RateLimited;
        }

        return UdpReceiveResult.Ok;
    }

    // ── 보내기 (존 스레드) ──

    public UdpAcks Poll()
    {
        lock (_gate)
        {
            return new UdpAcks(_acked, _reliableTick, _received.Latest);
        }
    }

    /// <summary>지금 데이터그램에 프레임을 붙인다. 자리가 없으면 false.</summary>
    public bool TryWrite<T>(T message) where T : IWorldMessage
    {
        var size = WorldFrame.HeaderSize + message.GetSize();
        var length = _length == 0 ? WorldDatagram.HeaderSize : _length;
        if (length + size + WorldDatagram.TagSize > WorldDatagram.MaxSize)
        {
            return false;
        }

        _buffer ??= _output.Rent();
        _length = length + WorldFrame.Write(_buffer.AsSpan(length, size), message);
        return true;
    }

    /// <summary>데이터그램을 닫아 내보낸다 (프레임이 없으면 확인만). 크기를 돌려준다.</summary>
    public int Commit()
    {
        var buffer = _buffer ?? _output.Rent();
        var total = (_length == 0 ? WorldDatagram.HeaderSize : _length) + WorldDatagram.TagSize;
        _buffer = null;
        _length = 0;
        WorldDatagramWindow received;
        lock (_gate)
        {
            received = _received;
        }

        var sequence = _sentSequence + 1;
        Volatile.Write(ref _sentSequence, sequence);
        WorldDatagram.WriteHeader(buffer, new WorldDatagramHeader
        {
            Direction = WorldDatagram.ToClient, ChannelId = Id, Sequence = sequence, Ack = received.Latest, AckBits = received.Bits,
        });
        _output.Enqueue(this, buffer, total);
        return total;
    }

    /// <summary>서명한다 (보내기 스레드 — 채널마다 한 곳).</summary>
    public void Sign(Span<byte> datagram) => _signer.Sign(datagram);
}

internal enum UdpReceiveResult
{
    Ok,
    Malformed,
    UnknownChannel,
    BadSignature,
    Duplicate,
    RateLimited,

    /// <summary>속도 제한을 계속 넘었다 — 세션을 끊는다.</summary>
    Abusive,
}
