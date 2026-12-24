namespace Neo.World.Mail;

/// <summary>
/// 한 캐릭터의 우편 · 경매 요청 줄 (M10): 온 순서대로 하나씩 한다. 플레이어마다 하나 (<see cref="Entry.WorldPlayer.State{T}"/>).
/// </summary>
internal sealed class WorldMarketQueue
{
    internal const int MaxPending = 16;

    private readonly Lock _gate = new();
    private Task _tail = Task.CompletedTask;
    private int _pending;

    /// <summary>줄에 세운다. 너무 밀렸으면 false.</summary>
    public bool TryRun(Func<Task> work)
    {
        if (Interlocked.Increment(ref _pending) > MaxPending)
        {
            Interlocked.Decrement(ref _pending);
            return false;
        }

        Task previous;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            (previous, _tail) = (_tail, done.Task);
        }

        _ = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false); // 언제나 성공으로 끝난다
            try
            {
                await work().ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _pending);
                done.SetResult();
            }
        });
        return true;
    }
}
