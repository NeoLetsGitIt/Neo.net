using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Neo.Infrastructure.RabbitMQ;

public sealed class RabbitMqOptions
{
    public const string SectionName = "Neo:RabbitMq";

    /// <summary>AMQP URI (예: "amqp://user:pass@localhost:5672/vhost").</summary>
    public string Uri { get; set; } = "amqp://guest:guest@localhost:5672/";

    /// <summary>모든 서비스가 공유하는 topic exchange 이름.</summary>
    public string Exchange { get; set; } = "neo.events";

    /// <summary>이 서비스가 이벤트를 받을 큐 이름 (서비스마다 고유하게, 예: "heroes"). 비우면 소비하지 않는다.</summary>
    public string? QueueName { get; set; }

    /// <summary>동시에 처리 중일 수 있는 미확인 메시지 수.</summary>
    public ushort PrefetchCount { get; set; } = 16;

    /// <summary>처리 실패 메시지를 보낼 dead-letter exchange. 비우면 "{Exchange}.dlx".</summary>
    public string? DeadLetterExchange { get; set; }

    public string ClientName { get; set; } = Assembly.GetEntryAssembly()?.GetName().Name ?? "neo";
}

/// <summary>연결을 한 번만 맺고 공유한다 (자동 복구 활성화).</summary>
public sealed class RabbitMqConnection : IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public RabbitMqConnection(RabbitMqOptions options)
    {
        _options = options;
    }

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true }) return _connection;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;
            var factory = new ConnectionFactory
            {
                Uri = new Uri(_options.Uri),
                ClientProvidedName = _options.ClientName,
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
            };
            _connection = await factory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}

internal static class RabbitMqTopology
{
    public static string DeadLetterExchange(RabbitMqOptions o) => o.DeadLetterExchange ?? o.Exchange + ".dlx";

    public static Task DeclareExchangeAsync(IChannel channel, RabbitMqOptions o, CancellationToken ct)
        => channel.ExchangeDeclareAsync(o.Exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct);
}

/// <summary>
/// 통합 이벤트를 RabbitMQ topic exchange 로 발행한다.
/// 라우팅 키 = 이벤트 이름(<see cref="IntegrationEventNames"/>), 본문 = JSON, 영속 메시지, 발행 확인(publisher confirm).
/// </summary>
public sealed class RabbitMqEventBus : IEventBus, IAsyncDisposable
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqConnection _connection;
    private readonly RabbitMqOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IChannel? _channel;

    public RabbitMqEventBus(RabbitMqConnection connection, RabbitMqOptions options)
    {
        _connection = connection;
        _options = options;
    }

    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken = default) where TEvent : IIntegrationEvent
    {
        var name = IntegrationEventNames.Of(integrationEvent.GetType());
        var body = JsonSerializer.SerializeToUtf8Bytes(integrationEvent, integrationEvent.GetType(), Json);
        var properties = new BasicProperties
        {
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent,
            MessageId = integrationEvent.EventId.ToString(),
            Type = name,
            Timestamp = new AmqpTimestamp(new DateTimeOffset(integrationEvent.OccurredAtUtc).ToUnixTimeSeconds()),
        };

        // 채널은 스레드 안전하지 않으므로 발행을 직렬화한다.
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var channel = await GetChannelAsync(cancellationToken).ConfigureAwait(false);
            await channel.BasicPublishAsync(_options.Exchange, name, mandatory: false, properties, body, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<IChannel> GetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true }) return _channel;

        var connection = await _connection.GetAsync(cancellationToken).ConfigureAwait(false);
        _channel = await connection.CreateChannelAsync(
            new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
            cancellationToken).ConfigureAwait(false);
        await RabbitMqTopology.DeclareExchangeAsync(_channel, _options, cancellationToken).ConfigureAwait(false);
        return _channel;
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null) await _channel.DisposeAsync().ConfigureAwait(false);
        _gate.Dispose();
    }
}

/// <summary>
/// 서비스 큐에서 이벤트를 받아 IIntegrationEventHandler&lt;T&gt; 로 전달한다.
/// - 처리 성공: ack
/// - 처리 실패: 첫 시도는 재전달(requeue), 재전달된 메시지가 또 실패하면 dead-letter 로 보낸다
/// - 알 수 없는 이벤트: ack 후 무시 (다른 서비스용 이벤트가 섞여도 큐가 막히지 않게)
/// </summary>
public sealed class RabbitMqConsumerService : BackgroundService
{
    private readonly RabbitMqConnection _connection;
    private readonly RabbitMqOptions _options;
    private readonly IntegrationEventTypeRegistry _registry;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RabbitMqConsumerService> _logger;

