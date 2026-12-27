using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using Neo.World.Protocol;

namespace Neo.World;

/// <summary>
/// TCP · WebSocket 공통 세션: 받은 바이트(PipeReader)를 프레임으로 잘라 처리기에 넘기고, 배치마다 송신 버퍼를 한 번 flush 한다.
/// 전송별로 다른 것은 바이트를 내보내는 방법과 닫는 방법뿐이다.
/// </summary>
internal abstract class WorldSession : IWorldSession, IDisposable
{
    private static long s_nextId;

    private readonly WorldServer _server;
    private readonly OutboundBuffer _outbound;
    private readonly Pong _pong = new();
    private readonly CancellationTokenSource _closing = new();
    private RateLimiter _rateLimiter;
    private byte[]? _scratch;
    private int _flushing;
    private int _flushAgain;
    private int _closeReason = -1;

    protected WorldSession(WorldServer server, EndPoint? remoteEndPoint)
    {
        _server = server;
        Options = server.Options;
        RemoteEndPoint = remoteEndPoint;
        Id = Interlocked.Increment(ref s_nextId);
        _outbound = new OutboundBuffer(Options.MaxPendingOutboundBytes);
        _rateLimiter = new RateLimiter(Options.RateLimit, Stopwatch.GetTimestamp());
    }

    public long Id { get; }

    public abstract string Transport { get; }

    public EndPoint? RemoteEndPoint { get; }

    public bool IsConnected => Volatile.Read(ref _closeReason) < 0;

    public int PendingOutboundBytes => _outbound.Pending;

    public object? State { get; set; }

    protected WorldOptions Options { get; }


    internal WorldDisconnectReason? CloseReason => Volatile.Read(ref _closeReason) is var r and >= 0 ? (WorldDisconnectReason)r : null;

    public bool Send<T>(T message) where T : IWorldMessage
    {
        if (_outbound.TryWrite(message))
        {
            return true;
        }

        OnSendRejected();
        return false;
    }

    public bool SendRaw(ushort messageId, ReadOnlySpan<byte> body)
    {
        if (_outbound.TryWriteRaw(messageId, body))
        {
            return true;
        }

        OnSendRejected();
        return false;
    }

    public void Flush()
    {
        if (Interlocked.CompareExchange(ref _flushing, 1, 0) != 0)
        {
            // 보내는 중 — 끝나면 이어서 보낸다
            Volatile.Write(ref _flushAgain, 1);
            return;
        }

        FlushCore();
    }

    public void Close(WorldDisconnectReason reason)
    {
        if (Interlocked.CompareExchange(ref _closeReason, (int)reason, -1) != -1)
        {
            return;
        }

        if (reason is not (WorldDisconnectReason.ClientClosed or WorldDisconnectReason.SlowConsumer))
        {
            // 사유를 알려 준다 (버퍼가 꽉 찼으면 생략)
            _outbound.TryWrite(new Disconnect { Reason = (byte)reason, RetryAfterMs = reason switch { WorldDisconnectReason.ServerShutdown => 5000, WorldDisconnectReason.Transferred => 0, _ => -1 } });
            Flush();
        }

        try
        {
            _closing.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 그 사이 세션이 끝나 정리됐다 — 닫을 것이 없다
        }
    }

