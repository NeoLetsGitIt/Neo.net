namespace Neo.AdventureWorks.Contracts;

public sealed record ProductSubcategoryDto(int Id, string Name);

/// <summary>카테고리와 그 아래 하위 카테고리 (목록 필터·입력 선택지용).</summary>
public sealed record ProductCategoryDto(int Id, string Name, IReadOnlyList<ProductSubcategoryDto> Subcategories);

public sealed record ProductDto(
    int Id,
    string Name,
    string ProductNumber,
    int? ProductSubcategoryId,
    string? SubcategoryName,
    string? CategoryName,
    string? Color,
    string? Size,
    decimal StandardCost,
    decimal ListPrice,
    short SafetyStockLevel,
    short ReorderPoint,
    DateTime SellStartDate,
    DateTime? SellEndDate,
    DateTime ModifiedDate);

/// <summary>생성/수정 공용 요청 (폼 바인딩을 위해 클래스 + set).</summary>
public sealed class SaveProductRequest
{
    public string Name { get; set; } = string.Empty;
    public string ProductNumber { get; set; } = string.Empty;
    public int? ProductSubcategoryId { get; set; }
    public string? Color { get; set; }
    public string? Size { get; set; }
    public decimal StandardCost { get; set; }
    public decimal ListPrice { get; set; }
    public short SafetyStockLevel { get; set; } = 100;
    public short ReorderPoint { get; set; } = 75;

    public static SaveProductRequest From(ProductDto p) => new()
    {
        Name = p.Name,
        ProductNumber = p.ProductNumber,
        ProductSubcategoryId = p.ProductSubcategoryId,
        Color = p.Color,
        Size = p.Size,
        StandardCost = p.StandardCost,
        ListPrice = p.ListPrice,
        SafetyStockLevel = p.SafetyStockLevel,
        ReorderPoint = p.ReorderPoint,
    };
}

public static class ProductRoutes
{
    public const string Products = "api/products";
    public const string Categories = "api/products/categories";

    public static string Product(int id) => $"api/products/{id}";

    public static string Discontinue(int id) => $"api/products/{id}/discontinue";

    public static string Resume(int id) => $"api/products/{id}/resume";
}
