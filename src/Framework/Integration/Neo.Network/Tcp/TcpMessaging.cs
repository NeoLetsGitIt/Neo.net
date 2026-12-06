using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Neo.Network.Tcp;

/// <summary>
/// 길이 접두(4바이트 big-endian) 프레이밍. TCP 스트림에서 메시지 경계를 보장한다.
/// </summary>
public static class MessageFraming
{
    public const int DefaultMaxFrameSize = 16 * 1024 * 1024;

    public static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>프레임 하나를 읽는다. 상대가 연결을 닫으면 null.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, int maxFrameSize = DefaultMaxFrameSize, CancellationToken cancellationToken = default)
    {
        var header = new byte[4];
        if (!await ReadExactAsync(stream, header, cancellationToken).ConfigureAwait(false)) return null;

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length < 0 || length > maxFrameSize)
            throw new InvalidDataException($"프레임 크기가 허용 범위를 벗어났습니다: {length}");

        var payload = new byte[length];
        if (!await ReadExactAsync(stream, payload, cancellationToken).ConfigureAwait(false))
            throw new EndOfStreamException("프레임을 읽는 중 연결이 끊어졌습니다.");
        return payload;
    }

    private static async Task<bool> ReadExactAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer[read..], cancellationToken).ConfigureAwait(false);
            if (n == 0) return read == 0 ? false : throw new EndOfStreamException("프레임을 읽는 중 연결이 끊어졌습니다.");
            read += n;
        }

        return true;
    }
}

/// <summary>서버에 연결된 클라이언트 세션.</summary>
public sealed class TcpSession : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    internal TcpSession(TcpClient client)
    {
        _client = client;
        _stream = client.GetStream();
        RemoteEndPoint = client.Client.RemoteEndPoint as IPEndPoint;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public IPEndPoint? RemoteEndPoint { get; }

    internal NetworkStream Stream => _stream;

    public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteFrameAsync(_stream, payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken = default)
        => SendAsync(Encoding.UTF8.GetBytes(text), cancellationToken);

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _writeLock.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// 프레임 기반 TCP 메시지 서버 (게임, IoT, 사내 실시간 연동 등).
/// <code>
/// await using var server = new TcpMessageServer(new IPEndPoint(IPAddress.Any, 9000),
///     async (session, message, ct) =&gt; await session.SendAsync(message, ct)); // echo
/// server.Start();
/// </code>
/// </summary>
public sealed class TcpMessageServer : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<TcpSession, byte[], CancellationToken, Task> _onMessage;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<Guid, TcpSession> _sessions = new();
    private readonly CancellationTokenSource _cts = new();
    private Task? _acceptLoop;

    public TcpMessageServer(IPEndPoint endPoint, Func<TcpSession, byte[], CancellationToken, Task> onMessage, ILogger? logger = null)
    {
        _listener = new TcpListener(endPoint);
        _onMessage = onMessage;
        _logger = logger ?? NullLogger.Instance;
    }

    public event Action<TcpSession>? Connected;

    public event Action<TcpSession>? Disconnected;

    /// <summary>실제 수신 중인 엔드포인트 (포트 0 으로 시작한 경우 할당된 포트 확인용).</summary>
    public IPEndPoint LocalEndPoint => (IPEndPoint)_listener.LocalEndpoint;

    public IReadOnlyCollection<TcpSession> Sessions => _sessions.Values.ToList();

    public void Start()
    {
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        _logger.LogInformation("TCP 서버 시작: {EndPoint}", LocalEndPoint);
    }

    public async Task BroadcastAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        foreach (var session in _sessions.Values)
        {
            try
            {
                await session.SendAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
            {
                _logger.LogDebug(ex, "브로드캐스트 실패: {Session}", session.Id);
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            _ = HandleClientAsync(new TcpSession(client), cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpSession session, CancellationToken cancellationToken)
    {
        _sessions[session.Id] = session;
        Connected?.Invoke(session);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var message = await MessageFraming.ReadFrameAsync(session.Stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                if (message is null) break;
                await _onMessage(session, message, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or InvalidDataException or SocketException)
        {
            _logger.LogDebug(ex, "세션 종료: {Session}", session.Id);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "메시지 처리 중 오류: {Session}", session.Id);
        }
        finally
        {
            _sessions.TryRemove(session.Id, out _);
            Disconnected?.Invoke(session);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null) await _acceptLoop.ConfigureAwait(false);
        foreach (var session in _sessions.Values) await session.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}

/// <summary>프레임 기반 TCP 메시지 클라이언트.</summary>
public sealed class TcpMessageClient : IAsyncDisposable
{
    private readonly TcpClient _client = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private NetworkStream? _stream;

    public bool IsConnected => _client.Connected;

    public async Task ConnectAsync(string host, int port, CancellationToken cancellationToken = default)
    {
        await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
        _stream = _client.GetStream();
    }

    public async Task SendAsync(ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("먼저 ConnectAsync 를 호출하세요.");
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await MessageFraming.WriteFrameAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken = default)
        => SendAsync(Encoding.UTF8.GetBytes(text), cancellationToken);

    /// <summary>메시지 하나를 받는다. 서버가 연결을 닫으면 null.</summary>
    public Task<byte[]?> ReceiveAsync(CancellationToken cancellationToken = default)
        => MessageFraming.ReadFrameAsync(_stream ?? throw new InvalidOperationException("먼저 ConnectAsync 를 호출하세요."), cancellationToken: cancellationToken);

    public async Task<string?> ReceiveTextAsync(CancellationToken cancellationToken = default)
    {
        var bytes = await ReceiveAsync(cancellationToken).ConfigureAwait(false);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        _writeLock.Dispose();
        return ValueTask.CompletedTask;
    }
}