    public RabbitMqConsumerService(
        RabbitMqConnection connection,
        RabbitMqOptions options,
        IntegrationEventTypeRegistry registry,
        IServiceScopeFactory scopeFactory,
        ILogger<RabbitMqConsumerService> logger)
    {
        _connection = connection;
        _options = options;
        _registry = registry;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_options.QueueName) || _registry.Names.Count == 0)
        {
            _logger.LogInformation("RabbitMQ 소비자 비활성 (QueueName 없음 또는 처리기 없음)");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConsumeAsync(stoppingToken).ConfigureAwait(false);
                return;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // 브로커가 아직 안 떠 있으면 잠시 후 다시 시도한다.
                _logger.LogWarning(ex, "RabbitMQ 연결 실패. 10초 후 재시도합니다.");
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        var connection = await _connection.GetAsync(stoppingToken).ConfigureAwait(false);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken).ConfigureAwait(false);

        var queue = _options.QueueName!;
        var dlx = RabbitMqTopology.DeadLetterExchange(_options);

        await RabbitMqTopology.DeclareExchangeAsync(channel, _options, stoppingToken).ConfigureAwait(false);
        await channel.ExchangeDeclareAsync(dlx, ExchangeType.Fanout, durable: true, autoDelete: false, cancellationToken: stoppingToken).ConfigureAwait(false);
        await channel.QueueDeclareAsync(queue + ".dead", durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken).ConfigureAwait(false);
        await channel.QueueBindAsync(queue + ".dead", dlx, string.Empty, cancellationToken: stoppingToken).ConfigureAwait(false);

        await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?> { ["x-dead-letter-exchange"] = dlx },
            cancellationToken: stoppingToken).ConfigureAwait(false);

        foreach (var name in _registry.Names)
            await channel.QueueBindAsync(queue, _options.Exchange, name, cancellationToken: stoppingToken).ConfigureAwait(false);

        await channel.BasicQosAsync(0, _options.PrefetchCount, global: false, stoppingToken).ConfigureAwait(false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, delivery) => HandleDeliveryAsync(channel, delivery, stoppingToken);
        await channel.BasicConsumeAsync(queue, autoAck: false, consumer, stoppingToken).ConfigureAwait(false);

        _logger.LogInformation("RabbitMQ 소비 시작: queue={Queue}, events={Events}", queue, string.Join(",", _registry.Names));
        await Task.Delay(Timeout.Infinite, stoppingToken).ConfigureAwait(false);
    }

    private async Task HandleDeliveryAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        var name = delivery.BasicProperties.Type ?? delivery.RoutingKey;
        var eventType = _registry.Find(name);
        if (eventType is null)
        {
            _logger.LogWarning("알 수 없는 이벤트 {Event} 를 건너뜁니다.", name);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken).ConfigureAwait(false);
            return;
        }

        try
        {
            var integrationEvent = (IIntegrationEvent)JsonSerializer.Deserialize(delivery.Body.Span, eventType, RabbitMqEventBus.Json)!;
            await using var scope = _scopeFactory.CreateAsyncScope();
            await IntegrationEventDispatcher.DispatchAsync(scope.ServiceProvider, integrationEvent, onHandlerError: null, stoppingToken).ConfigureAwait(false);
            await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, stoppingToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var requeue = !delivery.Redelivered;
            _logger.LogError(ex, "이벤트 {Event} 처리 실패 ({Action})", name, requeue ? "재시도" : "dead-letter");
            await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue, stoppingToken).ConfigureAwait(false);
        }
    }
}

public static class RabbitMqExtensions
{
    /// <summary>
    /// 설정 <c>Neo:RabbitMq</c> 이 있으면 RabbitMQ 를 켜고 true. 섹션이 없거나 Uri 를 빈 값으로 두면 아무것도 바꾸지 않는다.
    /// </summary>
    public static bool AddNeoRabbitMqIfConfigured(this IServiceCollection services, IConfiguration configuration, params Assembly[] handlerAssemblies)
    {
        var section = configuration.GetSection(RabbitMqOptions.SectionName);
        if (!section.Exists() || section[nameof(RabbitMqOptions.Uri)] is { Length: 0 }) return false;
        services.AddNeoRabbitMq(section.Bind, handlerAssemblies);
        return true;
    }

    /// <summary>
    /// IEventBus 를 RabbitMQ 로 교체하고, QueueName 이 있으면 소비자(호스티드 서비스)를 실행한다.
    /// 처리기는 handlerAssemblies 에서 찾는다 (AddNeoInfrastructure 에 넘긴 어셈블리와 같아도 된다).
    /// </summary>
    public static IServiceCollection AddNeoRabbitMq(this IServiceCollection services, Action<RabbitMqOptions> configure, params Assembly[] handlerAssemblies)
    {
        var options = new RabbitMqOptions();
        configure(options);

        services.AddSingleton(options);
        services.TryAddSingleton<RabbitMqConnection>();
        services.TryAddSingleton<RabbitMqEventBus>();
        services.Replace(ServiceDescriptor.Singleton<IEventBus>(sp => sp.GetRequiredService<RabbitMqEventBus>()));
        services.AddNeoIntegrationEventHandlers(handlerAssemblies);
        services.AddHostedService<RabbitMqConsumerService>();
        return services;
    }
}
