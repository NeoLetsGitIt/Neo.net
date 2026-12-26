using Neo.Core.Domain;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Core.Specifications;
using Neo.Data.Repositories;

namespace Neo.Business.Services;

public interface ICrudService<in TKey, TDto, in TCreate, in TUpdate>
{
    Task<Result<TDto>> GetAsync(TKey id, CancellationToken cancellationToken = default);

    Task<Result<PagedResult<TDto>>> ListAsync(PageRequest page, CancellationToken cancellationToken = default);

    Task<Result<TDto>> CreateAsync(TCreate input, CancellationToken cancellationToken = default);

    Task<Result<TDto>> UpdateAsync(TKey id, TUpdate input, CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(TKey id, CancellationToken cancellationToken = default);
}

/// <summary>
/// 표준 CRUD 유스케이스 기반 클래스. 매핑 3개만 구현하면 조회/목록/생성/수정/삭제가 완성된다.
/// 검증은 DI 에 등록된 IValidator&lt;TCreate&gt; / IValidator&lt;TUpdate&gt; 로 자동 수행된다.
/// </summary>
public abstract class CrudServiceBase<TEntity, TKey, TDto, TCreate, TUpdate>
    : ApplicationServiceBase, ICrudService<TKey, TDto, TCreate, TUpdate>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    protected CrudServiceBase(IAppServiceContext context, IRepository<TEntity, TKey> repository)
        : base(context)
    {
        Repository = repository;
    }

    protected IRepository<TEntity, TKey> Repository { get; }

    protected abstract TDto ToDto(TEntity entity);

    protected abstract TEntity CreateEntity(TCreate input);

    protected abstract void UpdateEntity(TEntity entity, TUpdate input);

    /// <summary>목록 조회 시 적용할 필터/정렬. 기본값은 조건 없음.</summary>
    protected virtual ISpecification<TEntity>? ListSpecification() => null;

    /// <summary>저장 직전 훅 (중복 검사 등 저장소 조회가 필요한 규칙).</summary>
    protected virtual Task<Result> BeforeCreateAsync(TEntity entity, TCreate input, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());

    /// <summary>수정 저장 직전 훅. entity 에는 이미 입력이 반영되어 있고, 실패를 돌려주면 그 변경은 버려진다.</summary>
    protected virtual Task<Result> BeforeUpdateAsync(TEntity entity, TUpdate input, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());

    protected virtual Task<Result> BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken)
        => Task.FromResult(Result.Success());

    /// <summary>
    /// ToDto 직전에 한 번 호출된다. 매핑에 필요한 연관 데이터(코드명, 사용자 이름 등)를
    /// 엔터티마다 조회하지 말고 여기서 한 번에 불러오면 N+1 조회를 피할 수 있다.
    /// </summary>
    protected virtual Task BeforeMapAsync(IReadOnlyCollection<TEntity> entities, CancellationToken cancellationToken)
        => Task.CompletedTask;

    public virtual async Task<Result<TDto>> GetAsync(TKey id, CancellationToken cancellationToken = default)
    {
        var entity = await Repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (entity is null) return NotFound<TEntity>(id);

        await BeforeMapAsync(new[] { entity }, cancellationToken).ConfigureAwait(false);
        return Result.Success(ToDto(entity));
    }

    public virtual async Task<Result<PagedResult<TDto>>> ListAsync(PageRequest page, CancellationToken cancellationToken = default)
        => Result.Success(await PageAsync(page, ListSpecification(), cancellationToken).ConfigureAwait(false));

    /// <summary>명세로 페이지 조회 후 DTO 로 변환한다 (검색 기능 구현용).</summary>
    protected async Task<PagedResult<TDto>> PageAsync(PageRequest page, ISpecification<TEntity>? specification, CancellationToken cancellationToken)
    {
        var paged = await Repository.PageAsync(page, specification, cancellationToken).ConfigureAwait(false);
        await BeforeMapAsync(paged.Items.ToList(), cancellationToken).ConfigureAwait(false);
        return paged.Map(ToDto);
    }

    public virtual Task<Result<TDto>> CreateAsync(TCreate input, CancellationToken cancellationToken = default)
        => ExecuteAsync<TDto>(async () =>
        {
            var validation = Validate(input);
            if (validation.IsFailure) return Result.Failure<TDto>(validation.Error);

            var entity = CreateEntity(input);
            var before = await BeforeCreateAsync(entity, input, cancellationToken).ConfigureAwait(false);
            if (before.IsFailure) return Result.Failure<TDto>(before.Error);

            await SaveOrDiscardAsync(entity, () => Repository.AddAsync(entity, cancellationToken), cancellationToken).ConfigureAwait(false);
            await BeforeMapAsync(new[] { entity }, cancellationToken).ConfigureAwait(false);
            return Result.Success(ToDto(entity));
        });

    public virtual Task<Result<TDto>> UpdateAsync(TKey id, TUpdate input, CancellationToken cancellationToken = default)
        => ExecuteAsync<TDto>(async () =>
        {
            var validation = Validate(input);
            if (validation.IsFailure) return Result.Failure<TDto>(validation.Error);

            var entity = await Repository.GetForUpdateAsync(id, cancellationToken).ConfigureAwait(false);
            if (entity is null) return Result.Failure<TDto>(NotFound<TEntity>(id));

            // 거절되거나 예외가 나면 바꾼 값을 버린다 — 같은 스코프의 다음 저장에 섞여 들어가지 않게
            var saved = false;
            try
            {
                UpdateEntity(entity, input);
                var before = await BeforeUpdateAsync(entity, input, cancellationToken).ConfigureAwait(false);
                if (before.IsFailure) return Result.Failure<TDto>(before.Error);

                await Repository.UpdateAsync(entity, cancellationToken).ConfigureAwait(false);
                await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                saved = true;
            }
            finally
            {
                if (!saved) await Repository.DiscardChangesAsync(entity, CancellationToken.None).ConfigureAwait(false);
            }

            await BeforeMapAsync(new[] { entity }, cancellationToken).ConfigureAwait(false);
            return Result.Success(ToDto(entity));
        });

    public virtual Task<Result> DeleteAsync(TKey id, CancellationToken cancellationToken = default)
        => ExecuteAsync(async () =>
        {
            var entity = await Repository.GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
            if (entity is null) return Result.Failure(NotFound<TEntity>(id));

            var before = await BeforeDeleteAsync(entity, cancellationToken).ConfigureAwait(false);
            if (before.IsFailure) return before;

            await SaveOrDiscardAsync(entity, () => Repository.RemoveAsync(entity, cancellationToken), cancellationToken).ConfigureAwait(false);
            return Result.Success();
        });

    /// <summary>바꾸고 저장한다. 저장하지 못하면 바꾼 것을 버린다 — 같은 스코프의 다음 저장이 같은 오류로 또 실패하지 않게.</summary>
    private async Task SaveOrDiscardAsync(TEntity entity, Func<Task> change, CancellationToken cancellationToken)
    {
        var saved = false;
        try
        {
            await change().ConfigureAwait(false);
            await SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            saved = true;
        }
        finally
        {
            if (!saved) await Repository.DiscardChangesAsync(entity, CancellationToken.None).ConfigureAwait(false);
        }
    }
}
