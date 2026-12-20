namespace Neo.World.Entry;

/// <summary>인스턴스 기록 (메모리) — 한 프로세스 안의 여러 "서버"가 공유한다 (테스트 · 서버 1대).</summary>
public sealed partial class InMemoryWorldBackplane : IWorldInstanceStore
{
    private readonly Dictionary<(string Owner, ushort Map), (WorldInstanceClaim Claim, DateTimeOffset Expires)> _instances = new();

    public Task<WorldInstanceClaim?> GetInstanceAsync(string owner, ushort mapId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(Live(owner, mapId));
        }
    }

    public Task<WorldInstanceClaim?> ClaimInstanceAsync(string owner, WorldInstanceClaim claim, uint replacing, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var current = Live(owner, claim.MapId);
            if ((current is null && replacing == 0) || (current is not null && current.Instance == replacing))
            {
                _instances[(owner, claim.MapId)] = (claim, _time.GetUtcNow() + lease);
                return Task.FromResult<WorldInstanceClaim?>(claim);
            }

            return Task.FromResult(current);
        }
    }

    public Task<bool> RenewInstanceAsync(string owner, ushort mapId, uint instance, TimeSpan lease, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (Live(owner, mapId) is { } current && current.Instance == instance)
            {
                _instances[(owner, mapId)] = (current, _time.GetUtcNow() + lease);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }
    }

    public Task ReleaseInstanceAsync(string owner, ushort mapId, uint instance, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (Live(owner, mapId) is { } current && current.Instance == instance)
            {
                _instances.Remove((owner, mapId));
            }

            return Task.CompletedTask;
        }
    }

    private WorldInstanceClaim? Live(string owner, ushort mapId)
    {
        if (!_instances.TryGetValue((owner, mapId), out var entry))
        {
            return null;
        }

        if (entry.Expires <= _time.GetUtcNow())
        {
            _instances.Remove((owner, mapId));
            return null;
        }

        return entry.Claim;
    }
}
