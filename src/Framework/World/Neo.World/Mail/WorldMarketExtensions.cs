using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.World.Auction;
using Neo.World.Mail;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>우편 · 경매장 등록 (M10).</summary>
public static class WorldMarketServiceCollectionExtensions
{
    /// <summary>
    /// 우편(TContext — OnModelCreating 에 <c>modelBuilder.AddNeoWorldMail()</c>)을 존 서버 · 게이트웨이에 붙인다.
    /// TContext 는 원장(<c>AddNeoEconomy&lt;TContext&gt;()</c>)과 같은 것이어야 한다 — 우편 행과 원장을 한 트랜잭션으로 쓴다.
    /// </summary>
    public static IServiceCollection AddNeoWorldMail<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IWorldMailService, EfMailService<TContext>>();
        return services;
    }

    /// <summary>
    /// 경매장(TContext — <c>modelBuilder.AddNeoWorldAuctions()</c>)을 붙인다. 물건 · 대금 · 환불을 우편으로 보내므로 우편도 함께 붙인다
    /// (<c>modelBuilder.AddNeoWorldMail()</c> 도 필요하다).
    /// </summary>
    public static IServiceCollection AddNeoWorldAuctions<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        services.AddNeoWorldMail<TContext>();
        services.TryAddSingleton<IWorldAuctionService, EfAuctionService<TContext>>();
        return services;
    }
}
