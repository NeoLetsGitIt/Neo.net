using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Realtime;
using Neo.World;
using Neo.World.Auction;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Guild;
using Neo.World.Mail;
using Neo.World.Party;
using Neo.World.Quest;
using Neo.World.Storage;
using Neo.World.Trade;

// 등록 확장은 받는 쪽에서 using 없이 보이도록 Microsoft.Extensions.DependencyInjection 에 둔다 (다른 Neo 모듈과 같음)
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>월드 입장 (§6): 게이트웨이 · 존 서버 등록과 입장 API.</summary>
public static class WorldEntryServiceCollectionExtensions
{
    /// <summary>
    /// 게이트웨이(로그인 · API 서비스)에 월드 입장을 붙인다: 디렉터리 배치 · 티켓 발급(<see cref="WorldEntryService"/>),
    /// 캐릭터 해석(<see cref="IWorldCharacterResolver"/> — 기본은 캐릭터 ID = 사용자 ID), 제재 시 모든 존 서버의 월드 세션 끊기.
    /// 존 서버가 여러 대면 <see cref="UseRedisWorldBackplane"/> 를 함께 (기본은 프로세스 메모리 — 같은 프로세스의 존 서버만).
    /// 입장 API 는 <see cref="WorldEndpointExtensions.MapNeoWorldEndpoints"/>.
    /// </summary>
    public static IServiceCollection AddNeoWorldGateway(this IServiceCollection services, IConfiguration configuration)
    {
        services.BindWorldOptions(configuration);
        return services.AddNeoWorldEntryCore();
    }

    internal static IServiceCollection AddNeoWorldEntryCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InMemoryWorldBackplane>(sp => new InMemoryWorldBackplane(sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<IWorldDirectory>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldTicketStore>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldSessionStore>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldBus>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldBorderBus>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<Neo.World.Party.IWorldPartyStore>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldInstanceStore>(sp => sp.GetRequiredService<InMemoryWorldBackplane>());
        services.TryAddSingleton<IWorldCharacterResolver, DefaultWorldCharacterResolver>();
        services.TryAddSingleton<WorldPlacement>();
        services.TryAddSingleton<WorldEntryService>();

        // 제재(SanctionService) 가 실시간 연결과 함께 월드 세션도 끊는다 ("sanctioned")
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAdditionalConnectionManager, WorldConnectionManager>());
        return services;
    }

