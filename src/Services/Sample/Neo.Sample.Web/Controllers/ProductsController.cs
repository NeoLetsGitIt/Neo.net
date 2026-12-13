using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Localization;
using Neo.Core.Paging;
using Neo.Sample.Application.Products;
using Neo.Web.Controllers;

namespace Neo.Sample.Web.Controllers;

/// <summary>
/// MVC 화면 컨트롤러. 컨트롤러는 입력 수신/화면 선택만 하고, 업무 로직은 모두 서비스에 둔다.
/// </summary>
public sealed class ProductsController : NeoMvcControllerBase
{
    private readonly IProductService _products;
    private readonly IStringLocalizer _text;

    public ProductsController(IProductService products, IStringLocalizer<ProductsController> text)
    {
        _products = products;
        _text = text;
    }

    public async Task<IActionResult> Index(string? q, int page = 1, CancellationToken cancellationToken = default)
    {
        var result = await _products.SearchAsync(q, new PageRequest(page, 10), cancellationToken);
        ViewData["Query"] = q;
        return View(result.Value);
    }

    [HttpGet]
    public IActionResult Create() => View(new CreateProductRequest());

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateProductRequest input, CancellationToken cancellationToken)
    {
        var result = await _products.CreateAsync(input, cancellationToken);
        if (result.IsFailure)
        {
            AddErrors(result.Error);
            return View(input);
        }

        Alert(_text["products.created", result.Value.Name]);
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        var result = await _products.GetAsync(id, cancellationToken);
        if (result.IsFailure) return ErrorView(result.Error);

        ViewData["Id"] = id;
        ViewData["Price"] = result.Value.Price;
        return View(new UpdateProductRequest { Name = result.Value.Name, Description = result.Value.Description, Stock = result.Value.Stock });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(Guid id, UpdateProductRequest input, CancellationToken cancellationToken)
    {
        var result = await _products.UpdateAsync(id, input, cancellationToken);
        if (result.IsFailure)
        {
            AddErrors(result.Error);
            ViewData["Id"] = id;
            return View(input);
        }

        Alert(_text["products.updated"]);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var result = await _products.DeleteAsync(id, cancellationToken);
        Alert(result.IsSuccess ? _text["products.deleted"] : result.Error.Message, result.IsSuccess ? AlertType.Success : AlertType.Danger);
        return RedirectToAction(nameof(Index));
    }
}
