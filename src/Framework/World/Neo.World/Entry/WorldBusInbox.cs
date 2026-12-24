using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Neo.World.Entry;

/// <summary>
/// 백플레인이 받은 메시지를 온 차례대로 하나씩 처리기에 넘긴다 (<see cref="IWorldBus.SubscribeAsync"/> 의 약속). 받는 스레드는 넣기만 한다.
/// </summary>
internal sealed class WorldBusInbox : IAsyncDisposable
{
    private readonly Channel<WorldBusMessage> _messages = Channel.CreateUnbounded<WorldBusMessage>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ILogger? _logger;

    public WorldBusInbox(Func<WorldBusMessage, Task> handler, ILogger? logger = null)
    {
        _logger = logger;
        _ = Task.Run(() => PumpAsync(handler));
    }

    public void Post(WorldBusMessage message) => _messages.Writer.TryWrite(message);

    private async Task PumpAsync(Func<WorldBusMessage, Task> handler)
    {
        await foreach (var message in _messages.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await handler(message).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "서버 간 메시지 처리 실패: {Kind}", message.Kind); // 하나의 예외로 받기를 멈추지 않는다
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _messages.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
