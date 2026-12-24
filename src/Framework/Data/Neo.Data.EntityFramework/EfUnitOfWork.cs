using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Neo.Data.EntityFramework.Interceptors;
using Neo.Data.Repositories;

namespace Neo.Data.EntityFramework;

public sealed class EfUnitOfWork : IUnitOfWork
{
    private readonly DbContext _context;
    private readonly DomainEventInterceptor? _events;

    public EfUnitOfWork(DbContext context, DomainEventInterceptor? events = null)
    {
        _context = context;
        _events = events;
    }

    public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
        => _context.SaveChangesAsync(cancellationToken);

    public async Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
    {
        // 이미 트랜잭션이 진행 중이면 바깥 트랜잭션에 참여한다 (중첩 호출 안전).
        if (_context.Database.CurrentTransaction is not null)
            return NoOpTransaction.Instance;

        var transaction = await _context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        _events?.Own(transaction.TransactionId);
        return new EfTransaction(transaction, _events);
    }

    private sealed class EfTransaction : IUnitOfWorkTransaction
    {
        private readonly IDbContextTransaction _transaction;
        private readonly DomainEventInterceptor? _events;
        private readonly Guid _id;

        public EfTransaction(IDbContextTransaction transaction, DomainEventInterceptor? events)
        {
            _transaction = transaction;
            _events = events;
            _id = transaction.TransactionId;
        }

        /// <summary>커밋한 뒤, 트랜잭션 안에서 저장한 도메인 이벤트를 발행한다.</summary>
        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            if (_events is not null) await _events.PublishAsync(_id, cancellationToken).ConfigureAwait(false);
        }

        public Task RollbackAsync(CancellationToken cancellationToken = default) => _transaction.RollbackAsync(cancellationToken);

        public ValueTask DisposeAsync()
        {
            _events?.Discard(_id);
            return _transaction.DisposeAsync();
        }
    }
}
