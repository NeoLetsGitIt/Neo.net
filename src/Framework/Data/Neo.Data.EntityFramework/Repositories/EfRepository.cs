using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata;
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

    /// <summary>기본 키 속성들 — 정렬의 마지막 기준.</summary>
    private IEnumerable<Expression<Func<TEntity, object>>> KeyOrder()
        => (Context.Model.FindEntityType(typeof(TEntity))?.FindPrimaryKey()?.Properties ?? [])
            .Select(p => p.Name)
            .Select(name => (Expression<Func<TEntity, object>>)(e => EF.Property<object>(e, name)));

    public virtual async Task<TEntity?> GetByIdAsync(TKey id, CancellationToken cancellationToken = default)
        => await Set.FindAsync(new object[] { id }, cancellationToken).ConfigureAwait(false);

    public virtual async Task<IReadOnlyList<TEntity>> ListAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => await EfSpecificationEvaluator.Apply(Set, specification, keys: KeyOrder()).ToListAsync(cancellationToken).ConfigureAwait(false);

    public virtual Task<TEntity?> FirstOrDefaultAsync(ISpecification<TEntity> specification, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification, keys: KeyOrder()).FirstOrDefaultAsync(cancellationToken);

    public virtual Task<int> CountAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false).CountAsync(cancellationToken);

    public virtual Task<bool> AnyAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
        => EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false).AnyAsync(cancellationToken);

    public virtual async Task<PagedResult<TEntity>> PageAsync(PageRequest page, ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default)
    {
        var query = EfSpecificationEvaluator.Apply(Set, specification, applyPaging: false, KeyOrder(), paged: true);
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

    /// <summary>EF 는 변경을 추적하므로 엔터티를 그대로 준다 — 그만둘 때 <see cref="DiscardChangesAsync"/> 가 추적을 끊는다.</summary>
    public virtual Task<TEntity?> GetForUpdateAsync(TKey id, CancellationToken cancellationToken = default) => GetByIdAsync(id, cancellationToken);

    /// <summary>
    /// 엔터티와, 그것을 외래 키로 가리키는 항목 중 바뀐 것(추가 · 수정 · 삭제)의 추적을 끊는다. 다음 조회는 DB 에서 새로 읽는다.
    /// </summary>
    public virtual Task DiscardChangesAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        var root = Context.Entry(entity);
        if (root.State == EntityState.Detached) return Task.CompletedTask;

        Context.ChangeTracker.DetectChanges();
        var tracked = Context.ChangeTracker.Entries().ToList();
        var graph = new List<EntityEntry> { root };
        for (var i = 0; i < graph.Count; i++)
            graph.AddRange(tracked.Where(e => !graph.Contains(e) && DependsOn(e, graph[i])).ToList());

        // 딸린 것부터 끊는다. 바뀌지 않은 항목은 추적을 유지한다 (소유 형식은 주인과 함께만 있을 수 있어 항상 끊는다)
        var autoDetect = Context.ChangeTracker.AutoDetectChangesEnabled;
        Context.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            for (var i = graph.Count - 1; i > 0; i--)
                if (graph[i].State != EntityState.Unchanged || graph[i].Metadata.IsOwned())
                    graph[i].State = EntityState.Detached;
            root.State = EntityState.Detached;
        }
        finally
        {
            Context.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }

        return Task.CompletedTask;
    }

    private static bool DependsOn(EntityEntry dependent, EntityEntry principal)
        => dependent.Metadata.GetForeignKeys()
            .Where(fk => fk.PrincipalEntityType.IsAssignableFrom(principal.Metadata))
            .Any(fk => PointsTo(fk, principal, p => dependent.Property(p.Name).CurrentValue)
                // 컬렉션에서 뺀 항목은 지금 외래 키가 비었을 수 있으므로 원래 값도 본다
                || (dependent.State != EntityState.Added && PointsTo(fk, principal, p => dependent.Property(p.Name).OriginalValue)));

    private static bool PointsTo(IForeignKey foreignKey, EntityEntry principal, Func<IProperty, object?> valueOf)
    {
        for (var i = 0; i < foreignKey.Properties.Count; i++)
        {
            var key = foreignKey.PrincipalKey.Properties[i];
            if (valueOf(foreignKey.Properties[i]) is not { } value || !key.GetKeyValueComparer().Equals(value, principal.Property(key.Name).CurrentValue))
                return false;
        }

        return true;
    }
}

public static class EfSpecificationEvaluator
{
    public static IQueryable<T> Apply<T>(IQueryable<T> query, ISpecification<T>? spec, bool applyPaging = true,
        IEnumerable<Expression<Func<T, object>>>? keys = null, bool paged = false) where T : class
    {
        if (spec is not null)
        {
            query = spec.Includes.Aggregate(query, (q, include) => q.Include(include));
            query = spec.IncludeStrings.Aggregate(query, (q, include) => q.Include(include));
            if (spec.AsNoTracking) query = query.AsNoTracking();
        }

        return SpecificationEvaluator.Apply(query, spec, applyPaging, keys, paged);
    }
}
