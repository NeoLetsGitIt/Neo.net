using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;

namespace Neo.Infrastructure.Caching;

/// <summary>
/// 캐시 추상화. 기본은 메모리 캐시이며, Redis 등을 쓰려면 IDistributedCache 를 등록하고
/// <see cref="DistributedCacheService"/> 로 교체한다 (AddNeoDistributedCache).
/// </summary>
public interface ICacheService
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default);

    Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken cancellationToken = default);

    /// <summary>캐시에 없으면 factory 로 만들고 저장한다. 같은 키의 동시 생성은 한 번만 실행된다.</summary>
    Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, CancellationToken cancellationToken = default);

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

public sealed class CacheOptions
{
    public TimeSpan DefaultTtl { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>서비스 간 키 충돌 방지용 접두사.</summary>
    public string KeyPrefix { get; set; } = string.Empty;
}

public sealed class MemoryCacheService : ICacheService
{
    private readonly IMemoryCache _cache;
    private readonly CacheOptions _options;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

    public MemoryCacheService(IMemoryCache cache, CacheOptions options)
    {
        _cache = cache;
        _options = options;
    }

    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
        => Task.FromResult(_cache.TryGetValue(Key(key), out T? value) ? value : default);

    public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        _cache.Set(Key(key), value, ttl ?? _options.DefaultTtl);
        return Task.CompletedTask;
    }

    public async Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        var fullKey = Key(key);
        if (_cache.TryGetValue(fullKey, out T? cached)) return cached!;

        var gate = _locks.GetOrAdd(fullKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(fullKey, out cached)) return cached!;
            var value = await factory(cancellationToken).ConfigureAwait(false);
            _cache.Set(fullKey, value, ttl ?? _options.DefaultTtl);
            return value;
        }
        finally
        {
            gate.Release();
        }
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _cache.Remove(Key(key));
        return Task.CompletedTask;
    }

    private string Key(string key) => _options.KeyPrefix + key;
}

/// <summary>IDistributedCache(Redis, SQL Server 등) 위에서 JSON 직렬화로 동작하는 캐시.</summary>
public sealed class DistributedCacheService : ICacheService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IDistributedCache _cache;
    private readonly CacheOptions _options;

    public DistributedCacheService(IDistributedCache cache, CacheOptions options)
    {
        _cache = cache;
        _options = options;
    }

    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default)
    {
        var bytes = await _cache.GetAsync(Key(key), cancellationToken).ConfigureAwait(false);
        return bytes is null ? default : JsonSerializer.Deserialize<T>(bytes, Json);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
        => _cache.SetAsync(Key(key), JsonSerializer.SerializeToUtf8Bytes(value, Json),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl ?? _options.DefaultTtl }, cancellationToken);

    public async Task<T> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T>> factory, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
    {
        var bytes = await _cache.GetAsync(Key(key), cancellationToken).ConfigureAwait(false);
        if (bytes is not null) return JsonSerializer.Deserialize<T>(bytes, Json)!;

        var value = await factory(cancellationToken).ConfigureAwait(false);
        await SetAsync(key, value, ttl, cancellationToken).ConfigureAwait(false);
        return value;
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => _cache.RemoveAsync(Key(key), cancellationToken);

    private string Key(string key) => _options.KeyPrefix + key;
}
