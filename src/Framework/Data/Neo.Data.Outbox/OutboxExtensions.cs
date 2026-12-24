using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Neo.Data.Outbox;

public static class OutboxModelBuilderExtensions
{
    /// <summary>아웃박스 테이블(NeoOutboxMessages)을 DbContext 모델에 넣는다 (OnModelCreating 에서).</summary>
    public static ModelBuilder AddNeoOutbox(this ModelBuilder builder)
    {
        NeoOutboxMessage.Configure(builder);
        return builder;
    }
}

public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// 트랜잭션 아웃박스 발행기를 등록한다 (설정 <c>Neo:Outbox</c>). TContext 의 OnModelCreating 에 <c>modelBuilder.AddNeoOutbox()</c>,
    /// 서비스에 <c>IEventBus</c>(AddNeoInfrastructure · AddNeoRabbitMq) 가 있어야 한다.
    /// 이벤트는 <c>db.AddOutboxEvent(e)</c> 로 넣고 같은 SaveChanges 로 저장한다.
    /// </summary>
    public static IServiceCollection AddNeoOutbox<TContext>(this IServiceCollection services, IConfiguration? configuration = null, Action<OutboxOptions>? configure = null)
        where TContext : DbContext
    {
        var options = new OutboxOptions();
        configuration?.GetSection(OutboxOptions.SectionName).Bind(options);
        configure?.Invoke(options);
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IOutboxProcessor, OutboxProcessor<TContext>>();
        if (options.RunPublisher)
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OutboxPublisherService>());
        return services;
    }
}
