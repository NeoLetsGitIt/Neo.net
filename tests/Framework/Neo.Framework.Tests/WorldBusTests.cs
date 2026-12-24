using System.Collections.Concurrent;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.World.Entry;

namespace Neo.Framework.Tests;

/// <summary>서버 간 메시지의 차례 · 받을 서버 고르기 · 버전 기록 치우기.</summary>
public sealed class WorldBusTests
{
    private static WorldBusMessage Chat(int n) => new() { Kind = WorldBusMessageKind.PartyChat, PartyId = "p", Version = n };

    [Fact]
    public async Task Messages_are_handled_one_at_a_time_in_the_order_they_were_sent()
    {
        var backplane = new InMemoryWorldBackplane();
        var received = new ConcurrentQueue<long>();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = 0;
        await using var subscription = await backplane.SubscribeAsync("a", async message =>
        {
            Assert.Equal(1, Interlocked.Increment(ref running));
            if (message.Version % 50 == 0)
            {
                await Task.Delay(5); // 앞의 것이 늦어도 뒤의 것이 앞지르지 않는다
            }

            received.Enqueue(message.Version);
            Interlocked.Decrement(ref running);
            if (message.Version == 499)
            {
                done.SetResult();
            }
        });

        for (var i = 0; i < 500; i++)
        {
            await backplane.PublishAsync(i % 2 == 0 ? "a" : null, Chat(i));
        }

        await done.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(Enumerable.Range(0, 500).Select(i => (long)i), received);
    }

    [Fact]
    public async Task Group_messages_go_only_to_the_servers_that_hold_the_members()
    {
        var backplane = new InMemoryWorldBackplane();
        foreach (var (user, server) in new[] { ("me", "a"), ("bo", "b"), ("cy", "b"), ("di", "c") })
        {
            await backplane.TryAcquireAsync(new WorldSessionLease { UserId = user, ServerId = server }, TimeSpan.FromMinutes(1));
        }

        var bus = new RecordingBus();
        var router = new WorldUserRouter(bus, backplane, "a", NullLogger.Instance);

        await router.SendAsync("p", ["me", "bo", "cy", "gone"], Chat(1));
        Assert.Equal(["b"], bus.Take());

        await router.SendAsync("p", ["me", "gone"], Chat(2));
        Assert.Empty(bus.Take());

        // 큰 묶음은 하나씩 찾지 않고 모두에게
        await router.SendAsync("g", [.. Enumerable.Range(0, WorldUserRouter.LocateLimit + 1).Select(i => $"u{i}")], Chat(3));
        Assert.Equal([null], bus.Take());
    }

    [Fact]
    public async Task Group_messages_keep_their_order_while_members_are_being_located()
    {
        var backplane = new InMemoryWorldBackplane();
        await backplane.TryAcquireAsync(new WorldSessionLease { UserId = "bo", ServerId = "b" }, TimeSpan.FromMinutes(1));
        var bus = new RecordingBus();
        var router = new WorldUserRouter(bus, new SlowSessions(backplane), "a", NullLogger.Instance);

        await Task.WhenAll(Enumerable.Range(0, 30).Select(i => router.SendAsync("p", ["bo"], Chat(i))));

        Assert.Equal(Enumerable.Range(0, 30).Select(i => (long)i), bus.Versions);
    }

    [Fact]
    public void Versions_of_groups_without_local_members_are_forgotten_after_a_while()
    {
        var time = new ManualTime();
        var versions = new WorldVersionMap(time);
        versions.Set("here", 3);
        versions.Set("gone", 7);

        Assert.Empty(versions.Sweep(id => id == "here"));
        Assert.True(versions.TryGet("gone", out var seen) && seen == 7); // 늦게 온 옛 소식을 아직 막는다

        time.Now += WorldVersionMap.Keep;
        Assert.Equal(["gone"], versions.Sweep(id => id == "here"));
        Assert.Equal(1, versions.Count);
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class RecordingBus : IWorldBus
    {
        private readonly List<string?> _targets = [];

        public List<long> Versions { get; } = [];

        public List<string?> Take()
        {
            var taken = _targets.ToList();
            _targets.Clear();
            return taken;
        }

        public Task PublishAsync(string? serverId, WorldBusMessage message, CancellationToken cancellationToken = default)
        {
            _targets.Add(serverId);
            Versions.Add(message.Version);
            return Task.CompletedTask;
        }

        public Task<IAsyncDisposable> SubscribeAsync(string serverId, Func<WorldBusMessage, Task> handler, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    /// <summary>먼저 물은 것이 늦게 답한다.</summary>
    private sealed class SlowSessions(IWorldSessionStore inner) : IWorldSessionStore
    {
        private int _asked;

        public async Task<WorldSessionLease?> GetAsync(string userId, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Math.Max(1, 30 - Interlocked.Increment(ref _asked)), cancellationToken);
            return await inner.GetAsync(userId, cancellationToken);
        }

        public Task<WorldSessionLease?> TryAcquireAsync(WorldSessionLease lease, TimeSpan ttl, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> ReplaceAsync(WorldSessionLease lease, string expectedServerId, string expectedSessionId, TimeSpan ttl, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<WorldSessionLease> leases, TimeSpan ttl, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> ReleaseAsync(string userId, string serverId, string? sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
