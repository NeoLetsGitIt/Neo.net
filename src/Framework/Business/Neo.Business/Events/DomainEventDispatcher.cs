using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Domain;

namespace Neo.Business.Events;

/// <summary>도메인 이벤트 처리기. 하나의 이벤트에 여러 처리기를 등록할 수 있다.</summary>
public interface IDomainEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken);
}

/// <summary>DI 에 등록된 IDomainEventHandler&lt;T&gt; 들에게 이벤트를 전달한다 (같은 스코프, 순차 실행).</summary>
public sealed class DomainEventDispatcher : IDomainEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, Func<object, IDomainEvent, CancellationToken, Task>> Invokers = new();
    private readonly IServiceProvider _services;

    public DomainEventDispatcher(IServiceProvider services)
    {
        _services = services;
    }

    public async Task DispatchAsync(IEnumerable<IDomainEvent> domainEvents, CancellationToken cancellationToken = default)
    {
        foreach (var domainEvent in domainEvents)
        {
            var eventType = domainEvent.GetType();
            var handlerType = typeof(IDomainEventHandler<>).MakeGenericType(eventType);
            var invoker = Invokers.GetOrAdd(eventType, CreateInvoker);

            foreach (var handler in _services.GetServices(handlerType))
            {
                if (handler is not null)
                    await invoker(handler, domainEvent, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static Func<object, IDomainEvent, CancellationToken, Task> CreateInvoker(Type eventType)
    {
        var method = typeof(DomainEventDispatcher)
            .GetMethod(nameof(Invoke), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(eventType);
        return (Func<object, IDomainEvent, CancellationToken, Task>)Delegate.CreateDelegate(typeof(Func<object, IDomainEvent, CancellationToken, Task>), method);
    }

    private static Task Invoke<TEvent>(object handler, IDomainEvent domainEvent, CancellationToken cancellationToken)
        where TEvent : IDomainEvent
        => ((IDomainEventHandler<TEvent>)handler).HandleAsync((TEvent)domainEvent, cancellationToken);
}
