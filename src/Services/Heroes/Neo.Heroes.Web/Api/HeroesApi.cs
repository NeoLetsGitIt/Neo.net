using Neo.Core.Paging;
using Neo.Heroes.Application;
using Neo.Heroes.Contracts;
using Neo.Web.Errors;

namespace Neo.Heroes.Web.Api;

/// <summary>
/// Heroes REST API (Minimal API). 조회는 공개, 변경은 로그인(쿠키 또는 JWT) 필요.
/// WithName 은 OpenAPI operationId 가 되어 TS 클라이언트 생성기(orval)의 함수·훅 이름이 된다 (예: GetHeroes → useGetHeroes).
/// </summary>
public static class HeroesApi
{
    public static IEndpointRouteBuilder MapHeroesApi(this IEndpointRouteBuilder app)
    {
        var heroes = app.MapGroup(HeroRoutes.Heroes).WithTags("Heroes");

        heroes.MapGet("", async (string? q, int? page, int? size, IHeroService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.SearchAsync(q, new PageRequest(page ?? 1, size ?? 20), ct), http))
            .WithName("GetHeroes").Produces<PagedResult<HeroDto>>().ProducesValidationProblem();

        heroes.MapGet("comics", async (IHeroService service, CancellationToken ct)
            => Results.Ok(await service.ListComicsAsync(ct)))
            .WithName("GetComics").Produces<IReadOnlyList<ComicDto>>();

        heroes.MapGet("{id:int}", async (int id, IHeroService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.GetAsync(id, ct), http))
            .WithName("GetHero").Produces<HeroDto>().ProducesProblem(StatusCodes.Status404NotFound);

        heroes.MapPost("", async (SaveHeroRequest request, IHeroService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/{HeroRoutes.Hero(result.Value.Id)}", result.Value)
                : NeoResults.Problem(result.Error, http);
        }).RequireAuthorization()
            .WithName("CreateHero").Produces<HeroDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        heroes.MapPut("{id:int}", async (int id, SaveHeroRequest request, IHeroService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.UpdateAsync(id, request, ct), http)).RequireAuthorization()
            .WithName("UpdateHero").Produces<HeroDto>()
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        heroes.MapDelete("{id:int}", async (int id, IHeroService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.DeleteAsync(id, ct), http)).RequireAuthorization()
            .WithName("DeleteHero").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
