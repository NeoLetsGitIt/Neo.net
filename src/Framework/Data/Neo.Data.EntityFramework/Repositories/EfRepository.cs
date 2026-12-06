using Microsoft.EntityFrameworkCore;
using Neo.Core.Domain;
using Neo.Core.Paging;
using Neo.Core.Specifications;
using Neo.Data.Repositories;

namespace Neo.Data.EntityFramework.Repositories;

/// <summary>EF Core 기반 범용 저장소. 엔터티 전용 조회가 필요하면 상속해서 확장한다.</summary>
public class EfRepository<TEntity, TKey> : IRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public EfRepository(DbContext context)
    {
        Context = context;
    }

    protected DbContext Context { get; }

    protected DbSet<TEntity> Set => Context.Set<TEntity>();

    public virtual async Task<TEntity?> GetByIdAsync(TKey id, CancellationToken cancellationToken = default)
        => await Set.FindAsync(new object[] { id }, cancellationToken).ConfigureAwait(false);

    public virtual async Task<IReadOnlyList<TEntity>> ListAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => await EfSpecificationEvaluator.Apply(Set, specification).ToListAsync(cancellationToken).ConfigureAwait(false);

    public virtual Task<TEntity?> FirstOrDefaultAsync(ISpecification<TEntity> specification, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification).FirstOrDefaultAsync(cancellationToken);

    public virtual Task<int> CountAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false).CountAsync(cancellationToken);

    public virtual Task<bool> AnyAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false).AnyAsync(cancellationToken);

    public virtual async Task<PagedResult<TEntity>> PageAsync(PageRequest page, ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
    {
        var query = EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false);
        var total = await query.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var items = await query.Skip(page.Skip).Take(page.Size).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new PagedResult<TEntity>(items, page.Page, page.Size, total);
    }

    public virtual async Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
        => await Set.AddAsync(entity, cancellationToken).ConfigureAwait(false);

    public virtual Task UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        if (Context.Entry(entity).State == EntityState.Detached)
            Set.Update(entity);
        return Task.CompletedTask;
    }

    public virtual Task RemoveAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        Set.Remove(entity);
        return Task.CompletedTask;
    }
}

public static class EfSpecificationEvaluator
{
    public static IQueryable<T> Apply<T>(IQueryable<T> query, ISpecification<T>? spec, bool applyPaging = true) where T : class
    {
        if (spec is null) return query;

        query = spec.Includes.Aggregate(query, (q, include) => q.Include(include));
        query = spec.IncludeStrings.Aggregate(query, (q, include) => q.Include(include));
        if (spec.AsNoTracking) query = query.AsNoTracking();

        return SpecificationEvaluator.Apply(query, spec, applyPaging);
    }
}
