using Neo.Core.Paging;
using Neo.Starter.Application;
using Neo.Starter.Contracts;
using Neo.Web.Errors;

namespace Neo.Starter.Web.Api;

/// <summary>
/// REST API (Minimal API). 조회는 공개, 변경은 로그인(쿠키 또는 JWT) 필요.
/// WithName 은 OpenAPI operationId 가 되어 TS 클라이언트(orval)의 함수·훅 이름이 된다 (GetItems → useGetItems).
/// </summary>
public static class ItemsApi
{
    public static IEndpointRouteBuilder MapItemsApi(this IEndpointRouteBuilder app)
    {
        var items = app.MapGroup(ItemRoutes.Items).WithTags("Items");

        items.MapGet("", async (string? q, int? page, int? size, IItemService service, StarterRules rules, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.SearchAsync(q, new PageRequest(page ?? 1, size ?? rules.Items.PageSize), ct), http))
            .WithName("GetItems").Produces<PagedResult<ItemDto>>().ProducesValidationProblem();

        items.MapGet("{id:int}", async (int id, IItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.GetAsync(id, ct), http))
            .WithName("GetItem").Produces<ItemDto>().ProducesProblem(StatusCodes.Status404NotFound);

        items.MapPost("", async (SaveItemRequest request, IItemService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/{ItemRoutes.Item(result.Value.Id)}", result.Value)
                : NeoResults.Problem(result.Error, http);
        }).RequireAuthorization()
            .WithName("CreateItem").Produces<ItemDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        items.MapPut("{id:int}", async (int id, SaveItemRequest request, IItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.UpdateAsync(id, request, ct), http)).RequireAuthorization()
            .WithName("UpdateItem").Produces<ItemDto>()
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        items.MapDelete("{id:int}", async (int id, IItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.DeleteAsync(id, ct), http)).RequireAuthorization()
            .WithName("DeleteItem").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
