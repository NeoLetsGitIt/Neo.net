using Microsoft.AspNetCore.Mvc;
using Neo.Business.Messaging;
using Neo.Core.Paging;
using Neo.Sample.Application.Products;
using Neo.Web.Controllers;

namespace Neo.Sample.Web.Controllers.Api;

/// <summary>
/// REST API (웹 프런트엔드 / 모바일 앱 / 타 서비스용). 화면 컨트롤러와 같은 서비스를 공유한다.
/// </summary>
[Route("api/products")]
public sealed class ProductsApiController : NeoApiControllerBase
{
    private readonly IProductService _products;
    private readonly IDispatcher _dispatcher;

    public ProductsApiController(IProductService products, IDispatcher dispatcher)
    {
        _products = products;
        _dispatcher = dispatcher;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<ProductDto>>> List([FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int size = 20, CancellationToken cancellationToken = default)
        => FromResult(await _products.SearchAsync(q, new PageRequest(page, size), cancellationToken));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ProductDto>> Get(Guid id, CancellationToken cancellationToken)
        => FromResult(await _products.GetAsync(id, cancellationToken));

    [HttpPost]
    public async Task<ActionResult<ProductDto>> Create(CreateProductRequest request, CancellationToken cancellationToken)
        => CreatedFromResult(await _products.CreateAsync(request, cancellationToken), nameof(Get), p => new { id = p.Id });

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<ProductDto>> Update(Guid id, UpdateProductRequest request, CancellationToken cancellationToken)
        => FromResult(await _products.UpdateAsync(id, request, cancellationToken));

    public sealed record ChangePriceRequest(decimal Price);

    /// <summary>업무 명령은 디스패처로 보낸다 (검증/로깅 파이프라인 자동 적용).</summary>
    [HttpPatch("{id:guid}/price")]
    public async Task<ActionResult<ProductDto>> ChangePrice(Guid id, ChangePriceRequest request, CancellationToken cancellationToken)
        => FromResult(await _dispatcher.SendAsync(new ChangeProductPriceCommand(id, request.Price), cancellationToken));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
        => FromResult(await _products.DeleteAsync(id, cancellationToken));
}
