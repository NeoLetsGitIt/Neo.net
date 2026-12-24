using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Abstractions;
using Neo.Core.Domain;
using Neo.Data.Auditing;

namespace Neo.Data.EntityFramework.Interceptors;

/// <summary>저장 직전 감사 필드를 채우고, ISoftDeletable 의 삭제를 수정(IsDeleted=true)으로 바꾼다.</summary>
public sealed class AuditingInterceptor : SaveChangesInterceptor
{
    private readonly IClock _clock;
    private readonly ICurrentUser _currentUser;

    public AuditingInterceptor(IClock clock, ICurrentUser currentUser)
    {
        _clock = clock;
        _currentUser = currentUser;
    }

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Apply(DbContext? context)
    {
        if (context is null) return;

        foreach (var entry in context.ChangeTracker.Entries().ToList())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    AuditHelper.OnCreated(entry.Entity, _clock, _currentUser);
                    break;
                case EntityState.Modified:
                    AuditHelper.OnUpdated(entry.Entity, _clock, _currentUser);
                    break;
                case EntityState.Deleted when AuditHelper.TrySoftDelete(entry.Entity, _clock, _currentUser):
                    entry.State = EntityState.Modified;
                    break;
            }
        }
    }
}

/// <summary>
/// 저장에 성공한 애그리거트의 도메인 이벤트를 발행한다.
/// 트랜잭션 밖이면 저장 직후, 트랜잭션 안이면 모아 두었다가 커밋한 뒤에 발행하고 롤백하면 버린다.
/// 커밋은 EF 로 한다 (IUnitOfWork.BeginTransactionAsync 또는 Database.BeginTransaction) — DbTransaction 을 직접 커밋하면 알 수 없어 발행하지 못한다.
/// </summary>
public sealed class DomainEventInterceptor : SaveChangesInterceptor, IDbTransactionInterceptor
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<Guid, PendingTransaction> _pending = new();

    public DomainEventInterceptor(IServiceProvider services)
    {
        _services = services;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await PublishOrHoldAsync(eventData.Context, cancellationToken).ConfigureAwait(false);
        return await base.SavedChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        PublishOrHoldAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    // Database.BeginTransaction 으로 직접 연 트랜잭션. 이 시점에는 EF 가 끝난 트랜잭션을 아직 붙들고 있어
    // 처리기가 같은 DbContext 로 저장할 수 없다 — 그래서 EfUnitOfWork 의 트랜잭션은 커밋이 완전히 끝난 뒤 따로 발행한다.
    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        => PublishCommittedAsync(eventData.TransactionId, cancellationToken);

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData)
        => PublishCommittedAsync(eventData.TransactionId, CancellationToken.None).GetAwaiter().GetResult();

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        _pending.Remove(eventData.TransactionId);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => _pending.Remove(eventData.TransactionId);

    /// <summary>EfUnitOfWork 가 연 트랜잭션 — 커밋 뒤 발행을 EfUnitOfWork 가 <see cref="PublishAsync"/> 로 한다.</summary>
    internal void Own(Guid transactionId) => _pending[transactionId] = new PendingTransaction { OwnedByUnitOfWork = true };

    /// <summary>모아 둔 이벤트를 발행한다.</summary>
    internal Task PublishAsync(Guid transactionId, CancellationToken cancellationToken)
        => _pending.Remove(transactionId, out var pending) ? DispatchAsync(pending.Events, cancellationToken) : Task.CompletedTask;

    /// <summary>커밋하지 않고 끝난 트랜잭션의 이벤트를 버린다.</summary>
    internal void Discard(Guid transactionId) => _pending.Remove(transactionId);

    private Task PublishCommittedAsync(Guid transactionId, CancellationToken cancellationToken)
        => _pending.TryGetValue(transactionId, out var pending) && !pending.OwnedByUnitOfWork
            ? PublishAsync(transactionId, cancellationToken)
            : Task.CompletedTask;

    private Task PublishOrHoldAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null) return Task.CompletedTask;

        var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(e => e.DomainEvents.Count > 0)
            .ToList();
        if (aggregates.Count == 0 || _services.GetService<IDomainEventDispatcher>() is null) return Task.CompletedTask;

        var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());

        if (context.Database.CurrentTransaction is not { } transaction) return DispatchAsync(events, cancellationToken);

        if (!_pending.TryGetValue(transaction.TransactionId, out var pending))
            _pending[transaction.TransactionId] = pending = new PendingTransaction();
        pending.Events.AddRange(events);
        return Task.CompletedTask;
    }

    private Task DispatchAsync(IReadOnlyCollection<IDomainEvent> events, CancellationToken cancellationToken)
        => events.Count > 0 && _services.GetService<IDomainEventDispatcher>() is { } dispatcher
            ? dispatcher.DispatchAsync(events, cancellationToken)
            : Task.CompletedTask;

    private sealed class PendingTransaction
    {
        public List<IDomainEvent> Events { get; } = new();

        public bool OwnedByUnitOfWork { get; init; }
    }
}
