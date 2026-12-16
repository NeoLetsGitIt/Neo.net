using System.Buffers;
using Neo.World.Protocol;

namespace Neo.World;

/// <summary>
/// 세션 송신 버퍼 (이중 버퍼). 쓰기는 어느 스레드에서나 (잠금), 보내기는 한 번에 하나 — 채운 버퍼를 통째로 넘기고 빈 버퍼로 바꾼다.
/// 버퍼는 ArrayPool 에서 빌리고 커질 때만 바꾼다 → 평소 메시지마다 할당이 없다.
/// </summary>
internal sealed class OutboundBuffer : IDisposable
{
    private const int InitialSize = 4096;

    private readonly Lock _gate = new();
    private readonly int _limit;
    private byte[] _active;
    private int _activeLength;
    private byte[]? _spare;
    private byte[]? _inFlight;
    private int _inFlightLength;
    private bool _disposed;

    public OutboundBuffer(int limit)
    {
        _limit = limit;
        _active = ArrayPool<byte>.Shared.Rent(InitialSize);
    }

    /// <summary>버퍼 + 보내는 중인 바이트.</summary>
    public int Pending
    {
        get
        {
            lock (_gate)
            {
                return _activeLength + _inFlightLength;
            }
        }
    }

    /// <summary>프레임을 붙인다. 상한을 넘으면 false (아무것도 쓰지 않는다).</summary>
    public bool TryWrite<T>(T message) where T : IWorldMessage
    {
        var size = WorldFrame.HeaderSize + message.GetSize();
        lock (_gate)
        {
            if (!Reserve(size))
            {
                return false;
            }

            _activeLength += WorldFrame.Write(_active.AsSpan(_activeLength, size), message);
            return true;
        }
    }

    public bool TryWriteRaw(ushort messageId, ReadOnlySpan<byte> body)
    {
        var size = WorldFrame.HeaderSize + body.Length;
        lock (_gate)
        {
            if (!Reserve(size))
            {
                return false;
            }

            _activeLength += WorldFrame.WriteRaw(_active.AsSpan(_activeLength, size), messageId, body);
            return true;
        }
    }

    /// <summary>쌓인 바이트를 꺼낸다 (보내기 시작). 보내기가 끝나면 <see cref="Complete"/>. 비었으면 빈 메모리.</summary>
    public ReadOnlyMemory<byte> Take()
    {
        lock (_gate)
        {
            if (_activeLength == 0 || _disposed)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            if (_inFlight is not null)
            {
                throw new InvalidOperationException("이전 보내기가 끝나지 않았습니다.");
            }

            _inFlight = _active;
            _inFlightLength = _activeLength;
            _active = _spare ?? ArrayPool<byte>.Shared.Rent(InitialSize);
            _spare = null;
            _activeLength = 0;
            return _inFlight.AsMemory(0, _inFlightLength);
        }
    }

    /// <summary>보내기가 끝났다 — 보낸 버퍼를 다음에 다시 쓴다.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            if (_inFlight is null)
            {
                return;
            }

            if (_disposed)
            {
                ArrayPool<byte>.Shared.Return(_inFlight);
            }
            else
            {
                _spare = _inFlight;
            }

            _inFlight = null;
            _inFlightLength = 0;
        }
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
            ArrayPool<byte>.Shared.Return(_active);
            if (_spare is not null)
            {
                ArrayPool<byte>.Shared.Return(_spare);
            }

            _activeLength = 0;
            _spare = null;

            // 보내는 중인 버퍼는 Complete 때 돌려준다
        }
    }

    private bool Reserve(int size)
    {
        if (_disposed || _activeLength + _inFlightLength + size > _limit)
        {
            return false;
        }

        if (_activeLength + size > _active.Length)
        {
            var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(_active.Length * 2, _activeLength + size));
            _active.AsSpan(0, _activeLength).CopyTo(bigger);
            ArrayPool<byte>.Shared.Return(_active);
            _active = bigger;
        }

        return true;
    }
}

/// <summary>세션 패킷 속도 제한 (메시지 · 바이트 토큰 버킷 + 위반 점수). I/O 루프 한 곳에서만 쓴다 — 잠금 없음, 할당 없음.</summary>
internal struct RateLimiter(WorldRateLimitOptions options, long now)
{
    private double _messages = options.MessageBurst;
    private double _bytes = options.ByteBurst;
    private double _violations;
    private long _last = now;

    /// <summary>메시지 하나를 받아도 되면 true. 안 되면 버리고, 위반이 쌓여 끊어야 하면 <paramref name="disconnect"/>.</summary>
    public bool TryAccept(int bytes, long now, out bool disconnect)
    {
        disconnect = false;
        if (!options.Enabled)
        {
            return true;
        }

        var elapsed = (now - _last) / (double)System.Diagnostics.Stopwatch.Frequency;
        _last = now;
        if (elapsed > 0)
        {
            _messages = Math.Min(options.MessageBurst, _messages + elapsed * options.MessagesPerSecond);
            _bytes = Math.Min(options.ByteBurst, _bytes + elapsed * options.BytesPerSecond);
            _violations = Math.Max(0, _violations - elapsed);
        }

        if (_messages >= 1 && _bytes >= bytes)
        {
            _messages -= 1;
            _bytes -= bytes;
            return true;
        }

        _violations += 1;
        disconnect = _violations > options.MaxViolations;
        return false;
    }
}
