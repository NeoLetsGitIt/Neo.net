using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.StackExchangeRedis;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Neo.Infrastructure.Caching;
using Neo.Infrastructure.Idempotency;
using Neo.Infrastructure.Locking;
using Neo.Infrastructure.RateLimiting;
using Neo.Infrastructure.Realtime;
using StackExchange.Redis;

namespace Neo.Infrastructure.Redis;

public sealed class RedisOptions
{
    public const string SectionName = "Neo:Redis";

    /// <summary>StackExchange.Redis 연결 문자열 (예: "localhost:6379,password=...,ssl=False").</summary>
    public string ConnectionString { get; set; } = "localhost:6379";

    /// <summary>서비스 간 키 충돌 방지용 접두사 (예: "heroes:").</summary>
    public string InstanceName { get; set; } = string.Empty;

    /// <summary>
    /// DataProtection 키(로그인 쿠키·위조 방지 토큰·이메일/2단계 인증 토큰 암호화)를 Redis 에 저장해 모든 인스턴스가 공유한다.
    /// 인스턴스가 여러 개(쿠버네티스 replicas, 로드밸런서 뒤 여러 서버)면 켜야 한다 — 끄면 다른 인스턴스로 간 요청의 쿠키를 풀지 못한다.
    /// 키는 "{InstanceName}DataProtection-Keys" 에 저장되므로 Redis 데이터를 영구 보존(AOF/RDB)할 것.
    /// </summary>
    public bool PersistDataProtectionKeys { get; set; }

    /// <summary>
    /// 프레즌스 연결의 임대 (기본 2분). 서버는 자기 연결의 임대를 Neo:Realtime:PresenceRefreshInterval(기본 30초)마다 늘린다 —
    /// 서버가 죽으면 그 서버의 연결은 이 시간 안에 접속자 목록 · 수에서 빠진다. 알림 간격보다 넉넉히 길게 (3배 이상).
    /// </summary>
    public TimeSpan PresenceLease { get; set; } = TimeSpan.FromMinutes(2);
}

/// <summary>Redis SET NX PX 기반 잠금. 해제 시 토큰을 비교해 자신이 건 잠금만 푼다.</summary>
public sealed class RedisDistributedLock : IDistributedLock
{
    private readonly IConnectionMultiplexer _redis;
    private readonly string _prefix;

    public RedisDistributedLock(IConnectionMultiplexer redis, RedisOptions options)
    {
        _redis = redis;
        _prefix = options.InstanceName + "lock:";
    }

    public async Task<IAsyncDisposable?> TryAcquireAsync(string key, TimeSpan expiry, CancellationToken cancellationToken = default)
    {
        var db = _redis.GetDatabase();
        var redisKey = new RedisKey(_prefix + key);
        var token = Guid.NewGuid().ToString("N");

        var acquired = await db.LockTakeAsync(redisKey, token, expiry).ConfigureAwait(false);
        return acquired ? new Releaser(db, redisKey, token) : null;
    }

    private sealed class Releaser : IAsyncDisposable
    {
        private readonly IDatabase _db;
        private readonly RedisKey _key;
        private readonly string _token;

        public Releaser(IDatabase db, RedisKey key, string token)
        {
            _db = db;
            _key = key;
            _token = token;
        }

        public async ValueTask DisposeAsync() => await _db.LockReleaseAsync(_key, _token).ConfigureAwait(false);
    }
}

public static class RedisExtensions
{
    /// <summary>
    /// 설정 <c>Neo:Redis</c> 이 있으면 Redis 를 켜고 true. 섹션이 없거나 ConnectionString 를 빈 값으로 두면 아무것도 바꾸지 않는다.
    /// </summary>
    public static bool AddNeoRedisIfConfigured(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(RedisOptions.SectionName);
        if (!section.Exists() || section[nameof(RedisOptions.ConnectionString)] is { Length: 0 }) return false;
        services.AddNeoRedis(section.Bind);
        return true;
    }

    /// <summary>
    /// Redis 를 분산 캐시(ICacheService), 분산 잠금(IDistributedLock), 실시간 프레즌스(IPresenceTracker), 멱등 키 저장소(IIdempotencyStore),
    /// 요청 제한 저장소(IDistributedRateLimitStore — Neo:Web:RateLimit:Store 가 Redis 일 때 씀)로 등록한다.
    /// 연결은 처음 사용할 때 맺으며, Redis 가 내려가 있어도 앱 시작은 막지 않는다 (abortConnect=false).
    /// </summary>
    public static IServiceCollection AddNeoRedis(this IServiceCollection services, Action<RedisOptions> configure)
    {
        var options = new RedisOptions();
        configure(options);

        services.AddSingleton(options);
        services.TryAddSingleton<IConnectionMultiplexer>(_ =>
        {
            var config = ConfigurationOptions.Parse(options.ConnectionString);
            config.AbortOnConnectFail = false;
            return ConnectionMultiplexer.Connect(config);
        });

        services.AddStackExchangeRedisCache(o => o.InstanceName = options.InstanceName);
        services.AddOptions<RedisCacheOptions>()
            .Configure<IServiceProvider>((o, sp) => o.ConnectionMultiplexerFactory = () => Task.FromResult(sp.GetRequiredService<IConnectionMultiplexer>()));

        services.AddNeoDistributedCache();
        services.Replace(ServiceDescriptor.Singleton<IDistributedLock, RedisDistributedLock>());
        services.Replace(ServiceDescriptor.Singleton<IPresenceTracker, RedisPresenceTracker>());   // 실시간 접속자 (Neo.Realtime)
        services.Replace(ServiceDescriptor.Singleton<IIdempotencyStore, RedisIdempotencyStore>()); // Idempotency-Key (Neo.Web)
        services.Replace(ServiceDescriptor.Singleton<IDistributedRateLimitStore, RedisRateLimitStore>()); // 서버 간 요청 제한 (Neo:Web:RateLimit:Store = Redis)

        if (options.PersistDataProtectionKeys)
        {
            // 파일 저장(Neo:Web:DataProtectionKeysPath)보다 나중에 적용되도록 PostConfigure 로 저장소를 바꾼다.
            services.AddDataProtection();
            services.AddOptions<KeyManagementOptions>()
                .PostConfigure<IServiceProvider>((o, sp) => o.XmlRepository = new RedisXmlRepository(
                    () => sp.GetRequiredService<IConnectionMultiplexer>().GetDatabase(),
                    options.InstanceName + "DataProtection-Keys"));
        }

        return services;
    }
}
