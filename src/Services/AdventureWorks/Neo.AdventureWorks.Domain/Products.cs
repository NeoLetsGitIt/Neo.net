using Neo.Core;
using Neo.Core.Domain;
using Neo.Core.Localization;

namespace Neo.AdventureWorks.Domain;

/// <summary>제품 카테고리 (Production.ProductCategory, 참조 데이터).</summary>
public sealed class ProductCategory : Entity<int>
{
    private ProductCategory()
    {
    }

    public string Name { get; private set; } = string.Empty;
}

/// <summary>제품 하위 카테고리 (Production.ProductSubcategory, 참조 데이터).</summary>
public sealed class ProductSubcategory : Entity<int>
{
    private ProductSubcategory()
    {
    }

    public int CategoryId { get; private set; }
    public string Name { get; private set; } = string.Empty;
}

/// <summary>
/// 제품 애그리거트 (Production.Product). 이미 있는 테이블이라 열 이름·제약은 DB 를 따른다.
/// 화면에서 고치는 값만 메서드로 바꾸고, 나머지 필수 열(판매 시작일, 제조 일수 등)은 등록 시 기본값을 넣는다.
/// </summary>
public sealed class Product : AggregateRoot<int>
{
    public const int NameMaxLength = 50;
    public const int NumberMaxLength = 25;
    public const int ColorMaxLength = 15;
    public const int SizeMaxLength = 5;

    private Product()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string ProductNumber { get; private set; } = string.Empty;
    public int? ProductSubcategoryId { get; private set; }
    public string? Color { get; private set; }
    public string? Size { get; private set; }
    public decimal StandardCost { get; private set; }
    public decimal ListPrice { get; private set; }
    public short SafetyStockLevel { get; private set; }
    public short ReorderPoint { get; private set; }

    public bool MakeFlag { get; private set; }
    public bool FinishedGoodsFlag { get; private set; }
    public int DaysToManufacture { get; private set; }
    public DateTime SellStartDate { get; private set; }
    public DateTime? SellEndDate { get; private set; }
    public DateTime ModifiedDate { get; private set; }

    public static Product Create(ProductValues values, DateTime now)
    {
        var product = new Product
        {
            MakeFlag = false,
            FinishedGoodsFlag = true,
            DaysToManufacture = 0,
            SellStartDate = now.Date,
        };
        product.Apply(values, now);
        product.AddDomainEvent(new ProductCreated(product.ProductNumber));
        return product;
    }

    public void Update(ProductValues values, DateTime now) => Apply(values, now);

    /// <summary>판매를 끝낸다 (판매 종료일). 지울 수 없는 제품(주문 이력이 있는 제품)은 이렇게 내린다.</summary>
    public void Discontinue(DateTime now)
    {
        SellEndDate = now.Date < SellStartDate ? SellStartDate : now.Date;
        ModifiedDate = now;
    }

    public void Resume(DateTime now)
    {
        SellEndDate = null;
        ModifiedDate = now;
    }

    private void Apply(ProductValues v, DateTime now)
    {
        CheckRule(new PositiveStockLevelsRule(v.SafetyStockLevel, v.ReorderPoint));
        CheckRule(new NonNegativePricesRule(v.StandardCost, v.ListPrice));
        Name = Guard.NotNullOrWhiteSpace(v.Name).Trim();
        ProductNumber = Guard.NotNullOrWhiteSpace(v.ProductNumber).Trim().ToUpperInvariant();
        ProductSubcategoryId = v.ProductSubcategoryId is > 0 ? v.ProductSubcategoryId : null;
        Color = string.IsNullOrWhiteSpace(v.Color) ? null : v.Color.Trim();
        Size = string.IsNullOrWhiteSpace(v.Size) ? null : v.Size.Trim();
        StandardCost = v.StandardCost;
        ListPrice = v.ListPrice;
        SafetyStockLevel = v.SafetyStockLevel;
        ReorderPoint = v.ReorderPoint;
        ModifiedDate = now;
    }
}

/// <summary>화면에서 입력받는 제품 값.</summary>
public sealed record ProductValues(
    string Name,
    string ProductNumber,
    int? ProductSubcategoryId,
    string? Color,
    string? Size,
    decimal StandardCost,
    decimal ListPrice,
    short SafetyStockLevel,
    short ReorderPoint);

public sealed record ProductCreated(string ProductNumber) : DomainEvent;

/// <summary>DB 제약 CK_Product_SafetyStockLevel / CK_Product_ReorderPoint 와 같은 규칙.</summary>
public sealed class PositiveStockLevelsRule : IBusinessRule
{
    private readonly short _safety;
    private readonly short _reorder;

    public PositiveStockLevelsRule(short safety, short reorder)
    {
        _safety = safety;
        _reorder = reorder;
    }

    public string Code => "product.stock_levels_positive";
    public string Message => NeoText.Get("product.stock_levels_positive");
    public bool IsBroken() => _safety <= 0 || _reorder <= 0;
}

/// <summary>DB 제약 CK_Product_StandardCost / CK_Product_ListPrice 와 같은 규칙.</summary>
public sealed class NonNegativePricesRule : IBusinessRule
{
    private readonly decimal _cost;
    private readonly decimal _price;

    public NonNegativePricesRule(decimal cost, decimal price)
    {
        _cost = cost;
        _price = price;
    }

    public string Code => "product.prices_non_negative";
    public string Message => NeoText.Get("product.prices_non_negative");
    public bool IsBroken() => _cost < 0 || _price < 0;
}
