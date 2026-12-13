using Neo.Core;
using Neo.Core.Domain;
using Neo.Core.Localization;

namespace Neo.WideWorldImporters.Domain;

/// <summary>공급업체 (Purchasing.Suppliers, 참조 데이터 — 이름만 쓴다).</summary>
public sealed class Supplier : Entity<int>
{
    private Supplier()
    {
    }

    public string Name { get; private set; } = string.Empty;
}

/// <summary>색상 (Warehouse.Colors, 참조 데이터).</summary>
public sealed class Color : Entity<int>
{
    private Color()
    {
    }

    public string Name { get; private set; } = string.Empty;
}

/// <summary>
/// 재고 품목 애그리거트 (Warehouse.StockItems). 시스템 버전 관리(temporal) 테이블이라 바뀔 때마다 이전 값이
/// Warehouse.StockItems_Archive 에 남는다. ValidFrom/ValidTo 와 계산 열(Tags, SearchDetails)은 DB 가 채우므로 매핑하지 않는다.
/// </summary>
public sealed class StockItem : AggregateRoot<int>
{
    public const int NameMaxLength = 100;
    public const int BrandMaxLength = 50;
    public const int SizeMaxLength = 20;

    /// <summary>포장 단위 기본값: Warehouse.PackageTypes 의 "Each".</summary>
    public const int EachPackageTypeId = 7;

    private StockItem()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public int SupplierId { get; private set; }
    public int? ColorId { get; private set; }
    public int UnitPackageId { get; private set; }
    public int OuterPackageId { get; private set; }
    public string? Brand { get; private set; }
    public string? Size { get; private set; }
    public int LeadTimeDays { get; private set; }
    public int QuantityPerOuter { get; private set; }
    public bool IsChillerStock { get; private set; }
    public decimal TaxRate { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal? RecommendedRetailPrice { get; private set; }
    public decimal TypicalWeightPerUnit { get; private set; }

    /// <summary>마지막으로 고친 사람 (Application.People 의 PersonID). WWI 의 모든 테이블에 있는 필수 열이다.</summary>
    public int LastEditedBy { get; private set; }

    public static StockItem Create(StockItemValues values, int editedBy)
    {
        var item = new StockItem
        {
            UnitPackageId = EachPackageTypeId,
            OuterPackageId = EachPackageTypeId,
            TypicalWeightPerUnit = 0.1m,
        };
        item.Apply(values, editedBy);
        item.AddDomainEvent(new StockItemCreated(item.Name));
        return item;
    }

    public void Update(StockItemValues values, int editedBy) => Apply(values, editedBy);

    private void Apply(StockItemValues v, int editedBy)
    {
        CheckRule(new SupplierMustBeSelectedRule(v.SupplierId));
        CheckRule(new PricesMustNotBeNegativeRule(v.UnitPrice, v.RecommendedRetailPrice, v.TaxRate));
        Name = Guard.NotNullOrWhiteSpace(v.Name).Trim();
        SupplierId = v.SupplierId;
        ColorId = v.ColorId is > 0 ? v.ColorId : null;
        Brand = string.IsNullOrWhiteSpace(v.Brand) ? null : v.Brand.Trim();
        Size = string.IsNullOrWhiteSpace(v.Size) ? null : v.Size.Trim();
        LeadTimeDays = v.LeadTimeDays;
        QuantityPerOuter = v.QuantityPerOuter;
        IsChillerStock = v.IsChillerStock;
        TaxRate = v.TaxRate;
        UnitPrice = v.UnitPrice;
        RecommendedRetailPrice = v.RecommendedRetailPrice;
        LastEditedBy = editedBy;
    }
}

/// <summary>화면에서 입력받는 재고 품목 값.</summary>
public sealed record StockItemValues(
    string Name,
    int SupplierId,
    int? ColorId,
    string? Brand,
    string? Size,
    int LeadTimeDays,
    int QuantityPerOuter,
    bool IsChillerStock,
    decimal TaxRate,
    decimal UnitPrice,
    decimal? RecommendedRetailPrice);

public sealed record StockItemCreated(string Name) : DomainEvent;

public sealed class SupplierMustBeSelectedRule : IBusinessRule
{
    private readonly int _supplierId;

    public SupplierMustBeSelectedRule(int supplierId) => _supplierId = supplierId;

    public string Code => "stock_item.supplier_required";
    public string Message => NeoText.Get("stock_item.supplier_required");
    public bool IsBroken() => _supplierId <= 0;
}

public sealed class PricesMustNotBeNegativeRule : IBusinessRule
{
    private readonly decimal _unitPrice;
    private readonly decimal? _retailPrice;
    private readonly decimal _taxRate;

    public PricesMustNotBeNegativeRule(decimal unitPrice, decimal? retailPrice, decimal taxRate)
    {
        _unitPrice = unitPrice;
        _retailPrice = retailPrice;
        _taxRate = taxRate;
    }

    public string Code => "stock_item.prices_non_negative";
    public string Message => NeoText.Get("stock_item.prices_non_negative");
    public bool IsBroken() => _unitPrice < 0 || _retailPrice < 0 || _taxRate < 0;
}
