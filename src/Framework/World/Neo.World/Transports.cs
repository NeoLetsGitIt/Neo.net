using System.IO.Pipelines;
using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Connections;

namespace Neo.World;

/// <summary>원시 TCP: Kestrel 의 파이프 그대로 (보내기는 PipeWriter 한 번 쓰기 + flush).</summary>
internal sealed class TcpWorldSession(WorldServer server, ConnectionContext connection)
    : WorldSession(server, connection.RemoteEndPoint)
{
    public override string Transport => "tcp";

    protected override async ValueTask WriteAsync(ReadOnlyMemory<byte> data)
    {
        var result = await connection.Transport.Output.WriteAsync(data);
        if (result.IsCompleted || result.IsCanceled)
        {
            throw new ConnectionAbortedException();
        }
    }

    protected override async Task CloseTransportAsync(WorldDisconnectReason reason) => await connection.Transport.Output.CompleteAsync();

    protected override void Abort() => connection.Abort(new ConnectionAbortedException("월드 세션 강제 종료"));
}

/// <summary>
/// WebSocket: 받은 바이너리 메시지를 파이프에 흘려 TCP 와 같은 프레임 처리를 쓴다.
/// 보낼 때는 배치 하나 = 바이너리 메시지 하나 (프레임 여러 개가 통째로 들어간다).
/// </summary>
internal sealed class WebSocketWorldSession(WorldServer server, WebSocket socket, EndPoint? remote)
    : WorldSession(server, remote)
{
    public override string Transport => "websocket";

    public async Task RunAsync(CancellationToken aborted)
    {
        var pipe = new Pipe(new PipeOptions(
            pauseWriterThreshold: Options.MaxInboundFrameLength * 4L,
            resumeWriterThreshold: Options.MaxInboundFrameLength * 2L,
            useSynchronizationContext: false));
        var pump = PumpAsync(pipe.Writer, aborted);
        await RunAsync(pipe.Reader, aborted);

        // 남은 메시지와 닫기 프레임을 보냈다 — 받기는 상대의 닫기 응답으로 끝난다. 응답이 없으면 끊는다
        if (await Task.WhenAny(pump, Task.Delay(CloseHandshakeTimeout)) != pump)
        {
            Abort();
        }

        await pump;
    }

    /// <summary>닫기 프레임을 보낸 뒤 상대의 닫기 응답을 기다리는 시간.</summary>
    internal static readonly TimeSpan CloseHandshakeTimeout = TimeSpan.FromSeconds(2);

    private async Task PumpAsync(PipeWriter writer, CancellationToken aborted)
    {
        Exception? error = null;
        try
        {
            // 닫기(Closing)로 받기를 취소하지 않는다: WebSocket 은 ReceiveAsync 가 취소되면 연결을 끊어(Abort),
            // 닫는 사유와 함께 보내던 마지막 메시지(Transfer · Kicked · Disconnect)가 클라이언트에 닿지 못했다.
            // 세션이 닫히면 남은 송신 뒤 닫기 프레임을 보내고(ShutdownAsync), 받기는 상대의 닫기 응답 · RunAsync 의 시간 초과로 끝난다.
            while (true)
            {
                var memory = writer.GetMemory(4096);
                var result = await socket.ReceiveAsync(memory, aborted);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text)
                {
                    Close(WorldDisconnectReason.ProtocolError);
                    break;
                }

                writer.Advance(result.Count);
                var flush = await writer.FlushAsync(aborted);
                if (flush.IsCompleted)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (IsConnectionError(ex))
        {
        }
        catch (Exception ex)
        {
            error = ex;
        }
        finally
        {
            await writer.CompleteAsync(error);
        }
    }

    protected override async ValueTask WriteAsync(ReadOnlyMemory<byte> data) =>
        await socket.SendAsync(data, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);

    protected override async Task CloseTransportAsync(WorldDisconnectReason reason)
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            var status = reason switch
            {
                WorldDisconnectReason.ClientClosed => WebSocketCloseStatus.NormalClosure,
                WorldDisconnectReason.ServerShutdown => WebSocketCloseStatus.EndpointUnavailable,
                WorldDisconnectReason.FrameTooLarge => WebSocketCloseStatus.MessageTooBig,
                WorldDisconnectReason.ServerError => WebSocketCloseStatus.InternalServerError,
                _ => WebSocketCloseStatus.PolicyViolation,
            };
            await socket.CloseOutputAsync(status, reason.ToString(), CancellationToken.None);
        }
    }

    protected override void Abort() => socket.Abort();
}
