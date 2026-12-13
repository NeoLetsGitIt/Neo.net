using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.Abstractions;

namespace Neo.Core.DependencyInjection;

/// <summary>구현 클래스에 붙이면 <see cref="NeoCoreServiceCollectionExtensions.AddNeoDependencies"/> 가 자동 등록한다.</summary>
public interface ITransientDependency
{
}

/// <inheritdoc cref="ITransientDependency"/>
public interface IScopedDependency
{
}

/// <inheritdoc cref="ITransientDependency"/>
public interface ISingletonDependency
{
}

public static class NeoCoreServiceCollectionExtensions
{
    /// <summary>모든 Neo 모듈이 공통으로 사용하는 기본 서비스를 등록한다 (중복 호출 안전).</summary>
    public static IServiceCollection AddNeoCore(this IServiceCollection services)
    {
        services.TryAddSingleton<IClock, SystemClock>();
        services.TryAddScoped<ICurrentUser, AnonymousCurrentUser>();
        services.TryAddScoped<IOwnerScope, OwnerScope>();
        return services;
    }

    /// <summary>
    /// 어셈블리에서 ITransientDependency / IScopedDependency / ISingletonDependency 를 구현한
    /// 클래스를 찾아 자신이 구현한 인터페이스와 자기 자신으로 등록한다.
    /// </summary>
    public static IServiceCollection AddNeoDependencies(this IServiceCollection services, params Assembly[] assemblies)
    {
        var markers = new[] { typeof(ITransientDependency), typeof(IScopedDependency), typeof(ISingletonDependency) };

        foreach (var type in assemblies.Distinct().SelectMany(a => a.GetTypes()))
        {
            if (!type.IsClass || type.IsAbstract || type.IsGenericTypeDefinition) continue;

            ServiceLifetime? lifetime =
                typeof(ISingletonDependency).IsAssignableFrom(type) ? ServiceLifetime.Singleton :
                typeof(IScopedDependency).IsAssignableFrom(type) ? ServiceLifetime.Scoped :
                typeof(ITransientDependency).IsAssignableFrom(type) ? ServiceLifetime.Transient : null;

            if (lifetime is null) continue;

            services.TryAdd(new ServiceDescriptor(type, type, lifetime.Value));

            foreach (var serviceType in type.GetInterfaces().Where(i => !markers.Contains(i) && !i.IsGenericTypeDefinition))
            {
                services.Add(lifetime == ServiceLifetime.Singleton
                    ? new ServiceDescriptor(serviceType, sp => sp.GetRequiredService(type), lifetime.Value)
                    : new ServiceDescriptor(serviceType, type, lifetime.Value));
            }
        }

        return services;
    }
}
