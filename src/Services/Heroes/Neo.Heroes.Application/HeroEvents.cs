using Microsoft.Extensions.Logging;
using Neo.Business.Events;
using Neo.Heroes.Contracts;
using Neo.Heroes.Domain;
using Neo.Infrastructure.Messaging;
using Neo.Infrastructure.Realtime;

namespace Neo.Heroes.Application;

/// <summary>
/// 다른 서비스에 알리는 통합 이벤트. 이름은 서비스 간 계약이므로 고정한다.
/// 기본은 프로세스 내 버스, Neo:RabbitMq 를 설정하면 RabbitMQ 로 전달된다.
/// </summary>
[IntegrationEventName("heroes.hero-registered")]
public sealed record HeroRegisteredIntegrationEvent(string HeroName, int ComicId, string? RegisteredBy) : IntegrationEvent;

/// <summary>도메인 이벤트(저장 직후, 같은 프로세스) → 통합 이벤트(다른 서비스용)로 변환해 발행한다.</summary>
public sealed class PublishHeroRegistered : IDomainEventHandler<HeroCreated>
{
    private readonly IEventBus _bus;
    private readonly Neo.Core.Abstractions.ICurrentUser _user;

    public PublishHeroRegistered(IEventBus bus, Neo.Core.Abstractions.ICurrentUser user)
    {
        _bus = bus;
        _user = user;
    }

    public Task HandleAsync(HeroCreated domainEvent, CancellationToken cancellationToken)
        => _bus.PublishAsync(new HeroRegisteredIntegrationEvent(domainEvent.HeroName, domainEvent.ComicId, _user.UserName), cancellationToken);
}

/// <summary>통합 이벤트 수신 예 (실제로는 다른 서비스에 있는 처리기: 알림 발송, 검색 색인 갱신 등).</summary>
public sealed class LogHeroRegistered : IIntegrationEventHandler<HeroRegisteredIntegrationEvent>
{
    private readonly ILogger<LogHeroRegistered> _logger;

    public LogHeroRegistered(ILogger<LogHeroRegistered> logger) => _logger = logger;

    public Task HandleAsync(HeroRegisteredIntegrationEvent e, CancellationToken cancellationToken)
    {
        _logger.LogInformation("새 히어로 등록 알림: {HeroName} (by {User})", e.HeroName, e.RegisteredBy ?? "익명");
        return Task.CompletedTask;
    }
}

/// <summary>
/// 통합 이벤트 → 연결된 클라이언트에 실시간 push. 애플리케이션은 IRealtimeNotifier(추상화)만 알고 SignalR 은 모른다 —
/// 웹이 AddNeoRealtime&lt;HeroesHub&gt; 로 SignalR 구현을 붙인다. 서버가 여러 대면 Redis 백플레인이 다른 서버의 연결에도 전달한다.
/// </summary>
public sealed class PushHeroRegistered : IIntegrationEventHandler<HeroRegisteredIntegrationEvent>
{
    private readonly IRealtimeNotifier _notifier;

    public PushHeroRegistered(IRealtimeNotifier notifier) => _notifier = notifier;

    public Task HandleAsync(HeroRegisteredIntegrationEvent e, CancellationToken cancellationToken)
        => _notifier.BroadcastAsync(HeroesRealtime.HeroRegistered, new HeroRegisteredMessage(e.HeroName, e.ComicId, e.RegisteredBy), cancellationToken);
}
