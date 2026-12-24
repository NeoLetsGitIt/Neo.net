using Neo.Core.Domain;
using Neo.Core.Paging;
using Neo.Core.Specifications;

namespace Neo.Data.Repositories;

/// <summary>
/// 조회 전용 저장소. 구현체: EF Core(SQL Server/MariaDB/SQLite), 메모리, 파일(JSON/XML).
/// 서비스 코드는 이 인터페이스에만 의존하므로 저장소 종류를 설정만으로 바꿀 수 있다.
/// </summary>
public interface IReadRepository<TEntity, in TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task<TEntity?> GetByIdAsync(TKey id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TEntity>> ListAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default);

    Task<TEntity?> FirstOrDefaultAsync(ISpecification<TEntity> specification, CancellationToken cancellationToken = default);

    Task<int> CountAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default);

    Task<bool> AnyAsync(ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default);

    /// <summary>명세의 필터/정렬을 적용하고 페이지 단위로 조회한다 (명세의 Skip/Take 는 무시).</summary>
    Task<PagedResult<TEntity>> PageAsync(PageRequest page, ISpecification<TEntity>? specification = null, CancellationToken cancellationToken = default);
}

/// <summary>쓰기 가능한 저장소. 변경 사항은 <see cref="IUnitOfWork.SaveChangesAsync"/> 호출 시 반영된다.</summary>
public interface IRepository<TEntity, in TKey> : IReadRepository<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    Task AddAsync(TEntity entity, CancellationToken cancellationToken = default);

    Task UpdateAsync(TEntity entity, CancellationToken cancellationToken = default);

    Task RemoveAsync(TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>
    /// 수정할 엔터티를 조회한다. 돌려준 객체를 바꿔도 <see cref="UpdateAsync"/> 를 부르기 전에는 저장된 값이 바뀌지 않아야 한다
    /// (메모리·파일 저장소는 복사본을 준다). 수정을 그만두면 <see cref="DiscardChangesAsync"/> 를 부른다.
    /// 기본 구현은 <see cref="IReadRepository{TEntity, TKey}.GetByIdAsync"/> 와 같다.
    /// </summary>
    Task<TEntity?> GetForUpdateAsync(TKey id, CancellationToken cancellationToken = default) => GetByIdAsync(id, cancellationToken);

    /// <summary>
    /// 엔터티(와 거기 딸린 항목)의 저장하지 않은 변경을 버린다 — 같은 스코프에서 다음 저장이 일어나도 반영되지 않는다.
    /// 부른 뒤에는 그 객체를 더 쓰지 않는다. 변경을 추적하는 저장소만 구현하면 된다.
    /// </summary>
    Task DiscardChangesAsync(TEntity entity, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>트랜잭션 경계. 한 요청(스코프) 안의 변경을 한 번에 저장한다.</summary>
public interface IUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
}

public interface IUnitOfWorkTransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken = default);

    Task RollbackAsync(CancellationToken cancellationToken = default);
}

/// <summary>트랜잭션을 지원하지 않는 저장소용 (메모리/파일).</summary>
public sealed class NoOpTransaction : IUnitOfWorkTransaction
{
    public static readonly NoOpTransaction Instance = new();

    public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task RollbackAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
