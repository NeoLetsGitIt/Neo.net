using Neo.AdventureWorks.Application;
using Neo.AdventureWorks.Contracts;
using Neo.Core.Paging;
using Neo.Web.Errors;

namespace Neo.AdventureWorks.Web.Api;

/// <summary>
/// 제품 REST API. 조회는 공개, 변경은 로그인(쿠키 또는 JWT) 필요.
/// WithName 은 OpenAPI operationId 가 되어 TS SDK(orval)의 함수·훅 이름이 된다 (GetProducts → useGetProducts).
/// </summary>
public static class ProductsApi
{
    public static IEndpointRouteBuilder MapAdventureWorksApi(this IEndpointRouteBuilder app)
    {
        var products = app.MapGroup(ProductRoutes.Products).WithTags("Products");

        products.MapGet("", async (string? q, int? categoryId, int? page, int? size, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.SearchAsync(q, categoryId, new PageRequest(page ?? 1, size ?? 20), ct), http))
            .WithName("GetProducts").Produces<PagedResult<ProductDto>>().ProducesValidationProblem();

        products.MapGet("categories", async (IProductService service, CancellationToken ct)
            => Results.Ok(await service.ListCategoriesAsync(ct)))
            .WithName("GetProductCategories").Produces<IReadOnlyList<ProductCategoryDto>>();

        products.MapGet("{id:int}", async (int id, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.GetAsync(id, ct), http))
            .WithName("GetProduct").Produces<ProductDto>().ProducesProblem(StatusCodes.Status404NotFound);

        products.MapPost("", async (SaveProductRequest request, IProductService service, HttpContext http, CancellationToken ct) =>
        {
            var result = await service.CreateAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/{ProductRoutes.Product(result.Value.Id)}", result.Value)
                : NeoResults.Problem(result.Error, http);
        }).RequireAuthorization()
            .WithName("CreateProduct").Produces<ProductDto>(StatusCodes.Status201Created)
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        products.MapPut("{id:int}", async (int id, SaveProductRequest request, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.UpdateAsync(id, request, ct), http)).RequireAuthorization()
            .WithName("UpdateProduct").Produces<ProductDto>()
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        products.MapPost("{id:int}/discontinue", async (int id, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.DiscontinueAsync(id, ct), http)).RequireAuthorization()
            .WithName("DiscontinueProduct").Produces<ProductDto>()
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status401Unauthorized);

        products.MapPost("{id:int}/resume", async (int id, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.ResumeAsync(id, ct), http)).RequireAuthorization()
            .WithName("ResumeProduct").Produces<ProductDto>()
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status401Unauthorized);

        products.MapDelete("{id:int}", async (int id, IProductService service, HttpContext http, CancellationToken ct)
            => NeoResults.From(await service.DeleteAsync(id, ct), http)).RequireAuthorization()
            .WithName("DeleteProduct").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
