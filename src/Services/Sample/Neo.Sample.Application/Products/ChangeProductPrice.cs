using Microsoft.Extensions.Logging;
using Neo.Business.Events;
using Neo.Business.Messaging;
using Neo.Business.Validation;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.Repositories;
using Neo.Sample.Domain.Products;

namespace Neo.Sample.Application.Products;

/// <summary>
/// CRUD 로 표현하기 어려운 업무 동작은 명령(Command) + 핸들러로 분리한다.
/// 검증(ValidationBehavior)과 로깅(LoggingBehavior)은 파이프라인이 자동 처리한다.
/// </summary>
public sealed record ChangeProductPriceCommand(Guid ProductId, decimal NewPrice) : ICommand<ProductDto>;

public sealed class ChangeProductPriceValidator : ValidatorBase<ChangeProductPriceCommand>
{
    protected override void Rules(ValidationContext<ChangeProductPriceCommand> v, ChangeProductPriceCommand x)
    {
        v.Required(x.ProductId);
        v.Range(x.NewPrice, 0m, 100_000_000m);
    }
}

public sealed class ChangeProductPriceHandler : ICommandHandler<ChangeProductPriceCommand, ProductDto>
{
    private readonly IRepository<Product, Guid> _products;
    private readonly IUnitOfWork _unitOfWork;

    public ChangeProductPriceHandler(IRepository<Product, Guid> products, IUnitOfWork unitOfWork)
    {
        _products = products;
        _unitOfWork = unitOfWork;
    }

    public async Task<Result<ProductDto>> HandleAsync(ChangeProductPriceCommand command, CancellationToken cancellationToken)
    {
        var product = await _products.GetByIdAsync(command.ProductId, cancellationToken);
        if (product is null)
            return Result.Failure<ProductDto>(Error.NotFound("product.not_found", NeoText.Get("product.not_found")));

        product.ChangePrice(command.NewPrice);
        await _products.UpdateAsync(product, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success(product.ToDto());
    }
}

/// <summary>도메인 이벤트 처리 예: 가격 변경 이력 기록, 알림 발송, 캐시 무효화 등.</summary>
public sealed class ProductPriceChangedHandler : IDomainEventHandler<ProductPriceChanged>
{
    private readonly ILogger<ProductPriceChangedHandler> _logger;

    public ProductPriceChangedHandler(ILogger<ProductPriceChangedHandler> logger)
    {
        _logger = logger;
    }

    public Task HandleAsync(ProductPriceChanged domainEvent, CancellationToken cancellationToken)
    {
        _logger.LogInformation("상품 {ProductId} 가격 변경: {Old} → {New}", domainEvent.ProductId, domainEvent.OldPrice, domainEvent.NewPrice);
        return Task.CompletedTask;
    }
}
