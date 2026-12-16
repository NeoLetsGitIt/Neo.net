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
        await pump;
    }

    private async Task PumpAsync(PipeWriter writer, CancellationToken aborted)
    {
        Exception? error = null;
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, Closing);
            while (true)
            {
                var memory = writer.GetMemory(4096);
                var result = await socket.ReceiveAsync(memory, linked.Token);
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
                var flush = await writer.FlushAsync(linked.Token);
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
