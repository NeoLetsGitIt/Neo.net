using Neo.Business.Services;
using Neo.Business.Validation;
using Neo.Core.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;
using Neo.Infrastructure.Caching;
using Neo.WideWorldImporters.Contracts;
using Neo.WideWorldImporters.Domain;

namespace Neo.WideWorldImporters.Application;

public interface IStockItemService : ICrudService<int, StockItemDto, SaveStockItemRequest, SaveStockItemRequest>
{
    Task<Result<PagedResult<StockItemDto>>> SearchAsync(string? keyword, int? supplierId, PageRequest page, CancellationToken cancellationToken = default);

    Task<StockItemLookupsDto> GetLookupsAsync(CancellationToken cancellationToken = default);
}

/// <summary>지우려는 품목을 주문·송장·재고 이력 등이 참조하는지 확인한다 (인프라 계층이 구현).</summary>
public interface IStockItemReferences
{
    Task<string?> FindReferenceAsync(int stockItemId, CancellationToken cancellationToken = default);
}

/// <summary>WWI 의 모든 행에 들어가는 "마지막으로 고친 사람"(Application.People.PersonID). 로그인 회원은 별도 DB 라 설정 값 하나를 쓴다.</summary>
public sealed class WideWorldImportersOptions
{
    public const string SectionName = "Neo:WideWorldImporters";

    /// <summary>기본 1 = "Data Conversion Only" (샘플 DB 의 시스템 사용자).</summary>
    public int EditedByPersonId { get; set; } = 1;
}

public sealed class StockItemService
    : CrudServiceBase<StockItem, int, StockItemDto, SaveStockItemRequest, SaveStockItemRequest>, IStockItemService, IScopedDependency
{
    private const string LookupsCacheKey = "wideworldimporters:lookups";

    private readonly IRepository<Supplier, int> _suppliers;
    private readonly IRepository<Color, int> _colors;
    private readonly IStockItemReferences _references;
    private readonly ICacheService _cache;
    private readonly WideWorldImportersOptions _options;
    private Dictionary<int, string> _supplierNames = new();
    private Dictionary<int, string> _colorNames = new();

    public StockItemService(
        IAppServiceContext context,
        IRepository<StockItem, int> items,
        IRepository<Supplier, int> suppliers,
        IRepository<Color, int> colors,
        IStockItemReferences references,
        ICacheService cache,
        WideWorldImportersOptions options)
        : base(context, items)
    {
        _suppliers = suppliers;
        _colors = colors;
        _references = references;
        _cache = cache;
        _options = options;
    }

    /// <summary>공급업체·색상은 거의 바뀌지 않는 참조 데이터라 캐시한다.</summary>
    public Task<StockItemLookupsDto> GetLookupsAsync(CancellationToken cancellationToken = default)
        => _cache.GetOrCreateAsync(LookupsCacheKey, async ct =>
        {
            var suppliers = await _suppliers.ListAsync(new SuppliersByName(), ct);
            var colors = await _colors.ListAsync(new ColorsByName(), ct);
            return new StockItemLookupsDto(
                suppliers.Select(s => new LookupDto(s.Id, s.Name)).ToList(),
                colors.Select(c => new LookupDto(c.Id, c.Name)).ToList());
        }, TimeSpan.FromHours(1), cancellationToken);

    public async Task<Result<PagedResult<StockItemDto>>> SearchAsync(string? keyword, int? supplierId, PageRequest page, CancellationToken cancellationToken = default)
        => Result.Success(await PageAsync(page, new StockItemSearch(keyword, supplierId), cancellationToken));

    protected override ISpecification<StockItem> ListSpecification() => new StockItemSearch(null, null);

    protected override async Task BeforeMapAsync(IReadOnlyCollection<StockItem> entities, CancellationToken cancellationToken)
    {
        var lookups = await GetLookupsAsync(cancellationToken);
        _supplierNames = lookups.Suppliers.ToDictionary(s => s.Id, s => s.Name);
        _colorNames = lookups.Colors.ToDictionary(c => c.Id, c => c.Name);
    }

    protected override StockItemDto ToDto(StockItem s)
        => new(s.Id, s.Name, s.SupplierId, _supplierNames.GetValueOrDefault(s.SupplierId),
            s.ColorId, s.ColorId is { } cid ? _colorNames.GetValueOrDefault(cid) : null,
            s.Brand, s.Size, s.LeadTimeDays, s.QuantityPerOuter, s.IsChillerStock, s.TaxRate, s.UnitPrice, s.RecommendedRetailPrice);

    protected override StockItem CreateEntity(SaveStockItemRequest input) => StockItem.Create(Values(input), _options.EditedByPersonId);

    protected override void UpdateEntity(StockItem entity, SaveStockItemRequest input) => entity.Update(Values(input), _options.EditedByPersonId);

    protected override Task<Result> BeforeCreateAsync(StockItem entity, SaveStockItemRequest input, CancellationToken cancellationToken)
        => EnsureValidAsync(entity, cancellationToken);

    protected override Task<Result> BeforeUpdateAsync(StockItem entity, SaveStockItemRequest input, CancellationToken cancellationToken)
        => EnsureValidAsync(entity, cancellationToken);

    protected override async Task<Result> BeforeDeleteAsync(StockItem entity, CancellationToken cancellationToken)
        => await _references.FindReferenceAsync(entity.Id, cancellationToken) is { } table
            ? Result.Failure(Error.Conflict("stock_item.in_use", NeoText.Get("stock_item.in_use", entity.Name, table)))
            : Result.Success();

    private async Task<Result> EnsureValidAsync(StockItem item, CancellationToken cancellationToken)
    {
        var lookups = await GetLookupsAsync(cancellationToken);
        var fields = new Dictionary<string, string[]>();
        if (lookups.Suppliers.All(s => s.Id != item.SupplierId))
            fields[nameof(SaveStockItemRequest.SupplierId)] = new[] { NeoText.Get("stock_item.supplier_not_found") };
        if (item.ColorId is { } cid && lookups.Colors.All(c => c.Id != cid))
            fields[nameof(SaveStockItemRequest.ColorId)] = new[] { NeoText.Get("stock_item.color_not_found") };
        if (fields.Count > 0)
            return Result.Failure(Error.Validation(NeoText.Get("neo.error.validation"), fields));

        return await Repository.AnyAsync(new WhereSpecification<StockItem>(s => s.Name == item.Name && s.Id != item.Id), cancellationToken)
            ? Result.Failure(Error.Conflict("stock_item.duplicate_name", NeoText.Get("stock_item.duplicate_name", item.Name)))
            : Result.Success();
    }

    private static StockItemValues Values(SaveStockItemRequest x)
        => new(x.Name, x.SupplierId, x.ColorId, x.Brand, x.Size, x.LeadTimeDays, x.QuantityPerOuter, x.IsChillerStock, x.TaxRate, x.UnitPrice, x.RecommendedRetailPrice);
}

