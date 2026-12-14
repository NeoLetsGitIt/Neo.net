using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.DependencyInjection;
using Neo.Infrastructure.Caching;
using Neo.Infrastructure.Idempotency;
using Neo.Infrastructure.Locking;
using Neo.Infrastructure.Messaging;
using Neo.Infrastructure.Notifications;
using Neo.Infrastructure.Realtime;

namespace Neo.Infrastructure;

/// <summary>등록된 통합 이벤트 타입 목록 (브로커 소비자가 큐 바인딩에 사용).</summary>
public sealed class IntegrationEventTypeRegistry
{
    private readonly Dictionary<string, Type> _byName = new(StringComparer.Ordinal);

    public IReadOnlyCollection<string> Names => _byName.Keys;

    public void Add(Type eventType) => _byName[IntegrationEventNames.Of(eventType)] = eventType;

    public Type? Find(string? name) => name is not null && _byName.TryGetValue(name, out var t) ? t : null;
}

public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// 기본 인프라를 등록한다: 메모리 캐시, 프로세스 내 잠금, 프로세스 내 이벤트 버스, 개발용 알림 발송기, 실시간 알림(보내지 않음)·프레즌스(메모리).
    /// 어셈블리에서 IIntegrationEventHandler&lt;T&gt; 를 찾아 등록한다.
    /// 실제 구현은 AddNeoRedis / AddNeoRabbitMq / AddNeoSmtpEmail 로 교체한다 (호출 순서 무관).
    /// </summary>
    public static IServiceCollection AddNeoInfrastructure(this IServiceCollection services, Action<CacheOptions>? configureCache = null, params Assembly[] handlerAssemblies)
    {
        services.AddNeoCore();

        var cacheOptions = new CacheOptions();
        configureCache?.Invoke(cacheOptions);
        services.TryAddSingleton(cacheOptions);
        services.AddMemoryCache();
        services.TryAddSingleton<ICacheService, MemoryCacheService>();
        services.TryAddSingleton<IDistributedLock, InProcessDistributedLock>();
        services.TryAddSingleton<IIdempotencyStore>(_ => new InMemoryIdempotencyStore());

        services.TryAddSingleton<IEventBus, InMemoryEventBus>();
        services.TryAddSingleton<LoggingNotificationSender>();
        services.TryAddSingleton<IEmailSender>(sp => sp.GetRequiredService<LoggingNotificationSender>());
        services.TryAddSingleton<ISmsSender>(sp => sp.GetRequiredService<LoggingNotificationSender>());

        // 실시간 통신: Neo.Realtime(AddNeoRealtime) 이 SignalR 로, AddNeoRedis 가 프레즌스를 Redis 로 바꾼다
        services.TryAddSingleton<IRealtimeNotifier, NullRealtimeNotifier>();
        services.TryAddSingleton<IPresenceTracker, InMemoryPresenceTracker>();
        services.TryAddSingleton<IRealtimeConnectionManager, NullRealtimeConnectionManager>();

        services.AddNeoIntegrationEventHandlers(handlerAssemblies);
        return services;
    }

    /// <summary>IIntegrationEventHandler&lt;T&gt; 구현을 등록하고 이벤트 타입을 레지스트리에 기록한다.</summary>
    public static IServiceCollection AddNeoIntegrationEventHandlers(this IServiceCollection services, params Assembly[] assemblies)
    {
        var registry = GetOrAddRegistry(services);

        foreach (var type in assemblies.Distinct().SelectMany(a => a.GetTypes()))
        {
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition) continue;
            foreach (var serviceType in type.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>)))
            {
                services.TryAddEnumerable(ServiceDescriptor.Scoped(serviceType, type));
                registry.Add(serviceType.GetGenericArguments()[0]);
            }
        }

        return services;
    }

    /// <summary>
    /// ICacheService 를 IDistributedCache 기반으로 교체한다.
    /// 먼저 IDistributedCache 구현(예: AddStackExchangeRedisCache)을 등록해야 한다.
    /// </summary>
    public static IServiceCollection AddNeoDistributedCache(this IServiceCollection services)
    {
        services.TryAddSingleton(new CacheOptions());
        services.Replace(ServiceDescriptor.Singleton<ICacheService, DistributedCacheService>());
        return services;
    }

    private static IntegrationEventTypeRegistry GetOrAddRegistry(IServiceCollection services)
    {
        if (services.FirstOrDefault(d => d.ServiceType == typeof(IntegrationEventTypeRegistry))?.ImplementationInstance is IntegrationEventTypeRegistry existing)
            return existing;

        var registry = new IntegrationEventTypeRegistry();
        services.AddSingleton(registry);
        return registry;
    }
}
