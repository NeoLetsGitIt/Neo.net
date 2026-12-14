using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Neo.Economy.Contracts;
using Neo.Economy.Outbox;
using Neo.Web.Errors;

namespace Neo.Economy;

public static class EconomyModelBuilderExtensions
{
    /// <summary>원장 테이블(NeoAssetBalances · NeoLedgerOperations · NeoLedgerEntries)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoEconomy(this ModelBuilder builder)
    {
        EconomyModel.Configure(builder);
        return builder;
    }

    /// <summary>아웃박스 테이블(NeoOutboxMessages)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoOutbox(this ModelBuilder builder)
    {
        NeoOutboxMessage.Configure(builder);
        return builder;
    }
}

public static class EconomyServiceCollectionExtensions
{
    /// <summary>
    /// 재화 · 아이템 원장 <see cref="ILedgerService"/> 를 TContext 위에 등록한다 (설정 <c>Neo:Economy</c>).
    /// TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoEconomy()</c> 가 있어야 한다.
    /// </summary>
    public static IServiceCollection AddNeoEconomy<TContext>(this IServiceCollection services, IConfiguration? configuration = null, Action<EconomyOptions>? configure = null)
        where TContext : DbContext
    {
        var options = new EconomyOptions();
        configuration?.GetSection(EconomyOptions.SectionName).Bind(options);
        configure?.Invoke(options);
        if (options.MaxConcurrencyRetries < 0) throw new InvalidOperationException("Neo:Economy:MaxConcurrencyRetries 는 0 이상이어야 합니다.");
        if (options.MaxChangesPerOperation < 1) throw new InvalidOperationException("Neo:Economy:MaxChangesPerOperation 은 1 이상이어야 합니다.");

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ILedgerService, LedgerService<TContext>>();
        return services;
    }

    /// <summary>
    /// 트랜잭션 아웃박스 발행기를 등록한다 (설정 <c>Neo:Outbox</c>). TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoOutbox()</c>,
    /// 서비스에 <c>IEventBus</c>(AddNeoInfrastructure · AddNeoRabbitMq) 가 있어야 한다.
    /// 이벤트는 <c>db.AddOutboxEvent(e)</c> 로 넣고 같은 SaveChanges 로 저장한다.
    /// </summary>
    public static IServiceCollection AddNeoOutbox<TContext>(this IServiceCollection services, IConfiguration? configuration = null, Action<OutboxOptions>? configure = null)
        where TContext : DbContext
    {
        var options = new OutboxOptions();
        configuration?.GetSection(OutboxOptions.SectionName).Bind(options);
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOutboxProcessor, OutboxProcessor<TContext>>();
        if (options.RunPublisher)
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OutboxPublisherService>());
        return services;
    }
}

public static class EconomyEndpointExtensions
{
    /// <summary>
    /// 원장 API: 로그인한 회원의 <c>GET api/economy/me</c> · <c>GET api/economy/me/ledger</c>,
    /// 관리자(<see cref="EconomyOptions.AdminRole"/>)의 회원별 조회와 지급 · 회수 <c>POST api/admin/economy/users/{userId}/operations</c>.
    /// 재화를 쓰는 게임 로직(상점 · 보상)은 API 가 아니라 서버 코드에서 <see cref="ILedgerService"/> 로 한다.
    /// </summary>
    public static IEndpointRouteBuilder MapNeoEconomyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var options = endpoints.ServiceProvider.GetService<EconomyOptions>()
            ?? throw new InvalidOperationException("MapNeoEconomyEndpoints 를 쓰려면 먼저 services.AddNeoEconomy<TContext>() 를 호출하세요.");

        var me = endpoints.MapGroup(string.Empty).WithTags("Economy").RequireAuthorization();
        me.MapGet(EconomyRoutes.MyWallet, async (ClaimsPrincipal user, ILedgerService ledger, CancellationToken ct)
            => UserId(user) is { } id ? Results.Ok(await ledger.GetWalletAsync(id, ct)) : Results.Unauthorized())
            .WithName("GetMyWallet").Produces<WalletDto>();
        me.MapGet(EconomyRoutes.MyLedger, async (ClaimsPrincipal user, long? before, int? take, ILedgerService ledger, CancellationToken ct)
            => UserId(user) is { } id ? Results.Ok(await ledger.GetLedgerAsync(id, before, take ?? 50, ct)) : Results.Unauthorized())
            .WithName("GetMyLedger").Produces<LedgerPageDto>();

        var admin = endpoints.MapGroup(string.Empty).WithTags("Economy").RequireAuthorization(p => p.RequireRole(options.AdminRole));
        admin.MapGet(EconomyRoutes.UserWallet, async (string userId, ILedgerService ledger, CancellationToken ct)
            => Results.Ok(await ledger.GetWalletAsync(userId, ct)))
            .WithName("GetUserWallet").Produces<WalletDto>();
        admin.MapGet(EconomyRoutes.UserLedger, async (string userId, long? before, int? take, ILedgerService ledger, CancellationToken ct)
            => Results.Ok(await ledger.GetLedgerAsync(userId, before, take ?? 50, ct)))
            .WithName("GetUserLedger").Produces<LedgerPageDto>();
        admin.MapPost(EconomyRoutes.UserOperations, async (string userId, LedgerOperationRequest request, ClaimsPrincipal user, ILedgerService ledger, HttpContext http, CancellationToken ct)
            => NeoResults.From(await ledger.ApplyAsync(new LedgerOperation(userId, request.Reason, request.ReferenceId, request.Changes ?? [])
            {
                Note = request.Note,
                ActorId = UserId(user),
            }, ct), http))
            .WithName("ApplyUserLedgerOperation").Produces<LedgerReceiptDto>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        return endpoints;
    }

    private static string? UserId(ClaimsPrincipal user)
        => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
}
