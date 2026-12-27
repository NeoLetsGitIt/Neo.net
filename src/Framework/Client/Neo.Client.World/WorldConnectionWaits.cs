using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Neo.Client.World;

/// <summary>스레드 풀 · 타이머가 없는 플랫폼에서도 같은 코드로 기다리게 (<see cref="WorldConnectionOptions.SingleThreaded"/> · <see cref="WorldConnectionOptions.Delay"/>).</summary>
internal static class WorldConnectionWaits
{
    /// <summary>입장 응답 · 끝남을 기다리는 쪽을 어디서 이을지 — 스레드 풀이 있으면 따로(받기 작업을 붙잡지 않게), 없으면 그 자리에서.</summary>
    public static TaskCreationOptions Continuations(this WorldConnectionOptions options)
        => options.SingleThreaded ? TaskCreationOptions.None : TaskCreationOptions.RunContinuationsAsynchronously;

    public static Task WaitAsync(this WorldConnectionOptions options, TimeSpan delay, CancellationToken cancellationToken)
        => options.Delay is { } delayAsync ? delayAsync(delay, cancellationToken) : Task.Delay(delay, cancellationToken);

    /// <summary>CancelAfter 는 타이머가 필요하다 — <see cref="WorldConnectionOptions.Delay"/> 가 있으면 그것으로 잰다.</summary>
    public static void CancelAfter(this WorldConnectionOptions options, CancellationTokenSource source, TimeSpan after)
    {
        if (options.Delay is null)
        {
            source.CancelAfter(after);
            return;
        }

        _ = CancelLaterAsync(options, source, after);
    }

    private static async Task CancelLaterAsync(WorldConnectionOptions options, CancellationTokenSource source, TimeSpan after)
    {
        try
        {
            await options.WaitAsync(after, source.Token).ConfigureAwait(false);
            source.Cancel();
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // 먼저 끝났다 (연결 · 입장 · 닫기)
        }
    }

    /// <summary>연결이 끊겼을 때 전송이 던지는 예외.</summary>
    public static bool IsConnectionError(this Exception ex)
        => ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException or System.Net.WebSockets.WebSocketException;
}
