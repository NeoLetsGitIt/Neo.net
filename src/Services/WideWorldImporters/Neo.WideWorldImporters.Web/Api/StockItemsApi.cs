using Neo.Core.Paging;
using Neo.WideWorldImporters.Application;
using Neo.WideWorldImporters.Contracts;
using Neo.Web.Errors;

namespace Neo.WideWorldImporters.Web.Api;

/// <summary>
/// 재고 품목 REST API. 조회는 공개, 변경은 로그인(쿠키 또는 JWT) 필요.
/// WithName 은 OpenAPI operationId 가 되어 TS SDK(orval)의 함수·훅 이름이 된다 (GetStockItems → useGetStockItems).
/// </summary>
public static class StockItemsApi
{
    public static IEndpointRouteBuilder MapWideWorldImportersApi(this IEndpointRouteBuilder app)
    {
        var items = app.MapGroup(StockItemRoutes.StockItems).WithTags("StockItems");

        items.MapGet("", async (string? q, int? supplierId, int? page, int? size, IStockItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.SearchAsync(q, supplierId, new PageRequest(page ?? 1, size ?? 20), ct), http))
            .WithName("GetStockItems").Produces<PagedResult<StockItemDto>>().ProducesValidationProblem();

        items.MapGet("lookups", async (IStockItemService service, CancellationToken ct)
            => Results.Ok(await service.GetLookupsAsync(ct)))
            .WithName("GetStockItemLookups").Produces<StockItemLookupsDto>();

        items.MapGet("{id:int}", async (int id, IStockItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.GetAsync(id, ct), http))
            .WithName("GetStockItem").Produces<StockItemDto>().ProducesProblem(StatusCodes.Status404NotFound);

        items.MapPost("", async (SaveStockItemRequest request, IStockItemService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/{StockItemRoutes.StockItem(result.Value.Id)}", result.Value)
                : NeoResults.Problem(result.Error, http);
        }).RequireAuthorization()
            .WithName("CreateStockItem").Produces<StockItemDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        items.MapPut("{id:int}", async (int id, SaveStockItemRequest request, IStockItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.UpdateAsync(id, request, ct), http)).RequireAuthorization()
            .WithName("UpdateStockItem").Produces<StockItemDto>()
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        items.MapDelete("{id:int}", async (int id, IStockItemService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.DeleteAsync(id, ct), http)).RequireAuthorization()
            .WithName("DeleteStockItem").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
