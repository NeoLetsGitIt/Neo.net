using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.World;
using Neo.World.Entry;
using Neo.World.Protocol;
using Neo.World.Tests;
using Neo.World.Zones;

namespace Neo.Framework.Tests;

/// <summary>존 이동을 여러 명 동시에: 한 명의 저장소 응답이 늦어도 다른 사람은 기다리지 않고, 같은 파티 던전은 온 차례를 지킨다.</summary>
public sealed class WorldTransferTests : WorldEntryScenarios
{
    private readonly InMemoryWorldBackplane _backplane = new();
    private readonly TaskCompletionSource _stalled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override void UseBackplane(IServiceCollection services)
    {
        services.UseWorldBackplane(_backplane);
        services.Replace(ServiceDescriptor.Singleton<IWorldSessionStore>(new SlowSessions(_backplane, StallAsync)));
        services.Replace(ServiceDescriptor.Singleton<IWorldInstanceStore>(new SlowInstances(_backplane, StallAsync)));
    }

    private Task StallAsync()
    {
        _stalled.TrySetResult();
        return _release.Task;
    }

    [Fact]
    public async Task One_slow_transfer_does_not_hold_up_the_others()
    {
        var exit = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3 };
        var a = await StartServerAsync("zone-a", [1, 3], exits: [(1, exit)]);
        var entry = Gateway().GetRequiredService<WorldEntryService>();
        try
        {
            var slow = await JoinAsync(entry, "slow");
            // 사용자 잠금은 64개를 나눠 쓴다 — 우연히 slow 와 겹치는 사람이 있어도 되게 여러 명
            var others = new List<(EntryClient Client, EnterResult At)>();
            for (var i = 0; i < 4; i++) others.Add(await JoinAsync(entry, "other" + i));

            await StepIntoExitAsync(slow);
            await _stalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            foreach (var other in others) await StepIntoExitAsync(other);

            var moved = await Task.WhenAny(others.Select(o => o.Client.WaitForAsync<ZoneInfo>(z => z.MapId == 3)));
            Assert.Equal(3, (await moved).MapId);
            Assert.False(_release.Task.IsCompleted);
        }
        finally
        {
            _release.TrySetResult(); // 서버를 멈출 수 있게
        }

        Assert.True(Host(a).TryGetPlayer("slow", out _));
    }

    [Fact]
    public async Task Party_member_right_behind_the_leader_waits_for_the_instance()
    {
        var dungeon = new ZoneExit { X = 64.2f, Z = 60, Width = 4, Height = 8, TargetMapId = 3, Instance = ZoneInstanceMode.Party };
        await StartServerAsync("zone-a", [1], exits: [(1, dungeon)]);
        await StartServerAsync("zone-b", [3], options: o =>
        {
            var map = o.Zones.First(z => z.MapId == 3);
            map.InstanceOnly = true;
            map.ReturnMapId = 1;
        });
        var entry = Gateway().GetRequiredService<WorldEntryService>();
        try
        {
            var alice = await JoinAsync(entry, "alice");
            var bob = await JoinAsync(entry, "bob");
            await alice.Client.SendAsync(new PartyInvite { Target = "bob@1" });
            await bob.Client.SendAsync(new PartyRespond { From = (await bob.Client.WaitForAsync<PartyInvited>()).FromId, Accept = true });
            await alice.Client.WaitForAsync<PartyState>(s => s.Members.Count == 2);

            // 파티장의 인스턴스 기록이 아직 저장되지 않았을 때 파티원이 뒤따라 들어간다
            await StepIntoExitAsync(alice);
            await _stalled.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await StepIntoExitAsync(bob);
            await Task.Delay(300);
            _release.TrySetResult();

            var opened = await alice.Client.WaitForAsync<Transfer>();
            Assert.Equal(opened.Instance, (await bob.Client.WaitForAsync<Transfer>()).Instance);
            Assert.DoesNotContain(bob.Client.Received<PartyResult>(), r => r.Action == PartyActions.Instance);
        }
        finally
        {
            _release.TrySetResult();
        }
    }

    private async Task<(EntryClient Client, EnterResult At)> JoinAsync(WorldEntryService entry, string userId)
    {
        var grant = await EnterAsync(entry, userId, userId + "@1");
        var client = await ConnectAsync(grant.Port);
        var entered = await client.EnterAsync(grant.Ticket);
        Assert.True(entered.Ok);
        return (client, entered);
    }

    private static Task StepIntoExitAsync((EntryClient Client, EnterResult At) player)
        => player.Client.SendAsync(new MoveInput { Seq = 1, X = Q16.Encode(64.3f, 0, 128), Z = player.At.Spawn.Z });

    /// <summary>사용자 slow 의 잠금을 맵 3 으로 고칠 때만 멈춘다.</summary>
    private sealed class SlowSessions(IWorldSessionStore inner, Func<Task> stall) : IWorldSessionStore
    {
        public Task<WorldSessionLease?> TryAcquireAsync(WorldSessionLease lease, TimeSpan ttl, CancellationToken cancellationToken = default)
            => inner.TryAcquireAsync(lease, ttl, cancellationToken);

        public Task<WorldSessionLease?> GetAsync(string userId, CancellationToken cancellationToken = default) => inner.GetAsync(userId, cancellationToken);

        public async Task<bool> ReplaceAsync(WorldSessionLease lease, string expectedServerId, string expectedSessionId, TimeSpan ttl, CancellationToken cancellationToken = default)
        {
            if (lease is { UserId: "slow", MapId: 3 }) await stall();
            return await inner.ReplaceAsync(lease, expectedServerId, expectedSessionId, ttl, cancellationToken);
        }

        public Task<IReadOnlyList<string>> RefreshAsync(IReadOnlyCollection<WorldSessionLease> leases, TimeSpan ttl, CancellationToken cancellationToken = default)
            => inner.RefreshAsync(leases, ttl, cancellationToken);

        public Task<bool> ReleaseAsync(string userId, string serverId, string? sessionId, CancellationToken cancellationToken = default)
            => inner.ReleaseAsync(userId, serverId, sessionId, cancellationToken);
    }

    /// <summary>인스턴스를 처음 기록할 때 멈춘다.</summary>
    private sealed class SlowInstances(IWorldInstanceStore inner, Func<Task> stall) : IWorldInstanceStore
    {
        public Task<WorldInstanceClaim?> GetInstanceAsync(string owner, ushort mapId, CancellationToken cancellationToken = default)
            => inner.GetInstanceAsync(owner, mapId, cancellationToken);

        public async Task<WorldInstanceClaim?> ClaimInstanceAsync(string owner, WorldInstanceClaim claim, uint replacing, TimeSpan lease, CancellationToken cancellationToken = default)
        {
            await stall();
            return await inner.ClaimInstanceAsync(owner, claim, replacing, lease, cancellationToken);
        }

        public Task<bool> RenewInstanceAsync(string owner, ushort mapId, uint instance, TimeSpan lease, CancellationToken cancellationToken = default)
            => inner.RenewInstanceAsync(owner, mapId, instance, lease, cancellationToken);

        public Task ReleaseInstanceAsync(string owner, ushort mapId, uint instance, CancellationToken cancellationToken = default)
            => inner.ReleaseInstanceAsync(owner, mapId, instance, cancellationToken);
    }
}
