using Microsoft.Extensions.Logging;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.AdventureWorks.Contracts;
using Neo.Identity.Contracts;
using Neo.Network.Http;

namespace Neo.AdventureWorks.App.Api;

/// <summary>제품 API 클라이언트. 토큰은 BearerTokenHandler 가 IAuthSession 에서 자동으로 붙인다.</summary>
public sealed class ProductsApiClient : ApiClientBase
{
    public ProductsApiClient(HttpClient http, ILogger<ProductsApiClient> logger) : base(http, logger)
    {
    }

    public Task<Result<PagedResult<ProductDto>>> SearchAsync(string? keyword, int? categoryId, int page = 1, int size = 20, CancellationToken cancellationToken = default)
    {
        var query = $"q={Uri.EscapeDataString(keyword ?? string.Empty)}&page={page}&size={size}";
        if (categoryId is { } id) query += $"&categoryId={id}";
        return GetAsync<PagedResult<ProductDto>>($"{ProductRoutes.Products}?{query}", cancellationToken);
    }

    public Task<Result<ProductDto>> GetAsync(int id, CancellationToken cancellationToken = default)
        => GetAsync<ProductDto>(ProductRoutes.Product(id), cancellationToken);

    public Task<Result<List<ProductCategoryDto>>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => GetAsync<List<ProductCategoryDto>>(ProductRoutes.Categories, cancellationToken);

    public Task<Result<ProductDto>> CreateAsync(SaveProductRequest request, CancellationToken cancellationToken = default)
        => PostAsync<SaveProductRequest, ProductDto>(ProductRoutes.Products, request, cancellationToken);

    public Task<Result<ProductDto>> UpdateAsync(int id, SaveProductRequest request, CancellationToken cancellationToken = default)
        => PutAsync<SaveProductRequest, ProductDto>(ProductRoutes.Product(id), request, cancellationToken);

    public Task<Result<ProductDto>> DiscontinueAsync(int id, CancellationToken cancellationToken = default)
        => PostAsync<object, ProductDto>(ProductRoutes.Discontinue(id), new { }, cancellationToken);

    public Task<Result<ProductDto>> ResumeAsync(int id, CancellationToken cancellationToken = default)
        => PostAsync<object, ProductDto>(ProductRoutes.Resume(id), new { }, cancellationToken);

    public Task<Result> RemoveAsync(int id, CancellationToken cancellationToken = default)
        => DeleteAsync(ProductRoutes.Product(id), cancellationToken);
}
