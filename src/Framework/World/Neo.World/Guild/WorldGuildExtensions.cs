using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.World.Guild;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>길드 저장소 등록 (M9).</summary>
public static class WorldGuildServiceCollectionExtensions
{
    /// <summary>
    /// 길드 테이블(TContext — OnModelCreating 에 <c>modelBuilder.AddNeoWorldGuilds()</c>)을 존 서버 · 게이트웨이에 붙인다.
    /// 존 서버는 저장(<c>AddPersistence</c> — 원장)과 함께여야 길드를 연다 (금고 · 만들기 비용). 게이트웨이는 길드에 있는 캐릭터를 지우지 않는다.
    /// </summary>
    public static IServiceCollection AddNeoWorldGuilds<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWorldGuildStore, EfGuildStore<TContext>>();
        return services;
    }

    /// <summary>길드 저장소를 직접 준다 (테스트 · 개발: <see cref="InMemoryGuildStore"/>).</summary>
    public static IServiceCollection UseWorldGuildStore(this IServiceCollection services, IWorldGuildStore store)
    {
        services.Replace(ServiceDescriptor.Singleton(store));
        return services;
    }
}
