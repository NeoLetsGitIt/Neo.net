using Neo.Business.Services;
using Neo.Core.DependencyInjection;
using Neo.Core.Paging;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;
using Neo.Sample.Domain.Products;

namespace Neo.Sample.Application.Products;

public interface IProductService : ICrudService<Guid, ProductDto, CreateProductRequest, UpdateProductRequest>
{
    Task<Result<PagedResult<ProductDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default);
}

/// <summary>
/// 단순 CRUD 는 CrudServiceBase 로 처리하고, 서비스 고유 규칙만 오버라이드한다.
/// IScopedDependency 를 구현하면 AddNeoBusiness 가 자동 등록한다.
/// </summary>
public sealed class ProductService
    : CrudServiceBase<Product, Guid, ProductDto, CreateProductRequest, UpdateProductRequest>, IProductService, IScopedDependency
{
    public ProductService(IAppServiceContext context, IRepository<Product, Guid> repository)
        : base(context, repository)
    {
    }

    protected override ProductDto ToDto(Product entity) => entity.ToDto();

    protected override Product CreateEntity(CreateProductRequest input)
        => Product.Create(input.Name, input.Price, input.Stock, input.Description);

    protected override void UpdateEntity(Product entity, UpdateProductRequest input)
        => entity.UpdateDetails(input.Name, input.Description, input.Stock);

    protected override ISpecification<Product> ListSpecification() => new ProductSearchSpecification(null);

    /// <summary>상품명 중복 방지 규칙 (저장소 조회가 필요한 규칙은 서비스에서 검사).</summary>
    protected override async Task<Result> BeforeCreateAsync(Product entity, CreateProductRequest input, CancellationToken cancellationToken)
    {
        var exists = await Repository.AnyAsync(new ProductByNameSpecification(entity.Name), cancellationToken);
        return exists
            ? Result.Failure(Error.Conflict("product.duplicate_name", NeoText.Get("product.duplicate_name", entity.Name)))
            : Result.Success();
    }

    public async Task<Result<PagedResult<ProductDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default)
    {
        var paged = await Repository.PageAsync(page, new ProductSearchSpecification(keyword), cancellationToken);
        return Result.Success(paged.Map(ToDto));
    }
}

public sealed class ProductSearchSpecification : Specification<Product>
{
    public ProductSearchSpecification(string? keyword)
    {
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            var k = keyword.Trim();
            Where(p => p.Name.Contains(k) || (p.Description != null && p.Description.Contains(k)));
        }

        ApplyOrderBy(p => p.Name);
    }
}

public sealed class ProductByNameSpecification : Specification<Product>
{
    public ProductByNameSpecification(string name) => Where(p => p.Name == name);
}
