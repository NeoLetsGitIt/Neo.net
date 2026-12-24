using System.Linq.Expressions;
using Neo.Core.Abstractions;
using Neo.Core.Domain;
using Neo.Core.Paging;
using Neo.Core.Specifications;
using Neo.Data.Auditing;

namespace Neo.Data.Repositories;

/// <summary>
/// 메모리상의 컬렉션을 대상으로 하는 저장소의 공통 구현 (메모리 DB, 파일 DB 가 상속).
/// 감사 필드 자동 기록, 소프트 삭제 필터, 정수/GUID 키 자동 할당을 처리한다.
/// </summary>
public abstract class CollectionRepositoryBase<TEntity, TKey> : IRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    protected CollectionRepositoryBase(IClock clock, ICurrentUser currentUser)
    {
        Clock = clock;
        CurrentUser = currentUser;
    }

    // 비교할 수 없는 키면 붙이지 않는다 (메모리에서 정렬할 수 없다)
    private static readonly Expression<Func<TEntity, object>>[] KeyOrder = typeof(IComparable).IsAssignableFrom(typeof(TKey)) ? [e => e.Id] : [];

    protected IClock Clock { get; }

    protected ICurrentUser CurrentUser { get; }

    /// <summary>현재 저장된 전체 항목의 스냅샷 (소프트 삭제 포함).</summary>
    protected abstract IEnumerable<TEntity> Snapshot();

    protected abstract TEntity? FindRaw(TKey id);

    protected abstract void Insert(TEntity entity);

    protected abstract void Replace(TEntity entity);

    protected abstract void Delete(TEntity entity);

    protected IQueryable<TEntity> Query()
    {
        var items = Snapshot();
        if (typeof(ISoftDeletable).IsAssignableFrom(typeof(TEntity)))
            items = items.Where(e => !((ISoftDeletable)e).IsDeleted);
        return items.AsQueryable();
    }

    public virtual Task<TEntity?> GetByIdAsync(TKey id, CancellationToken cancellationToken = default)
    {
        var entity = FindRaw(id);
        if (entity is ISoftDeletable { IsDeleted: true }) entity = null;
        return Task.FromResult(entity);
    }

    /// <summary>저장된 객체의 복사본을 준다 — UpdateAsync 를 부르기 전에는 다른 조회에 보이지 않는다.</summary>
    public virtual async Task<TEntity?> GetForUpdateAsync(TKey id, CancellationToken cancellationToken = default)
        => await GetByIdAsync(id, cancellationToken).ConfigureAwait(false) is { } entity ? EntityCloner.Clone(entity) : null;

    /// <summary>GetForUpdateAsync 가 복사본을 주므로 되돌릴 것이 없다.</summary>
    public virtual Task DiscardChangesAsync(TEntity entity, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public virtual Task<IReadOnlyList<TEntity>> ListAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<TEntity>>(SpecificationEvaluator.Apply(Query(), specification, keys: KeyOrder).ToList());

    public virtual Task<TEntity?> FirstOrDefaultAsync(ISpecification<TEntity> specification, CancellationToken cancellationToken = default)
        => Task.FromResult(SpecificationEvaluator.Apply(Query(), specification, keys: KeyOrder).FirstOrDefault());

    public virtual Task<int> CountAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => Task.FromResult(SpecificationEvaluator.Apply(Query(), specification, applyPaging: false).Count());

    public virtual Task<bool> AnyAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => Task.FromResult(SpecificationEvaluator.Apply(Query(), specification, applyPaging: false).Any());

    public virtual Task<PagedResult<TEntity>> PageAsync(PageRequest page, ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
    {
        var query = SpecificationEvaluator.Apply(Query(), specification, applyPaging: false, KeyOrder, paged: true);
        var total = query.LongCount();
        var items = query.Skip(page.Skip).Take(page.Size).ToList();
        return Task.FromResult(new PagedResult<TEntity>(items, page.Page, page.Size, total));
    }

    public virtual Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        EntityKeyAssigner.EnsureKey<TEntity, TKey>(entity, Snapshot());
        if (FindRaw(entity.Id) is not null)
            throw new InvalidOperationException($"{typeof(TEntity).Name}({entity.Id}) 이(가) 이미 존재합니다.");

        AuditHelper.OnCreated(entity, Clock, CurrentUser);
        Insert(entity);
        return Task.CompletedTask;
    }

    public virtual Task UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        if (FindRaw(entity.Id) is null)
            throw new InvalidOperationException($"{typeof(TEntity).Name}({entity.Id}) 을(를) 찾을 수 없습니다.");

        AuditHelper.OnUpdated(entity, Clock, CurrentUser);
        Replace(entity);
        return Task.CompletedTask;
    }

    public virtual Task RemoveAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        if (AuditHelper.TrySoftDelete(entity, Clock, CurrentUser))
            Replace(entity);
        else
            Delete(entity);
        return Task.CompletedTask;
    }
}