    /// <summary>
    /// 디렉터리 · 티켓 · 세션 잠금 · 서버 간 메시지를 Redis 로 (존 서버 여러 대 + 게이트웨이). <c>AddNeoRedis</c> 가 먼저 있어야 한다.
    /// </summary>
    public static IServiceCollection UseRedisWorldBackplane(this IServiceCollection services)
    {
        services.TryAddSingleton<RedisWorldBackplane>();
        services.Replace(ServiceDescriptor.Singleton<IWorldDirectory>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<IWorldTicketStore>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<IWorldSessionStore>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<IWorldBus>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<IWorldBorderBus>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<Neo.World.Party.IWorldPartyStore>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        services.Replace(ServiceDescriptor.Singleton<IWorldInstanceStore>(sp => sp.GetRequiredService<RedisWorldBackplane>()));
        return services;
    }

    /// <summary>
    /// 같은 메모리 백플레인을 쓴다 (테스트: 한 프로세스에 게이트웨이 · 존 서버 여러 대).
    /// </summary>
    public static IServiceCollection UseWorldBackplane(this IServiceCollection services, InMemoryWorldBackplane backplane)
    {
        services.Replace(ServiceDescriptor.Singleton(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldDirectory>(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldTicketStore>(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldSessionStore>(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldBus>(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldBorderBus>(backplane));
        services.Replace(ServiceDescriptor.Singleton<Neo.World.Party.IWorldPartyStore>(backplane));
        services.Replace(ServiceDescriptor.Singleton<IWorldInstanceStore>(backplane));
        return services;
    }
}

/// <summary>입장 API.</summary>
public static class WorldEndpointExtensions
{
    /// <summary>
    /// <c>POST api/world/enter { characterId }</c> → <c>{ host, port, wsUrl, ticket, mapId, channel, instance, expiresInSeconds }</c> (로그인 필요).
    /// 제재 · 최소 버전은 <c>UseNeoWeb</c> 의 미들웨어가, 요청 제한은 <paramref name="rateLimitPolicy"/> 가 막는다.
    /// 404 <c>world.character_not_found</c> · 503 <c>world.no_server</c>.
    /// </summary>
    public static RouteHandlerBuilder MapNeoWorldEndpoints(this IEndpointRouteBuilder endpoints, string? rateLimitPolicy = null)
    {
        _ = endpoints.ServiceProvider.GetService<WorldEntryService>()
            ?? throw new InvalidOperationException("MapNeoWorldEndpoints 를 쓰려면 먼저 services.AddNeoWorldGateway(configuration) 를 호출하세요.");

        var enter = endpoints.MapPost(WorldRoutes.Enter, async (WorldEnterRequest request, ClaimsPrincipal user, WorldEntryService entry, CancellationToken ct) =>
            {
                var userId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
                if (userId is null)
                {
                    return Results.Unauthorized();
                }

                if (string.IsNullOrWhiteSpace(request.CharacterId))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["characterId"] = ["characterId 가 필요합니다."] });
                }

                var result = await entry.EnterAsync(userId, request.CharacterId, ct);
                return result switch
                {
                    { Grant: { } grant } => Results.Ok(grant),
                    { Error: WorldEntryErrors.CharacterNotFound } => Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "캐릭터를 찾을 수 없습니다.", type: WorldEntryErrors.CharacterNotFound,
                        extensions: new Dictionary<string, object?> { ["code"] = WorldEntryErrors.CharacterNotFound }),
                    _ => Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable, title: "들어갈 수 있는 존 서버가 없습니다. 잠시 뒤 다시 시도하세요.", type: WorldEntryErrors.NoServer,
                        extensions: new Dictionary<string, object?> { ["code"] = WorldEntryErrors.NoServer }),
                };
            })
            .RequireAuthorization()
            .WithTags("World")
            .WithName("EnterWorld")
            .Produces<WorldEntryGrant>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        if (!string.IsNullOrEmpty(rateLimitPolicy))
        {
            enter.RequireRateLimiting(rateLimitPolicy);
        }

        return enter;
    }
}

/// <summary>입장 API 경로.</summary>
public static class WorldRoutes
{
    public const string Enter = "api/world/enter";
}

/// <summary>입장 요청 본문.</summary>
public sealed record WorldEnterRequest(string CharacterId);

/// <summary>
/// 제재 등으로 사용자를 끊을 때 모든 존 서버의 월드 세션도 끊는다 (서버 간 메시지로 알림, 존 서버는 매 패킷 DB 를 보지 않는다).
/// </summary>
public sealed class WorldConnectionManager(IWorldBus bus) : IAdditionalConnectionManager
{
    public Task DisconnectUserAsync(string userId, string reason, CancellationToken cancellationToken = default)
        => bus.PublishAsync(null, new WorldBusMessage { Kind = WorldBusMessageKind.Kick, UserId = userId, Reason = reason }, cancellationToken);
}

/// <summary><see cref="WorldBuilder"/> 이어 쓰기 (존 서버).</summary>
public static class WorldEntryBuilderExtensions
{
    /// <summary>
    /// 존 서버에 입장 (M3): 게이트웨이 티켓 소비 · 월드 세션 잠금 · 중복 접속 · 제재 kick · 재접속 유예 · 존 이동, 디렉터리 등록.
    /// 설정 <c>Neo:World:Entry</c>. 존(<see cref="WorldBuilder.AddZones"/>)도 붙인다.
    /// </summary>
    public static WorldBuilder AddEntry(this WorldBuilder builder)
    {
        if (!builder.Services.Any(d => d.ServiceType == typeof(Neo.World.Zones.WorldZones)))
        {
            builder.AddZones();
        }

        builder.Services.AddNeoWorldEntryCore();
        builder.Services.TryAddSingleton<WorldPlayers>();
        builder.Services.TryAddSingleton<WorldFeatureContext>();
        builder.Services.TryAddSingleton<WorldUserRouter>(sp => new WorldUserRouter(
            sp.GetRequiredService<IWorldBus>(), sp.GetRequiredService<IWorldSessionStore>(), sp.GetRequiredService<WorldPlayers>(), sp.GetRequiredService<ILogger<WorldUserRouter>>()));

        // 부르는 순서 = 등록한 순서 (능력치 · 가방이 먼저)
        builder.AddFeature<WorldInventory>()
            .AddFeature<WorldPartyFeature>()
            .AddFeature<WorldRewards>()
            .AddFeature<WorldGuildFeature>()
            .AddFeature<WorldTradeFeature>()
            .AddFeature<WorldQuestFeature>()
            .AddFeature<WorldStorageFeature>()
            .AddFeature<WorldAuctionFeature>()
            .AddFeature<WorldMailFeature>();
        builder.Services.TryAddSingleton<WorldEntryHost>();
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, WorldEntryHostRunner>());
        return builder;
    }

    /// <summary>
    /// 콘텐츠 기능을 붙인다 (싱글턴 — <see cref="WorldFeature"/>). 프레임워크의 기능(우편 · 거래 …)과 같은 방법이며, 게임의 기능은 그 뒤에 불린다.
    /// <see cref="AddEntry"/> 뒤에 부른다. 같은 형식을 두 번 붙여도 하나다.
    /// </summary>
    public static WorldBuilder AddFeature<TFeature>(this WorldBuilder builder) where TFeature : WorldFeature
    {
        if (!builder.Services.Any(d => d.ServiceType == typeof(TFeature)))
        {
            builder.Services.AddSingleton<TFeature>();
            builder.Services.AddSingleton<WorldFeature>(sp => sp.GetRequiredService<TFeature>());
        }

        return builder;
    }
}

/// <summary><see cref="WorldEntryHost"/> 를 호스티드 서비스로 (같은 인스턴스를 서비스로도 꺼낼 수 있게).</summary>
internal sealed class WorldEntryHostRunner(WorldEntryHost host) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => host.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => host.StopAsync(cancellationToken);
}