public sealed class SaveStockItemRequestValidator : ValidatorBase<SaveStockItemRequest>
{
    protected override void Rules(ValidationContext<SaveStockItemRequest> v, SaveStockItemRequest x)
    {
        v.Required(x.Name, NeoText.Get("stock_item.name_required")).MaxLength(x.Name, StockItem.NameMaxLength);
        v.MaxLength(x.Brand, StockItem.BrandMaxLength);
        v.MaxLength(x.Size, StockItem.SizeMaxLength);
        v.Must(x.SupplierId > 0, NeoText.Get("stock_item.supplier_required"), nameof(x.SupplierId));
        v.Must(x.UnitPrice >= 0, NeoText.Get("stock_item.non_negative"), nameof(x.UnitPrice));
        v.Must(x.RecommendedRetailPrice is null or >= 0, NeoText.Get("stock_item.non_negative"), nameof(x.RecommendedRetailPrice));
        v.Must(x.TaxRate is >= 0 and <= 100, NeoText.Get("stock_item.tax_rate_range"), nameof(x.TaxRate));
        v.Must(x.LeadTimeDays >= 0, NeoText.Get("stock_item.non_negative"), nameof(x.LeadTimeDays));
        v.Must(x.QuantityPerOuter >= 1, NeoText.Get("stock_item.quantity_positive"), nameof(x.QuantityPerOuter));
    }
}

public sealed class StockItemSearch : Specification<StockItem>
{
    public StockItemSearch(string? keyword, int? supplierId)
    {
        var k = string.IsNullOrWhiteSpace(keyword) ? null : keyword.Trim();
        if (k is not null && supplierId is { } sid)
            Where(s => (s.Name.Contains(k) || (s.Brand != null && s.Brand.Contains(k))) && s.SupplierId == sid);
        else if (k is not null)
            Where(s => s.Name.Contains(k) || (s.Brand != null && s.Brand.Contains(k)));   // WWI 기본 정렬은 대소문자를 구분하지 않는다
        else if (supplierId is { } only)
            Where(s => s.SupplierId == only);

        ApplyOrderBy(s => s.Name);
    }
}

public sealed class SuppliersByName : Specification<Supplier>
{
    public SuppliersByName() => ApplyOrderBy(s => s.Name);
}

public sealed class ColorsByName : Specification<Color>
{
    public ColorsByName() => ApplyOrderBy(c => c.Name);
}
