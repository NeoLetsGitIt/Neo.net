namespace Neo.WideWorldImporters.Contracts;

public sealed record LookupDto(int Id, string Name);

/// <summary>입력·필터 선택지: 공급업체와 색상.</summary>
public sealed record StockItemLookupsDto(IReadOnlyList<LookupDto> Suppliers, IReadOnlyList<LookupDto> Colors);

public sealed record StockItemDto(
    int Id,
    string Name,
    int SupplierId,
    string? SupplierName,
    int? ColorId,
    string? ColorName,
    string? Brand,
    string? Size,
    int LeadTimeDays,
    int QuantityPerOuter,
    bool IsChillerStock,
    decimal TaxRate,
    decimal UnitPrice,
    decimal? RecommendedRetailPrice);

/// <summary>생성/수정 공용 요청 (폼 바인딩을 위해 클래스 + set).</summary>
public sealed class SaveStockItemRequest
{
    public string Name { get; set; } = string.Empty;
    public int SupplierId { get; set; }
    public int? ColorId { get; set; }
    public string? Brand { get; set; }
    public string? Size { get; set; }
    public int LeadTimeDays { get; set; } = 7;
    public int QuantityPerOuter { get; set; } = 1;
    public bool IsChillerStock { get; set; }
    public decimal TaxRate { get; set; } = 15m;
    public decimal UnitPrice { get; set; }
    public decimal? RecommendedRetailPrice { get; set; }

    public static SaveStockItemRequest From(StockItemDto s) => new()
    {
        Name = s.Name,
        SupplierId = s.SupplierId,
        ColorId = s.ColorId,
        Brand = s.Brand,
        Size = s.Size,
        LeadTimeDays = s.LeadTimeDays,
        QuantityPerOuter = s.QuantityPerOuter,
        IsChillerStock = s.IsChillerStock,
        TaxRate = s.TaxRate,
        UnitPrice = s.UnitPrice,
        RecommendedRetailPrice = s.RecommendedRetailPrice,
    };
}

public static class StockItemRoutes
{
    public const string StockItems = "api/stock-items";
    public const string Lookups = "api/stock-items/lookups";

    public static string StockItem(int id) => $"api/stock-items/{id}";
}
