using Microsoft.Extensions.Logging;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.WideWorldImporters.Contracts;
using Neo.Identity.Contracts;
using Neo.Network.Http;

namespace Neo.WideWorldImporters.App.Api;

/// <summary>재고 품목 API 클라이언트. 토큰은 BearerTokenHandler 가 IAuthSession 에서 자동으로 붙인다.</summary>
public sealed class StockItemsApiClient : ApiClientBase
{
    public StockItemsApiClient(HttpClient http, ILogger<StockItemsApiClient> logger) : base(http, logger)
    {
    }

    public Task<Result<PagedResult<StockItemDto>>> SearchAsync(string? keyword, int? supplierId, int page = 1, int size = 20, CancellationToken cancellationToken = default)
    {
        var query = $"q={Uri.EscapeDataString(keyword ?? string.Empty)}&page={page}&size={size}";
        if (supplierId is { } id) query += $"&supplierId={id}";
        return GetAsync<PagedResult<StockItemDto>>($"{StockItemRoutes.StockItems}?{query}", cancellationToken);
    }

    public Task<Result<StockItemDto>> GetAsync(int id, CancellationToken cancellationToken = default)
        => GetAsync<StockItemDto>(StockItemRoutes.StockItem(id), cancellationToken);

    public Task<Result<StockItemLookupsDto>> GetLookupsAsync(CancellationToken cancellationToken = default)
        => GetAsync<StockItemLookupsDto>(StockItemRoutes.Lookups, cancellationToken);

    public Task<Result<StockItemDto>> CreateAsync(SaveStockItemRequest request, CancellationToken cancellationToken = default)
        => PostAsync<SaveStockItemRequest, StockItemDto>(StockItemRoutes.StockItems, request, cancellationToken);

    public Task<Result<StockItemDto>> UpdateAsync(int id, SaveStockItemRequest request, CancellationToken cancellationToken = default)
        => PutAsync<SaveStockItemRequest, StockItemDto>(StockItemRoutes.StockItem(id), request, cancellationToken);

    public Task<Result> RemoveAsync(int id, CancellationToken cancellationToken = default)
        => DeleteAsync(StockItemRoutes.StockItem(id), cancellationToken);
}
