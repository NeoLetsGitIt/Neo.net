using Neo.Business.Services;
using Neo.Business.Validation;
using Neo.Core.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;
using Neo.Starter.Contracts;
using Neo.Starter.Domain;

namespace Neo.Starter.Application;

public interface IItemService : ICrudService<int, ItemDto, SaveItemRequest, SaveItemRequest>
{
    Task<Result<PagedResult<ItemDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default);
}

/// <summary>CRUD 는 CrudServiceBase 가 처리한다 (검증 → 엔터티 생성 → 저장 전 확인 → 저장).</summary>
public sealed class ItemService
    : CrudServiceBase<Item, int, ItemDto, SaveItemRequest, SaveItemRequest>, IItemService, IScopedDependency
{
    public ItemService(IAppServiceContext context, IRepository<Item, int> items) : base(context, items)
    {
    }

    public async Task<Result<PagedResult<ItemDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default)
        => Result.Success(await PageAsync(page, new ItemSearch(keyword), cancellationToken));

    protected override ISpecification<Item> ListSpecification() => new ItemSearch(null);

    protected override ItemDto ToDto(Item i) => new(i.Id, i.Name, i.Description, i.CreatedAtUtc, i.CreatedBy);

    protected override Item CreateEntity(SaveItemRequest input) => Item.Create(input.Name, input.Description);

    protected override void UpdateEntity(Item entity, SaveItemRequest input) => entity.Update(input.Name, input.Description);

    protected override Task<Result> BeforeCreateAsync(Item entity, SaveItemRequest input, CancellationToken cancellationToken)
        => EnsureUniqueAsync(entity, cancellationToken);

    protected override Task<Result> BeforeUpdateAsync(Item entity, SaveItemRequest input, CancellationToken cancellationToken)
        => EnsureUniqueAsync(entity, cancellationToken);

    private async Task<Result> EnsureUniqueAsync(Item item, CancellationToken cancellationToken)
    {
        var duplicate = await Repository.AnyAsync(new WhereSpecification<Item>(i => i.Name == item.Name && i.Id != item.Id), cancellationToken);
        return duplicate
            ? Result.Failure(Error.Conflict("item.duplicate_name", NeoText.Get("item.duplicate_name", item.Name)))
            : Result.Success();
    }
}

public sealed class SaveItemRequestValidator : ValidatorBase<SaveItemRequest>
{
    protected override void Rules(ValidationContext<SaveItemRequest> v, SaveItemRequest x)
    {
        v.Required(x.Name, NeoText.Get("item.name_required")).MaxLength(x.Name, Item.NameMaxLength);
        v.MaxLength(x.Description, Item.DescriptionMaxLength);
    }
}

public sealed class ItemSearch : Specification<Item>
{
    public ItemSearch(string? keyword)
    {
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            // DB 마다 대소문자 규칙이 다르므로 소문자로 맞춰 비교한다.
            var k = keyword.Trim().ToLower();
            Where(i => i.Name.ToLower().Contains(k) || i.Description.ToLower().Contains(k));
        }

        ApplyOrderBy(i => i.Name);
    }
}
