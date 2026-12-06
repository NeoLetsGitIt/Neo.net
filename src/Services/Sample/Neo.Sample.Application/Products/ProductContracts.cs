using Neo.Business.Validation;
using Neo.Core.Localization;
using Neo.Sample.Domain.Products;

namespace Neo.Sample.Application.Products;

public sealed record ProductDto(
    Guid Id,
    string Name,
    string? Description,
    decimal Price,
    int Stock,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

/// <summary>생성 요청. MVC 폼 바인딩을 위해 클래스 + public set 으로 둔다.</summary>
public sealed class CreateProductRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int Stock { get; set; }
}

public sealed class UpdateProductRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Stock { get; set; }
}

public sealed class CreateProductRequestValidator : ValidatorBase<CreateProductRequest>
{
    protected override void Rules(ValidationContext<CreateProductRequest> v, CreateProductRequest x)
    {
        v.Required(x.Name, NeoText.Get("product.name_required")).MaxLength(x.Name, Product.NameMaxLength);
        v.MaxLength(x.Description, Product.DescriptionMaxLength);
        v.Range(x.Price, 0m, 100_000_000m, NeoText.Get("product.price_range"));
        v.Range(x.Stock, 0, 1_000_000);
    }
}

public sealed class UpdateProductRequestValidator : ValidatorBase<UpdateProductRequest>
{
    protected override void Rules(ValidationContext<UpdateProductRequest> v, UpdateProductRequest x)
    {
        v.Required(x.Name, NeoText.Get("product.name_required")).MaxLength(x.Name, Product.NameMaxLength);
        v.MaxLength(x.Description, Product.DescriptionMaxLength);
        v.Range(x.Stock, 0, 1_000_000);
    }
}

internal static class ProductMapping
{
    public static ProductDto ToDto(this Product p)
        => new(p.Id, p.Name, p.Description, p.Price, p.Stock, p.CreatedAtUtc, p.UpdatedAtUtc);
}
