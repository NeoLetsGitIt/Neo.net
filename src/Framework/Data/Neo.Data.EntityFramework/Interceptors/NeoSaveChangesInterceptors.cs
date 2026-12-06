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

/// <summary>저장 성공 후 애그리거트의 도메인 이벤트를 발행한다.</summary>
public sealed class DomainEventInterceptor : SaveChangesInterceptor
{
    private readonly IServiceProvider _services;

    public DomainEventInterceptor(IServiceProvider services)
    {
        _services = services;
    }

    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        await DispatchAsync(eventData.Context, cancellationToken).ConfigureAwait(false);
        return await base.SavedChangesAsync(eventData, result, cancellationToken).ConfigureAwait(false);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        DispatchAsync(eventData.Context, CancellationToken.None).GetAwaiter().GetResult();
        return base.SavedChanges(eventData, result);
    }

    private async Task DispatchAsync(DbContext? context, CancellationToken cancellationToken)
    {
        if (context is null) return;
        var dispatcher = _services.GetService<IDomainEventDispatcher>();
        if (dispatcher is null) return;

        var aggregates = context.ChangeTracker.Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(e => e.DomainEvents.Count > 0)
            .ToList();
        if (aggregates.Count == 0) return;

        var events = aggregates.SelectMany(a => a.DomainEvents).ToList();
        aggregates.ForEach(a => a.ClearDomainEvents());

        await dispatcher.DispatchAsync(events, cancellationToken).ConfigureAwait(false);
    }
}
