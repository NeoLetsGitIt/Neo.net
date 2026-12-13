using System.Collections.Concurrent;

namespace Neo.Infrastructure.Locking;

/// <summary>
/// 분산 잠금. 서버가 여러 대일 때 "한 곳에서만 실행"되어야 하는 작업(정산 배치, 재고 차감 등)에 사용한다.
/// 기본 구현은 프로세스 내 잠금이며, AddNeoRedis 가 Redis 구현으로 교체한다.
/// <code>
/// await using var handle = await locks.TryAcquireAsync("settlement:2026-11", TimeSpan.FromMinutes(5));
/// if (handle is null) return; // 다른 인스턴스가 실행 중
/// </code>
/// </summary>
public interface IDistributedLock
{
    /// <summary>잠금을 얻으면 해제용 핸들을, 이미 잠겨 있으면 null 을 반환한다. 만료 시간이 지나면 자동 해제된다.</summary>
    Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default);
}

public sealed class InProcessDistributedLock : IDistributedLock
{
    private readonly ConcurrentDictionary<string, (string Token, DateTime ExpiresAtUtc)> _locks = new();

    public Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        var token = Guid.NewGuid().ToString("N");
        var now = DateTime.UtcNow;
        var entry = (token, now.Add(expiry));

        var acquired = _locks.TryAdd(key, entry)
                       || (_locks.TryGetValue(key, out var existing) && existing.ExpiresAtUtc <= now && _locks.TryUpdate(key, entry, existing));

        return Task.FromResult<IAsyncDisposable?>(acquired ? new Releaser(this, key, token) : null);
    }

    private sealed class Releaser : IAsyncDisposable
    {
        private readonly InProcessDistributedLock _owner;
        private readonly string _key;
        private readonly string _token;

        public Releaser(InProcessDistributedLock owner, string key, string token)
        {
            _owner = owner;
            _key = key;
            _token = token;
        }

        public ValueTask DisposeAsync()
        {
            if (_owner._locks.TryGetValue(_key, out var current) && current.Token == _token)
                _owner._locks.TryRemove(new KeyValuePair<string, (string, DateTime)>(_key, current));
            return ValueTask.CompletedTask;
        }
    }
}
