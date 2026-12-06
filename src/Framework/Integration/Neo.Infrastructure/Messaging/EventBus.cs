using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Neo.Infrastructure.Messaging;

/// <summary>
/// 서비스(모듈) 간 통합 이벤트. 도메인 이벤트(같은 트랜잭션 내부)와 달리
/// 다른 서비스에 알리는 용도이며, 메시지 브로커(RabbitMQ 등)로 전달될 수 있다.
/// 서비스 간에 공유되므로 이름(<see cref="IntegrationEventNameAttribute"/>)과 형태를 함부로 바꾸지 않는다.
/// </summary>
public interface IIntegrationEvent
{
    Guid EventId { get; }
    DateTime OccurredAtUtc { get; }
}

public abstract record IntegrationEvent : IIntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();
    public DateTime OccurredAtUtc { get; init; } = DateTime.UtcNow;
}

/// <summary>브로커에서 사용할 이벤트 이름(라우팅 키). 없으면 타입 이름을 사용한다.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class IntegrationEventNameAttribute : Attribute
{
    public IntegrationEventNameAttribute(string name) => Name = name;

    public string Name { get; }
}

public static class IntegrationEventNames
{
    private static readonly ConcurrentDictionary<Type, string> Cache = new();

    public static string Of(Type eventType)
        => Cache.GetOrAdd(eventType, t => t.GetCustomAttribute<IntegrationEventNameAttribute>()?.Name ?? t.Name);

    public static string Of<TEvent>() => Of(typeof(TEvent));
}

public interface IIntegrationEventHandler<in TEvent> where TEvent : IIntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}

public interface IEventBus
{
    Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent;
}

/// <summary>런타임 타입만 아는 이벤트를 등록된 IIntegrationEventHandler&lt;T&gt; 들에게 전달한다 (브로커 소비자 공용).</summary>
public static class IntegrationEventDispatcher
{
    private static readonly ConcurrentDictionary<Type, Func<IServiceProvider, IIntegrationEvent, Func<object, Exception, Task>?, CancellationToken, Task<int>>> Invokers = new();

    /// <summary>
    /// 처리기들을 순서대로 실행하고 실행한 처리기 수를 반환한다.
    /// onHandlerError 가 null 이면 첫 실패에서 예외를 던진다 (브로커가 재전달하도록).
    /// </summary>
    public static Task<int> DispatchAsync(
        IServiceProvider scopedServices,
        IIntegrationEvent integrationEvent,
        Func<object, Exception, Task>? onHandlerError,
        CancellationToken cancellationToken)
    {
        var invoker = Invokers.GetOrAdd(integrationEvent.GetType(), type =>
        {
            var method = typeof(IntegrationEventDispatcher)
                .GetMethod(nameof(InvokeAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type);
            return method.CreateDelegate<Func<IServiceProvider, IIntegrationEvent, Func<object, Exception, Task>?, CancellationToken, Task<int>>>();
        });
        return invoker(scopedServices, integrationEvent, onHandlerError, cancellationToken);
    }

    private static async Task<int> InvokeAsync<TEvent>(
        IServiceProvider services,
        IIntegrationEvent integrationEvent,
        Func<object, Exception, Task>? onHandlerError,
        CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        var count = 0;
        foreach (var handler in services.GetServices<IIntegrationEventHandler<TEvent>>())
        {
            try
            {
                await handler.HandleAsync((TEvent)integrationEvent, cancellationToken).ConfigureAwait(false);
                count++;
            }
            catch (Exception ex) when (onHandlerError is not null && ex is not OperationCanceledException)
            {
                await onHandlerError(handler, ex).ConfigureAwait(false);
            }
        }

        return count;
    }
}

/// <summary>
/// 프로세스 내 이벤트 버스. 발행 측과 분리된 새 스코프에서 처리기를 실행하며,
/// 한 처리기의 실패가 다른 처리기나 발행 측에 영향을 주지 않는다.
/// 단일 프로세스 단계에서 사용하고, 분산 환경에서는 AddNeoRabbitMq 로 교체한다.
/// </summary>
public sealed class InMemoryEventBus : IEventBus
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InMemoryEventBus> _logger;

    public InMemoryEventBus(IServiceScopeFactory scopeFactory, ILogger<InMemoryEventBus> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        await IntegrationEventDispatcher.DispatchAsync(scope.ServiceProvider, integrationEvent, (handler, ex) =>
        {
            _logger.LogError(ex, "통합 이벤트 {Event}({EventId}) 처리 실패: {Handler}", typeof(TEvent).Name, integrationEvent.EventId, handler.GetType().Name);
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);
    }
}
