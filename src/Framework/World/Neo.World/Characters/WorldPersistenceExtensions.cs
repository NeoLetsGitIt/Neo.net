using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Economy;
using Neo.Economy.Contracts;
using Neo.Web.Errors;
using Neo.World;
using Neo.World.Characters;
using Neo.World.Entry;

namespace Microsoft.Extensions.DependencyInjection;

/// <summary>캐릭터 · 저장 등록 (M4).</summary>
public static class WorldCharacterServiceCollectionExtensions
{
    /// <summary>
    /// 캐릭터 테이블(TContext — OnModelCreating 에 <c>modelBuilder.AddNeoWorldCharacters()</c>)을 게이트웨이 · 존 서버에 붙인다:
    /// 저장소 <see cref="ICharacterStore"/>, 소유 확인 <see cref="StoreWorldCharacterResolver"/>(M3 의 기본 해석기 대신), 캐릭터 API 서비스.
    /// </summary>
    public static IServiceCollection AddNeoWorldCharacters<TContext>(this IServiceCollection services) where TContext : DbContext
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<ICharacterStore, EfCharacterStore<TContext>>();
        return services.AddNeoWorldCharactersCore();
    }

    /// <summary>캐릭터 저장소를 직접 준다 (테스트 · 개발: <see cref="InMemoryCharacterStore"/>).</summary>
    public static IServiceCollection UseWorldCharacterStore(this IServiceCollection services, ICharacterStore store)
    {
        services.Replace(ServiceDescriptor.Singleton(store));
        return services.AddNeoWorldCharactersCore();
    }

    private static IServiceCollection AddNeoWorldCharactersCore(this IServiceCollection services)
    {
        services.Replace(ServiceDescriptor.Singleton<IWorldCharacterResolver, StoreWorldCharacterResolver>());
        services.TryAddSingleton<WorldCharacterService>();
        return services;
    }
}

/// <summary><see cref="WorldBuilder"/> 이어 쓰기 — 존 서버의 저장.</summary>
public static class WorldPersistenceBuilderExtensions
{
    /// <summary>
    /// 존 서버에 저장 (M4): 입장 때 캐릭터 읽기, 바뀐 캐릭터 지연 저장(주기 · 퇴장 · 존 이동 · kick · 유예 끝 · 정상 종료), 골드 드롭 모아 원장 반영,
    /// 아이템 · 거래 원장 작업(<see cref="IWorldEconomy"/>). 설정 <c>Neo:World:Persistence</c>.
    /// 캐릭터 저장소(<c>AddNeoWorldCharacters&lt;TContext&gt;()</c>)와 원장(<c>AddNeoEconomy&lt;TContext&gt;()</c>)이 있어야 한다. 입장(<c>AddEntry</c>)도 붙인다.
    /// </summary>
    public static WorldBuilder AddPersistence(this WorldBuilder builder)
    {
        if (!builder.Services.Any(d => d.ServiceType == typeof(WorldEntryHost)))
        {
            builder.AddEntry();
        }

        var services = builder.Services;
        services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<WorldOptions>>().Value.Persistence;
            options.Validate();
            return new WorldCharacterSaver(sp.GetRequiredService<ICharacterStore>(), options, sp.GetRequiredService<ILogger<WorldCharacterSaver>>());
        });
        services.TryAddSingleton(sp => new LedgerWorldEconomy(
            sp.GetService<ILedgerService>() ?? throw new InvalidOperationException("AddPersistence 에는 원장이 필요합니다: services.AddNeoEconomy<TContext>()"),
            sp.GetRequiredService<IOptions<WorldOptions>>().Value.Persistence,
            sp.GetRequiredService<ILogger<LedgerWorldEconomy>>()));
        services.TryAddSingleton<IWorldEconomy>(sp => sp.GetRequiredService<LedgerWorldEconomy>());
        services.TryAddSingleton(sp => new WorldPersistence(
            sp.GetService<ICharacterStore>() ?? throw new InvalidOperationException("AddPersistence 에는 캐릭터 저장소가 필요합니다: services.AddNeoWorldCharacters<TContext>()"),
            sp.GetRequiredService<WorldCharacterSaver>(),
            sp.GetRequiredService<LedgerWorldEconomy>(),
            sp.GetRequiredService<IOptions<WorldOptions>>(),
            sp.GetRequiredService<ILogger<WorldPersistence>>()));
        return builder;
    }
}