    /// <summary>세션을 돌린다: 받기 → 프레임 → 처리기, 배치마다 flush. 끝나면 정리하고 돌아온다.</summary>
    internal async Task RunAsync(PipeReader input, CancellationToken shutdown)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdown, _closing.Token);
        _server.OnConnected(this);
        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await input.ReadAsync(linked.Token);
                }
                catch (OperationCanceledException)
                {
                    if (shutdown.IsCancellationRequested)
                    {
                        Close(WorldDisconnectReason.ServerShutdown);
                    }

                    break;
                }

                var buffer = result.Buffer;
                var violation = ProcessFrames(ref buffer);
                input.AdvanceTo(buffer.Start, buffer.End);
                Flush();

                if (violation is { } reason)
                {
                    Close(reason);
                    break;
                }

                if (result.IsCompleted || result.IsCanceled || !IsConnected)
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (IsConnectionError(ex))
        {
            // 상대가 끊었다
        }
        finally
        {
            Close(WorldDisconnectReason.ClientClosed);
            await input.CompleteAsync();
            await ShutdownAsync();
            _server.OnDisconnected(this, CloseReason ?? WorldDisconnectReason.ClientClosed);
            Dispose();
        }
    }

    /// <summary>받은 프레임을 모두 처리한다. 끊어야 하면 사유를 돌려준다.</summary>
    internal WorldDisconnectReason? ProcessFrames(ref ReadOnlySequence<byte> buffer)
    {
        while (true)
        {
            if (!WorldFrame.TryRead(ref buffer, Options.MaxInboundFrameLength, out var messageId, out var body, out var error))
            {
                return error switch
                {
                    WorldFrameError.TooLarge => WorldDisconnectReason.FrameTooLarge,
                    WorldFrameError.Malformed => WorldDisconnectReason.ProtocolError,
                    _ => null,
                };
            }

            var frameBytes = (int)body.Length + WorldFrame.HeaderSize;
            _server.Metrics.Received(frameBytes);
            if (!_rateLimiter.TryAccept(frameBytes, Stopwatch.GetTimestamp(), out var disconnect))
            {
                _server.Metrics.Dropped();
                if (disconnect)
                {
                    return WorldDisconnectReason.RateLimited;
                }

                continue;
            }

            var reader = new WorldReader(Contiguous(body));
            try
            {
                _server.Dispatch(this, messageId, ref reader);
            }
            catch (WorldProtocolException)
            {
                return WorldDisconnectReason.ProtocolError;
            }
            catch (Exception ex)
            {
                _server.HandlerFailed(this, messageId, ex);
                return WorldDisconnectReason.ServerError;
            }

            if (!IsConnected)
            {
                return CloseReason;
            }
        }
    }

    /// <summary>서버가 직접 답하는 Ping (할당 없음 — 응답 객체를 세션마다 재사용).</summary>
    internal void ReplyPong(ref WorldReader body)
    {
        _pong.ClientTime = body.ReadU32();
        _pong.ServerTime = (uint)Environment.TickCount64;
        Send(_pong);
    }

    /// <summary>여러 조각에 걸친 본문은 세션 작업 버퍼로 모은다 (최대 프레임 크기, 한 번만 빌린다).</summary>
    private ReadOnlySpan<byte> Contiguous(in ReadOnlySequence<byte> body)
    {
        if (body.IsSingleSegment)
        {
            return body.FirstSpan;
        }

        _scratch ??= ArrayPool<byte>.Shared.Rent(Options.MaxInboundFrameLength);
        body.CopyTo(_scratch);
        return _scratch.AsSpan(0, (int)body.Length);
    }

    /// <summary>
    /// 보내기 루프. 전송이 바로 끝나면(대부분) 동기로 돌아 할당이 없고, 기다려야 할 때만 비동기로 이어 간다.
    /// 한 번에 하나만 돈다 (<see cref="_flushing"/>), 도는 중에 온 Flush 요청은 <see cref="_flushAgain"/> 으로 이어받는다.
    /// </summary>
    private void FlushCore()
    {
        while (true)
        {
            Volatile.Write(ref _flushAgain, 0);
            var data = _outbound.Take();
            if (!data.IsEmpty)
            {
                ValueTask pending;
                try
                {
                    pending = WriteAsync(data);
                }
                catch (Exception ex)
                {
                    FlushFailed(ex);
                    return;
                }

                if (!pending.IsCompletedSuccessfully)
                {
                    _ = CompleteFlushAsync(pending, data.Length);
                    return;
                }

                pending.GetAwaiter().GetResult();
                _outbound.Complete();
                _server.Metrics.Sent(data.Length);
            }

            if (TryEndFlush())
            {
                return;
            }
        }
    }

    private async Task CompleteFlushAsync(ValueTask pending, int length)
    {
        try
        {
            await pending;
        }
        catch (Exception ex)
        {
            FlushFailed(ex);
            return;
        }

        _outbound.Complete();
        _server.Metrics.Sent(length);
        if (!TryEndFlush())
        {
            FlushCore();
        }
    }

    /// <summary>보내기를 내려놓는다. 그 사이 들어온 요청이 있고 아무도 이어받지 않았으면 false (계속 돈다).</summary>
    private bool TryEndFlush()
    {
        if (Volatile.Read(ref _flushAgain) != 0)
        {
            return false;
        }

        Volatile.Write(ref _flushing, 0);
        return Volatile.Read(ref _flushAgain) == 0 || Interlocked.CompareExchange(ref _flushing, 1, 0) != 0;
    }

    private void FlushFailed(Exception ex)
    {
        _outbound.Complete();
        Volatile.Write(ref _flushing, 0);
        if (!(IsConnectionError(ex) || ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException))
        {
            _server.HandlerFailed(this, 0, ex);
        }

        Close(WorldDisconnectReason.ClientClosed);
    }

    private void OnSendRejected()
    {
        if (IsConnected)
        {
            Close(WorldDisconnectReason.SlowConsumer);
            Abort();
        }
    }

    /// <summary>닫기: 남은 송신(사유 메시지 포함)을 잠깐 기다려 보내고 전송을 닫는다. 느린 클라이언트면 바로 끊는다.</summary>
    private async Task ShutdownAsync()
    {
        if (CloseReason is WorldDisconnectReason.SlowConsumer)
        {
            Abort();
            return;
        }

        var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency; // 1초
        while (Volatile.Read(ref _flushing) == 1 && Stopwatch.GetTimestamp() < deadline)
        {
            await Task.Delay(5);
        }

        try
        {
            if (Volatile.Read(ref _flushing) == 0)
            {
                var rest = _outbound.Take();
                if (!rest.IsEmpty)
                {
                    try
                    {
                        await WriteAsync(rest).AsTask().WaitAsync(TimeSpan.FromSeconds(1));
                    }
                    finally
                    {
                        _outbound.Complete();
                    }
                }
            }

            await CloseTransportAsync(CloseReason ?? WorldDisconnectReason.ClientClosed).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            Abort();
        }
    }

    /// <summary>바이트를 전송에 쓴다 (한 번에 하나만 불린다).</summary>
    protected abstract ValueTask WriteAsync(ReadOnlyMemory<byte> data);

    /// <summary>정상 닫기 (보낸 바이트는 전달된다).</summary>
    protected abstract Task CloseTransportAsync(WorldDisconnectReason reason);

    /// <summary>즉시 끊기.</summary>
    protected abstract void Abort();

    internal static bool IsConnectionError(Exception ex) =>
        ex is IOException or System.Net.Sockets.SocketException or System.Net.WebSockets.WebSocketException
            or Microsoft.AspNetCore.Connections.ConnectionResetException or Microsoft.AspNetCore.Connections.ConnectionAbortedException;

    public void Dispose()
    {
        _outbound.Dispose();
        if (_scratch is not null)
        {
            ArrayPool<byte>.Shared.Return(_scratch);
            _scratch = null;
        }

        _closing.Dispose();
    }
}
