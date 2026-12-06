using Neo.Business.Services;
using Neo.Business.Validation;
using Neo.Core.DependencyInjection;
using Neo.Core.Localization;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;
using Neo.Heroes.Contracts;
using Neo.Heroes.Domain;
using Neo.Infrastructure.Caching;

namespace Neo.Heroes.Application;

public interface IHeroService : ICrudService<int, HeroDto, SaveHeroRequest, SaveHeroRequest>
{
    Task<Result<PagedResult<HeroDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ComicDto>> ListComicsAsync(CancellationToken cancellationToken = default);
}

public sealed class HeroService
    : CrudServiceBase<Hero, int, HeroDto, SaveHeroRequest, SaveHeroRequest>, IHeroService, IScopedDependency
{
    private const string ComicsCacheKey = "heroes:comics";

    private readonly IRepository<Comic, int> _comics;
    private readonly ICacheService _cache;
    private IReadOnlyDictionary<int, string> _comicNames = new Dictionary<int, string>();

    public HeroService(IAppServiceContext context, IRepository<Hero, int> heroes, IRepository<Comic, int> comics, ICacheService cache)
        : base(context, heroes)
    {
        _comics = comics;
        _cache = cache;
    }

    /// <summary>코믹스는 거의 바뀌지 않는 참조 데이터이므로 캐시한다 (Redis 를 켜면 서버 간 공유).</summary>
    public Task<IReadOnlyList<ComicDto>> ListComicsAsync(CancellationToken cancellationToken = default)
        => _cache.GetOrCreateAsync<IReadOnlyList<ComicDto>>(ComicsCacheKey, async ct =>
        {
            var comics = await _comics.ListAsync(new ComicsByName(), ct);
            return comics.Select(c => new ComicDto(c.Id, c.Name)).ToList();
        }, TimeSpan.FromHours(1), cancellationToken);

    public async Task<Result<PagedResult<HeroDto>>> SearchAsync(string? keyword, PageRequest page, CancellationToken cancellationToken = default)
        => Result.Success(await PageAsync(page, new HeroSearch(keyword), cancellationToken));

    protected override ISpecification<Hero> ListSpecification() => new HeroSearch(null);

    protected override async Task BeforeMapAsync(IReadOnlyCollection<Hero> entities, CancellationToken cancellationToken)
        => _comicNames = (await ListComicsAsync(cancellationToken)).ToDictionary(c => c.Id, c => c.Name);

    protected override HeroDto ToDto(Hero h)
        => new(h.Id, h.HeroName, h.FirstName, h.LastName, h.ComicId, _comicNames.GetValueOrDefault(h.ComicId), h.CreatedAtUtc, h.CreatedBy);

    protected override Hero CreateEntity(SaveHeroRequest input)
        => Hero.Create(input.HeroName, input.FirstName, input.LastName, input.ComicId);

    protected override void UpdateEntity(Hero entity, SaveHeroRequest input)
        => entity.Update(input.HeroName, input.FirstName, input.LastName, input.ComicId);

    protected override async Task<Result> BeforeCreateAsync(Hero entity, SaveHeroRequest input, CancellationToken cancellationToken)
        => await EnsureValidAsync(entity, cancellationToken);

    protected override async Task<Result> BeforeUpdateAsync(Hero entity, SaveHeroRequest input, CancellationToken cancellationToken)
        => await EnsureValidAsync(entity, cancellationToken);

    private async Task<Result> EnsureValidAsync(Hero hero, CancellationToken cancellationToken)
    {
        if (await _comics.GetByIdAsync(hero.ComicId, cancellationToken) is null)
            return Result.Failure(Error.Validation(NeoText.Get("neo.error.validation"), new Dictionary<string, string[]> { [nameof(SaveHeroRequest.ComicId)] = new[] { NeoText.Get("hero.comic_not_found") } }));

        var duplicate = await Repository.AnyAsync(new WhereSpecification<Hero>(h => h.HeroName == hero.HeroName && h.Id != hero.Id), cancellationToken);
        return duplicate
            ? Result.Failure(Error.Conflict("hero.duplicate_name", NeoText.Get("hero.duplicate_name", hero.HeroName)))
            : Result.Success();
    }
}

public sealed class SaveHeroRequestValidator : ValidatorBase<SaveHeroRequest>
{
    protected override void Rules(ValidationContext<SaveHeroRequest> v, SaveHeroRequest x)
    {
        v.Required(x.HeroName, NeoText.Get("hero.name_required")).MaxLength(x.HeroName, Hero.NameMaxLength);
        v.MaxLength(x.FirstName, Hero.NameMaxLength);
        v.MaxLength(x.LastName, Hero.NameMaxLength);
        v.Must(x.ComicId > 0, NeoText.Get("hero.comic_required"), nameof(x.ComicId));
    }
}

public sealed class HeroSearch : Specification<Hero>
{
    public HeroSearch(string? keyword)
    {
        if (!string.IsNullOrWhiteSpace(keyword))
        {
            // DB 마다 대소문자 구분이 다르므로(SQLite: 구분, SQL Server 기본: 무시) 소문자로 맞춰 비교한다.
            var k = keyword.Trim().ToLower();
            Where(h => h.HeroName.ToLower().Contains(k) || h.FirstName.ToLower().Contains(k) || h.LastName.ToLower().Contains(k));
        }

        ApplyOrderBy(h => h.HeroName);
    }
}

public sealed class ComicsByName : Specification<Comic>
{
    public ComicsByName() => ApplyOrderBy(c => c.Name);
}