/// <summary>캐릭터 API (게이트웨이).</summary>
public static class WorldCharacterEndpointExtensions
{
    /// <summary>
    /// 로그인한 회원의 캐릭터: <c>GET api/world/characters</c> · <c>POST api/world/characters {name}</c> (201 · 400 · 409 world.name_taken · world.character_limit) ·
    /// <c>DELETE api/world/characters/{id}</c> (204 · 404 · 409 world.character_online) · <c>GET api/world/characters/{id}/wallet</c> (원장 — 캐릭터의 골드 · 아이템).
    /// </summary>
    public static RouteGroupBuilder MapNeoWorldCharacterEndpoints(this IEndpointRouteBuilder endpoints)
    {
        _ = endpoints.ServiceProvider.GetService<WorldCharacterService>()
            ?? throw new InvalidOperationException("MapNeoWorldCharacterEndpoints 를 쓰려면 먼저 services.AddNeoWorldCharacters<TContext>() 를 호출하세요.");

        var group = endpoints.MapGroup(WorldCharacterRoutes.Characters).WithTags("World").RequireAuthorization();
        group.MapGet("", async (ClaimsPrincipal user, WorldCharacterService characters, CancellationToken ct)
                => UserId(user) is { } id ? Results.Ok((await characters.ListAsync(id, ct)).Select(c => c.ToDto()).ToList()) : Results.Unauthorized())
            .WithName("ListWorldCharacters").Produces<List<CharacterDto>>();

        group.MapPost("", async (CreateCharacterRequest request, ClaimsPrincipal user, WorldCharacterService characters, HttpContext http, CancellationToken ct) =>
            {
                if (UserId(user) is not { } id)
                {
                    return Results.Unauthorized();
                }

                var result = await characters.CreateAsync(id, request.Name, ct);
                return result.IsSuccess
                    ? Results.Created("/" + WorldCharacterRoutes.Characters + "/" + result.Value!.CharacterId, result.Value.ToDto())
                    : NeoResults.Problem(result.Error, http);
            })
            .WithName("CreateWorldCharacter").Produces<CharacterDto>(StatusCodes.Status201Created).ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("{characterId}", async (string characterId, ClaimsPrincipal user, WorldCharacterService characters, HttpContext http, CancellationToken ct) =>
            {
                if (UserId(user) is not { } id)
                {
                    return Results.Unauthorized();
                }

                var result = await characters.DeleteAsync(id, characterId, ct);
                return result.IsSuccess ? Results.NoContent() : NeoResults.Problem(result.Error, http);
            })
            .WithName("DeleteWorldCharacter").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        if (endpoints.ServiceProvider.GetService<ILedgerService>() is not null)
        {
            group.MapGet("{characterId}/wallet", async (string characterId, ClaimsPrincipal user, ICharacterStore store, ILedgerService ledger, CancellationToken ct) =>
                {
                    if (UserId(user) is not { } id)
                    {
                        return Results.Unauthorized();
                    }

                    if (!Guid.TryParse(characterId, out var guid) || await store.GetAsync(guid, ct) is not { } character || character.UserId != id)
                    {
                        return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "캐릭터를 찾을 수 없습니다.", type: WorldCharacterErrors.NotFound,
                            extensions: new Dictionary<string, object?> { ["code"] = WorldCharacterErrors.NotFound });
                    }

                    return Results.Ok(await ledger.GetWalletAsync(character.CharacterId, ct));
                })
                .WithName("GetWorldCharacterWallet").Produces<WalletDto>().ProducesProblem(StatusCodes.Status404NotFound);
        }

        return group;
    }

    private static string? UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
}
