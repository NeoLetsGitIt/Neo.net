using Microsoft.Extensions.Logging;
using Neo.Business.Events;
using Neo.Heroes.Domain;
using Neo.Infrastructure.Messaging;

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
