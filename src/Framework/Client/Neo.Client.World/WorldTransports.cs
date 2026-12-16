using System;
using System.IO;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.Client.World;

/// <summary>
/// 존 서버와 바이트를 주고받는 길. 기본은 TCP(<see cref="TcpWorldTransport"/>), 원시 소켓이 없는 곳(브라우저 · Unity WebGL)은 WebSocket.
/// 보내기는 한 번에 하나씩만 불린다 (<see cref="WorldConnection"/> 이 순서를 지킨다). 받기는 한 작업에서만 부른다.
/// </summary>
public interface IWorldTransport : IDisposable
{
    Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken);

    /// <summary>프레임 하나 이상을 보낸다.</summary>
    Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>받은 바이트 수 (0 = 서버가 닫았다). 프레임 경계와 맞지 않을 수 있다.</summary>
    Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken);
}

/// <summary>TCP (Nagle 끔).</summary>
public sealed class TcpWorldTransport : IWorldTransport
{
    private TcpClient? _tcp;
    private NetworkStream? _stream;

    public async Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
    {
        _tcp = new TcpClient { NoDelay = true };
        using (cancellationToken.Register(() => _tcp.Dispose()))
        {
            try
            {
                await _tcp.ConnectAsync(endpoint.Host, endpoint.Port).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }
        }

        _stream = _tcp.GetStream();
    }

    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => Stream.WriteAsync(data, cancellationToken).AsTask();

    public async Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        => await Stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);

    private NetworkStream Stream => _stream ?? throw new InvalidOperationException("연결하지 않았습니다.");

    public void Dispose()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
    }
}

/// <summary>WebSocket (바이너리 메시지 — 서버 Neo:World:WebSocketPath). <c>ClientWebSocket</c> 이 있는 곳(데스크톱 · 모바일 · Godot).</summary>
public sealed class WebSocketWorldTransport : IWorldTransport
{
    private readonly ClientWebSocket _socket = new();

    public async Task ConnectAsync(WorldEndpoint endpoint, CancellationToken cancellationToken)
    {
        if (endpoint.WebSocketUrl is null)
        {
            throw new InvalidOperationException("존 서버가 WebSocket 주소를 알려 주지 않았습니다 (서버 Neo:World:Entry:PublicWebSocketUrl).");
        }

        await _socket.ConnectAsync(new Uri(endpoint.WebSocketUrl), cancellationToken).ConfigureAwait(false);
    }

    public Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        => _socket.SendAsync(data, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken).AsTask();

    public async Task<int> ReceiveAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        while (true)
        {
            ValueWebSocketReceiveResult result;
            try
            {
                result = await _socket.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch (WebSocketException ex)
            {
                throw new IOException(ex.Message, ex);
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return 0;
            }

            if (result.Count > 0)
            {
                return result.Count;
            }
        }
    }

    public void Dispose() => _socket.Dispose();
}
