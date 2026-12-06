using Neo.AdventureWorks.Contracts;
using Neo.AdventureWorks.Domain;
using Neo.Business.Services;
using Neo.Business.Validation;
using Neo.Core.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;
using Neo.Infrastructure.Caching;

namespace Neo.AdventureWorks.Application;

public interface IProductService : ICrudService<int, ProductDto, SaveProductRequest, SaveProductRequest>
{
    Task<Result<PagedResult<ProductDto>>> SearchAsync(string? keyword, int? categoryId, PageRequest page, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProductCategoryDto>> ListCategoriesAsync(CancellationToken cancellationToken = default);

    Task<Result<ProductDto>> DiscontinueAsync(int id, CancellationToken cancellationToken = default);

    Task<Result<ProductDto>> ResumeAsync(int id, CancellationToken cancellationToken = default);
}

/// <summary>
/// 지우려는 행을 다른 테이블이 참조하는지 확인한다 (인프라 계층이 구현). 판매·재고 이력이 있는 기존 제품은
/// 외래 키 때문에 지울 수 없으므로, DB 오류 대신 이유를 담은 409 를 돌려주기 위해 미리 확인한다.
/// </summary>
public interface IProductReferences
{
    Task<string?> FindReferenceAsync(int productId, CancellationToken cancellationToken = default);
}

public sealed class ProductService
    : CrudServiceBase<Product, int, ProductDto, SaveProductRequest, SaveProductRequest>, IProductService, IScopedDependency
{
    private const string CategoriesCacheKey = "adventureworks:categories";

    private readonly IRepository<ProductCategory, int> _categories;
    private readonly IRepository<ProductSubcategory, int> _subcategories;
    private readonly IProductReferences _references;
    private readonly ICacheService _cache;
    private Dictionary<int, (string Subcategory, string Category)> _names = new();

    public ProductService(
        IAppServiceContext context,
        IRepository<Product, int> products,
        IRepository<ProductCategory, int> categories,
        IRepository<ProductSubcategory, int> subcategories,
        IProductReferences references,
        ICacheService cache)
        : base(context, products)
    {
        _categories = categories;
        _subcategories = subcategories;
        _references = references;
        _cache = cache;
    }

    /// <summary>카테고리는 거의 바뀌지 않는 참조 데이터라 캐시한다.</summary>
    public Task<IReadOnlyList<ProductCategoryDto>> ListCategoriesAsync(CancellationToken cancellationToken = default)
        => _cache.GetOrCreateAsync<IReadOnlyList<ProductCategoryDto>>(CategoriesCacheKey, async ct =>
        {
            var categories = await _categories.ListAsync(new CategoriesByName(), ct);
            var subcategories = await _subcategories.ListAsync(new SubcategoriesByName(), ct);
            return categories
                .Select(c => new ProductCategoryDto(c.Id, c.Name,
                    subcategories.Where(s => s.CategoryId == c.Id).Select(s => new ProductSubcategoryDto(s.Id, s.Name)).ToList()))
                .ToList();
        }, TimeSpan.FromHours(1), cancellationToken);

    public async Task<Result<PagedResult<ProductDto>>> SearchAsync(string? keyword, int? categoryId, PageRequest page, CancellationToken cancellationToken = default)
    {
        IReadOnlyCollection<int>? subcategoryIds = null;
        if (categoryId is { } id)
        {
            var category = (await ListCategoriesAsync(cancellationToken)).FirstOrDefault(c => c.Id == id);
            subcategoryIds = category?.Subcategories.Select(s => s.Id).ToList() ?? new List<int>();
        }

        return Result.Success(await PageAsync(page, new ProductSearch(keyword, subcategoryIds), cancellationToken));
    }

    public Task<Result<ProductDto>> DiscontinueAsync(int id, CancellationToken cancellationToken = default)
        => ChangeAsync(id, p => p.Discontinue(LocalNow), cancellationToken);

    public Task<Result<ProductDto>> ResumeAsync(int id, CancellationToken cancellationToken = default)
        => ChangeAsync(id, p => p.Resume(LocalNow), cancellationToken);

    private Task<Result<ProductDto>> ChangeAsync(int id, Action<Product> change, CancellationToken cancellationToken)
        => ExecuteAsync<ProductDto>(async () =>
        {
            var product = await Repository.GetByIdAsync(id, cancellationToken);
            if (product is null) return Result.Failure<ProductDto>(NotFound<Product>(id));

            change(product);
            await Repository.UpdateAsync(product, cancellationToken);
            await SaveChangesAsync(cancellationToken);
            await BeforeMapAsync(new[] { product }, cancellationToken);
            return Result.Success(ToDto(product));
        });

    /// <summary>AdventureWorks 의 날짜 열(ModifiedDate 등)은 서버 현지 시각(getdate())이라 같은 기준으로 넣는다.</summary>
    private DateTime LocalNow => Clock.UtcNow.ToLocalTime();

    protected override ISpecification<Product> ListSpecification() => new ProductSearch(null, null);

    protected override async Task BeforeMapAsync(IReadOnlyCollection<Product> entities, CancellationToken cancellationToken)
        => _names = (await ListCategoriesAsync(cancellationToken))
            .SelectMany(c => c.Subcategories.Select(s => (s.Id, Names: (s.Name, c.Name))))
            .ToDictionary(x => x.Id, x => x.Names);

    protected override ProductDto ToDto(Product p)
    {
        var names = p.ProductSubcategoryId is { } sid && _names.TryGetValue(sid, out var n) ? n : default;
        return new ProductDto(p.Id, p.Name, p.ProductNumber, p.ProductSubcategoryId, names.Subcategory, names.Category,
            p.Color, p.Size, p.StandardCost, p.ListPrice, p.SafetyStockLevel, p.ReorderPoint, p.SellStartDate, p.SellEndDate, p.ModifiedDate);
    }

    protected override Product CreateEntity(SaveProductRequest input) => Product.Create(Values(input), LocalNow);

    protected override void UpdateEntity(Product entity, SaveProductRequest input) => entity.Update(Values(input), LocalNow);

    protected override Task<Result> BeforeCreateAsync(Product entity, SaveProductRequest input, CancellationToken cancellationToken)
        => EnsureValidAsync(entity, cancellationToken);

    protected override Task<Result> BeforeUpdateAsync(Product entity, SaveProductRequest input, CancellationToken cancellationToken)
        => EnsureValidAsync(entity, cancellationToken);

    protected override async Task<Result> BeforeDeleteAsync(Product entity, CancellationToken cancellationToken)
        => await _references.FindReferenceAsync(entity.Id, cancellationToken) is { } table
            ? Result.Failure(Error.Conflict("product.in_use", NeoText.Get("product.in_use", entity.Name, table)))
            : Result.Success();

    private async Task<Result> EnsureValidAsync(Product product, CancellationToken cancellationToken)
    {
        if (product.ProductSubcategoryId is { } sid && await _subcategories.GetByIdAsync(sid, cancellationToken) is null)
            return Result.Failure(Error.Validation(NeoText.Get("neo.error.validation"),
                new Dictionary<string, string[]> { [nameof(SaveProductRequest.ProductSubcategoryId)] = new[] { NeoText.Get("product.subcategory_not_found") } }));

        if (await Repository.AnyAsync(new WhereSpecification<Product>(p => p.Name == product.Name && p.Id != product.Id), cancellationToken))
            return Result.Failure(Error.Conflict("product.duplicate_name", NeoText.Get("product.duplicate_name", product.Name)));

        return await Repository.AnyAsync(new WhereSpecification<Product>(p => p.ProductNumber == product.ProductNumber && p.Id != product.Id), cancellationToken)
            ? Result.Failure(Error.Conflict("product.duplicate_number", NeoText.Get("product.duplicate_number", product.ProductNumber)))
            : Result.Success();
    }

    private static ProductValues Values(SaveProductRequest x)
        => new(x.Name, x.ProductNumber, x.ProductSubcategoryId, x.Color, x.Size, x.StandardCost, x.ListPrice, x.SafetyStockLevel, x.ReorderPoint);
}

public sealed class SaveProductRequestValidator : ValidatorBase<SaveProductRequest>
{
    protected override void Rules(ValidationContext<SaveProductRequest> v, SaveProductRequest x)
    {
        v.Required(x.Name, NeoText.Get("product.name_required")).MaxLength(x.Name, Product.NameMaxLength);
        v.Required(x.ProductNumber, NeoText.Get("product.number_required")).MaxLength(x.ProductNumber, Product.NumberMaxLength);
        v.MaxLength(x.Color, Product.ColorMaxLength);
        v.MaxLength(x.Size, Product.SizeMaxLength);
        v.Must(x.StandardCost >= 0, NeoText.Get("product.price_non_negative"), nameof(x.StandardCost));
        v.Must(x.ListPrice >= 0, NeoText.Get("product.price_non_negative"), nameof(x.ListPrice));
        v.Must(x.SafetyStockLevel > 0, NeoText.Get("product.level_positive"), nameof(x.SafetyStockLevel));
        v.Must(x.ReorderPoint > 0, NeoText.Get("product.level_positive"), nameof(x.ReorderPoint));
    }
}

public sealed class ProductSearch : Specification<Product>
{
    public ProductSearch(string? keyword, IReadOnlyCollection<int>? subcategoryIds)
    {
        var k = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
        if (k is not null && subcategoryIds is not null)
            Where(p => (p.Name.Contains(k) || p.ProductNumber.Contains(k)) && p.ProductSubcategoryId != null && subcategoryIds.Contains(p.ProductSubcategoryId.Value));
        else if (k is not null)
            Where(p => p.Name.Contains(k) || p.ProductNumber.Contains(k));   // SQL Server 기본 정렬은 대소문자를 구분하지 않는다
        else if (subcategoryIds is not null)
            Where(p => p.ProductSubcategoryId != null && subcategoryIds.Contains(p.ProductSubcategoryId.Value));

        ApplyOrderBy(p => p.Name);
    }
}

public sealed class CategoriesByName : Specification<ProductCategory>
{
    public CategoriesByName() => ApplyOrderBy(c => c.Name);
}

public sealed class SubcategoriesByName : Specification<ProductSubcategory>
{
    public SubcategoriesByName() => ApplyOrderBy(s => s.Name);
}
