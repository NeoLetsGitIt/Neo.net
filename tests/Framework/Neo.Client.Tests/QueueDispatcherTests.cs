namespace Neo.Client.Tests;

/// <summary>엔진 중립 메인 스레드 큐 (Godot NeoGodot.MainThread 가 프레임마다 Drain).</summary>
public class QueueDispatcherTests
{
    [Fact]
    public async Task Posts_from_any_thread_run_on_the_draining_thread_in_order_with_a_per_drain_limit()
    {
        var queue = new QueueDispatcher { MaxPerDrain = 3 };
        var ran = new List<(int Value, int Thread)>();
        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => Task.Run(() => queue.Post(() => ran.Add((i, Environment.CurrentManagedThreadId))))));
        Assert.Equal(5, queue.Pending);

        var main = Environment.CurrentManagedThreadId;
        Assert.Equal(3, queue.Drain());
        Assert.Equal(2, queue.Pending);
        Assert.Equal(2, queue.Drain());
        Assert.Equal(0, queue.Drain());
        Assert.Equal(5, ran.Count);
        Assert.All(ran, r => Assert.Equal(main, r.Thread));
        Assert.Equal(Enumerable.Range(0, 5), ran.Select(r => r.Value).Order());
    }

    [Fact]
    public void Exceptions_go_to_the_handler_and_the_rest_still_runs_or_throw_without_one()
    {
        var queue = new QueueDispatcher();
        var errors = new List<Exception>();
        var after = 0;
        queue.UnhandledException += errors.Add;
        queue.Post(() => throw new InvalidOperationException("boom"));
        queue.Post(() => after++);
        Assert.Equal(2, queue.Drain());
        Assert.Single(errors);
        Assert.Equal(1, after);

        var bare = new QueueDispatcher();
        bare.Post(() => throw new InvalidOperationException("boom"));
        bare.Post(() => after++);
        Assert.Throws<InvalidOperationException>(() => bare.Drain());
        Assert.Equal(1, bare.Pending);   // 남은 콜백은 다음 Drain 에서
        bare.Drain();
        Assert.Equal(2, after);
    }
}
