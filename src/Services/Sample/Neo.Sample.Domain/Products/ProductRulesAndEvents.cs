using Neo.Core.Domain;
using Neo.Core.Localization;

namespace Neo.Sample.Domain.Products;

public sealed record ProductCreated(Guid ProductId, string Name) : DomainEvent;

public sealed record ProductPriceChanged(Guid ProductId, decimal OldPrice, decimal NewPrice) : DomainEvent;

public sealed class PriceMustNotBeNegativeRule : IBusinessRule
{
    private readonly decimal _price;

    public PriceMustNotBeNegativeRule(decimal price) => _price = price;

    public string Code => "product.price_negative";
    public string Message => NeoText.Get(Code);
    public bool IsBroken() => _price < 0;
}

public sealed class StockMustNotBeNegativeRule : IBusinessRule
{
    private readonly int _stock;

    public StockMustNotBeNegativeRule(int stock) => _stock = stock;

    public string Code => "product.stock_negative";
    public string Message => NeoText.Get(Code);
    public bool IsBroken() => _stock < 0;
}

public sealed class SufficientStockRule : IBusinessRule
{
    private readonly int _stock;
    private readonly int _quantity;

    public SufficientStockRule(int stock, int quantity)
    {
        _stock = stock;
        _quantity = quantity;
    }

    public string Code => "product.insufficient_stock";
    public string Message => NeoText.Get(Code, _stock, _quantity);
    public bool IsBroken() => _quantity <= 0 || _quantity > _stock;
}
