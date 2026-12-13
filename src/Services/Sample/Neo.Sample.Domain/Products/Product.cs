using Neo.Core;
using Neo.Core.Domain;
using Neo.Utilities.Identifiers;

namespace Neo.Sample.Domain.Products;

/// <summary>
/// 상품 애그리거트. 상태 변경은 메서드로만 가능하며 규칙을 스스로 검사한다.
/// (setter 를 열지 않는 것이 유지보수의 핵심: 규칙이 한 곳에 모인다)
/// </summary>
public sealed class Product : AggregateRoot<Guid>, IAuditable, ISoftDeletable
{
    public const int NameMaxLength = 200;
    public const int DescriptionMaxLength = 1000;

    private Product()
    {
    }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public decimal Price { get; private set; }

    public int Stock { get; private set; }

    public DateTime CreatedAtUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAtUtc { get; set; }
    public string? UpdatedBy { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAtUtc { get; set; }
    public string? DeletedBy { get; set; }

    public static Product Create(string name, decimal price, int stock, string? description = null)
    {
        CheckRule(new PriceMustNotBeNegativeRule(price));
        CheckRule(new StockMustNotBeNegativeRule(stock));

        var product = new Product
        {
            Id = IdGenerator.NewSequentialGuid(),
            Name = Guard.NotNullOrWhiteSpace(name).Trim(),
            Description = description?.Trim(),
            Price = price,
            Stock = stock,
        };
        product.AddDomainEvent(new ProductCreated(product.Id, product.Name));
        return product;
    }

    public void UpdateDetails(string name, string? description, int stock)
    {
        CheckRule(new StockMustNotBeNegativeRule(stock));
        Name = Guard.NotNullOrWhiteSpace(name).Trim();
        Description = description?.Trim();
        Stock = stock;
    }

    public void ChangePrice(decimal newPrice)
    {
        CheckRule(new PriceMustNotBeNegativeRule(newPrice));
        if (newPrice == Price) return;

        var oldPrice = Price;
        Price = newPrice;
        AddDomainEvent(new ProductPriceChanged(Id, oldPrice, newPrice));
    }

    public void RemoveStock(int quantity)
    {
        CheckRule(new SufficientStockRule(Stock, quantity));
        Stock -= quantity;
    }
}
