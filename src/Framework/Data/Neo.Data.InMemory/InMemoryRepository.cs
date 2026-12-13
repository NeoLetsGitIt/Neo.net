using System.Collections.Concurrent;
using Neo.Core.Abstractions;
using Neo.Core.Domain;
using Neo.Data.Repositories;

namespace Neo.Data.InMemory;

/// <summary>프로세스 메모리에 엔터티 타입별 컬렉션을 보관한다 (싱글턴).</summary>
public sealed class InMemoryDataStore
{
    private readonly ConcurrentDictionary<Type, object> _tables = new();

    public ConcurrentDictionary<TKey, TEntity> Table<TEntity, TKey>() where TKey : notnull
        => (ConcurrentDictionary<TKey, TEntity>)_tables.GetOrAdd(typeof(TEntity), _ => new ConcurrentDictionary<TKey, TEntity>());

    public void Clear() => _tables.Clear();
}

/// <summary>순수 메모리 저장소. 변경은 즉시 반영된다 (UnitOfWork 는 no-op).</summary>
public class InMemoryRepository<TEntity, TKey> : CollectionRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private static readonly object KeyLock = new();
    private readonly ConcurrentDictionary<TKey, TEntity> _table;

    public InMemoryRepository(InMemoryDataStore store, IClock clock, ICurrentUser currentUser)
        : base(clock, currentUser)
    {
        _table = store.Table<TEntity, TKey>();
    }

    protected override IEnumerable<TEntity> Snapshot() => _table.Values.ToList();

    protected override TEntity? FindRaw(TKey id) => _table.TryGetValue(id, out var e) ? e : null;

    public override Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        // 정수 키 자동 증가가 동시에 같은 값을 만들지 않도록 직렬화한다.
        lock (KeyLock)
        {
            return base.AddAsync(entity, cancellationToken);
        }
    }

    protected override void Insert(TEntity entity)
    {
        if (!_table.TryAdd(entity.Id, entity))
            throw new InvalidOperationException($"{typeof(TEntity).Name}({entity.Id}) 이(가) 이미 존재합니다.");
    }

    protected override void Replace(TEntity entity) => _table[entity.Id] = entity;

    protected override void Delete(TEntity entity) => _table.TryRemove(entity.Id, out _);
}

public sealed class InMemoryUnitOfWork : IUnitOfWork
{
    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

    public Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IUnitOfWorkTransaction>(NoOpTransaction.Instance);
}
