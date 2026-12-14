using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Messaging;

namespace Neo.Economy.Outbox;

/// <summary>
/// 트랜잭션 아웃박스의 한 줄 — 업무 데이터와 <b>같은 SaveChanges</b> 로 저장한 통합 이벤트.
/// 발행기(<see cref="IOutboxProcessor"/>)가 나중에 <see cref="IEventBus"/> 로 보내고 처리 시각을 적는다.
/// 저장이 롤백되면 이벤트도 없고, 저장되면 브로커가 잠시 죽어 있어도 언젠가 보낸다 (최소 한 번 — 받는 쪽은 EventId 로 중복을 거른다).
/// </summary>
public sealed class NeoOutboxMessage
{
    public const int TypeMaxLength = 512;
    public const int NameMaxLength = 200;
    public const int ErrorMaxLength = 2000;

    /// <summary>이벤트의 EventId.</summary>
    public Guid Id { get; set; }

    /// <summary>이벤트 이름 (IntegrationEventNames — 로그 · 조회용).</summary>
    public string EventName { get; set; } = string.Empty;

    /// <summary>CLR 형식 ("네임스페이스.형식, 어셈블리") — 발행할 때 이 형식으로 되살린다.</summary>
    public string EventType { get; set; } = string.Empty;

    /// <summary>이벤트 JSON.</summary>
    public string Payload { get; set; } = string.Empty;

    public DateTime OccurredAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>발행 시도 횟수.</summary>
    public int Attempts { get; set; }

    /// <summary>이 시각 이후에 (다시) 보낸다.</summary>
    public DateTime NextAttemptAtUtc { get; set; }

    /// <summary>발행기 하나가 잡고 있는 동안 (여러 서버가 같은 줄을 보내지 않게). 지나면 다른 발행기가 잡을 수 있다.</summary>
    public DateTime? LockedUntilUtc { get; set; }

    public string? LockedBy { get; set; }

    /// <summary>보낸 시각. 있으면 끝.</summary>
    public DateTime? ProcessedAtUtc { get; set; }

    /// <summary>포기한 시각 (MaxAttempts 를 넘었거나 형식을 찾지 못함). 다시 보내려면 null 로 되돌리고 NextAttemptAtUtc 를 지금으로.</summary>
    public DateTime? FailedAtUtc { get; set; }

    public string? LastError { get; set; }

    internal static void Configure(ModelBuilder builder)
    {
        builder.Entity<NeoOutboxMessage>(b =>
        {
            b.ToTable("NeoOutboxMessages");
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).ValueGeneratedNever();
            b.Property(m => m.EventName).IsRequired().HasMaxLength(NameMaxLength);
            b.Property(m => m.EventType).IsRequired().HasMaxLength(TypeMaxLength);
            b.Property(m => m.Payload).IsRequired();
            b.Property(m => m.LockedBy).HasMaxLength(64);
            b.Property(m => m.LastError).HasMaxLength(ErrorMaxLength);
            b.HasIndex(m => new { m.ProcessedAtUtc, m.NextAttemptAtUtc });
        });
    }
}

/// <summary>아웃박스 설정 (<c>Neo:Outbox</c>).</summary>
public sealed class OutboxOptions
{
    public const string SectionName = "Neo:Outbox";

    /// <summary>이 서버에서 발행기를 돌린다 (false 면 넣기만 — 다른 작업자가 보낸다). 기본 true.</summary>
    public bool RunPublisher { get; set; } = true;

    /// <summary>보낼 것이 없을 때 기다리는 시간. 기본 1초.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>한 번에 잡는 줄 수. 기본 50.</summary>
    public int BatchSize { get; set; } = 50;

    /// <summary>이 횟수만큼 실패하면 포기한다 (FailedAtUtc · 오류 로그). 기본 10.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>재시도 대기 — 시도마다 두 배 (RetryBaseDelay × 2^(시도-1)), 최대 RetryMaxDelay. 기본 2초 · 5분.</summary>
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(2);

    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>한 줄을 잡고 있는 최대 시간 (발행기가 죽으면 이 시간 뒤 다른 발행기가 보낸다). 기본 1분.</summary>
    public TimeSpan LockTimeout { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>보낸 줄을 지우기 전까지 남겨 두는 시간. 0 이하면 지우지 않는다. 기본 7일.</summary>
    public TimeSpan RetainProcessed { get; set; } = TimeSpan.FromDays(7);

    internal void Validate()
    {
        if (BatchSize < 1) throw new InvalidOperationException("Neo:Outbox:BatchSize 는 1 이상이어야 합니다.");
        if (MaxAttempts < 1) throw new InvalidOperationException("Neo:Outbox:MaxAttempts 는 1 이상이어야 합니다.");
        if (PollInterval <= TimeSpan.Zero) throw new InvalidOperationException("Neo:Outbox:PollInterval 은 0 보다 커야 합니다.");
        if (LockTimeout <= TimeSpan.Zero) throw new InvalidOperationException("Neo:Outbox:LockTimeout 은 0 보다 커야 합니다.");
    }
}

public static class OutboxDbContextExtensions
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// 이벤트를 아웃박스에 넣는다 — 다음 SaveChanges 에 업무 데이터와 함께 저장된다.
    /// DbContext 모델에 <c>modelBuilder.AddNeoOutbox()</c> 가 있어야 한다.
    /// </summary>
    public static NeoOutboxMessage AddOutboxEvent(this DbContext db, IIntegrationEvent integrationEvent, DateTime? nowUtc = null)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (db.Model.FindEntityType(typeof(NeoOutboxMessage)) is null)
            throw new InvalidOperationException($"{db.GetType().Name} 에 아웃박스 테이블이 없습니다 — OnModelCreating 에서 modelBuilder.AddNeoOutbox() 를 호출하세요.");

        var type = integrationEvent.GetType();
        var now = nowUtc ?? DateTime.UtcNow;
        var message = new NeoOutboxMessage
        {
            Id = integrationEvent.EventId,
            EventName = Truncate(IntegrationEventNames.Of(type), NeoOutboxMessage.NameMaxLength),
            EventType = TypeName(type),
            Payload = JsonSerializer.Serialize(integrationEvent, type, Json),
            OccurredAtUtc = integrationEvent.OccurredAtUtc,
            CreatedAtUtc = now,
            NextAttemptAtUtc = now,
        };
        db.Set<NeoOutboxMessage>().Add(message);
        return message;
    }

    internal static string TypeName(Type type)
    {
        var name = type.FullName + ", " + type.Assembly.GetName().Name;
        if (name.Length > NeoOutboxMessage.TypeMaxLength)
            throw new InvalidOperationException($"이벤트 형식 이름이 너무 깁니다 ({name.Length}자): {name}");
        return name;
    }

    internal static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>아웃박스에서 보낼 것을 한 번 처리한다 (발행 서비스가 주기적으로 부른다 — 테스트 · 수동 실행에도 쓴다).</summary>
public interface IOutboxProcessor
{
    /// <summary>지금 보낼 줄을 최대 BatchSize 개 잡아 보낸다. 보낸 줄 수를 돌려준다 (실패한 줄은 세지 않는다).</summary>
    Task<int> ProcessOnceAsync(CancellationToken cancellationToken = default);
}

internal sealed class OutboxProcessor<TContext> : IOutboxProcessor where TContext : DbContext
{
    private static readonly MethodInfo PublishMethod = typeof(IEventBus).GetMethod(nameof(IEventBus.PublishAsync))!;
    private static readonly ConcurrentDictionary<Type, Func<IEventBus, IIntegrationEvent, CancellationToken, Task>> Publishers = new();
    private static readonly ConcurrentDictionary<string, Type?> Types = new();

    private readonly IServiceScopeFactory _scopes;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly string _instance = Guid.NewGuid().ToString("N");
    private DateTime _lastCleanup = DateTime.MinValue;

    public OutboxProcessor(IServiceScopeFactory scopes, OutboxOptions options, TimeProvider clock, ILogger<OutboxProcessor<TContext>> logger)
    {
        _scopes = scopes;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    public async Task<int> ProcessOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IEventBus>();
        var set = db.Set<NeoOutboxMessage>();
        var now = Now();

        var ids = await set.AsNoTracking()
            .Where(m => m.ProcessedAtUtc == null && m.FailedAtUtc == null && m.NextAttemptAtUtc <= now
                        && (m.LockedUntilUtc == null || m.LockedUntilUtc < now))
            .OrderBy(m => m.CreatedAtUtc)
            .Select(m => m.Id)
            .Take(_options.BatchSize)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var published = 0;
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            now = Now();
            var lockedUntil = now + _options.LockTimeout;
            var claimed = await set
                .Where(m => m.Id == id && m.ProcessedAtUtc == null && m.FailedAtUtc == null
                            && (m.LockedUntilUtc == null || m.LockedUntilUtc < now))
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.LockedUntilUtc, lockedUntil).SetProperty(m => m.LockedBy, _instance), cancellationToken)
                .ConfigureAwait(false);
            if (claimed == 0) continue;   // 다른 발행기가 먼저 잡았다

            var message = await set.AsNoTracking().FirstAsync(m => m.Id == id, cancellationToken).ConfigureAwait(false);
            if (await PublishAsync(set, bus, message, cancellationToken).ConfigureAwait(false)) published++;
        }

        await CleanupAsync(set, cancellationToken).ConfigureAwait(false);
        return published;
    }

    private async Task<bool> PublishAsync(DbSet<NeoOutboxMessage> set, IEventBus bus, NeoOutboxMessage message, CancellationToken cancellationToken)
    {
        var attempts = message.Attempts + 1;
        bool permanent;
        Exception error;
        try
        {
            var type = Types.GetOrAdd(message.EventType, static name => Type.GetType(name, throwOnError: false));
            if (type is null || !typeof(IIntegrationEvent).IsAssignableFrom(type))
            {
                permanent = true;
                error = new InvalidOperationException($"이벤트 형식을 찾을 수 없습니다: {message.EventType}");
            }
            else
            {
                var integrationEvent = (IIntegrationEvent)(JsonSerializer.Deserialize(message.Payload, type, OutboxDbContextExtensions.Json)
                    ?? throw new InvalidOperationException("이벤트 JSON 이 비어 있습니다."));
                await Publisher(type)(bus, integrationEvent, cancellationToken).ConfigureAwait(false);

                var done = Now();
                await set.Where(m => m.Id == message.Id && m.LockedBy == _instance)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(m => m.ProcessedAtUtc, done)
                        .SetProperty(m => m.Attempts, attempts)
                        .SetProperty(m => m.LockedUntilUtc, (DateTime?)null)
                        .SetProperty(m => m.LastError, (string?)null), CancellationToken.None)
                    .ConfigureAwait(false);
                return true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 멈추는 중 — 잠금은 LockTimeout 뒤 풀리고 다시 보낸다.
            throw;
        }
        catch (JsonException ex)
        {
            permanent = true;
            error = ex;
        }
        catch (Exception ex)
        {
            permanent = false;
            error = ex;
        }

        var now = Now();
        var giveUp = permanent || attempts >= _options.MaxAttempts;
        var next = now + RetryDelay(attempts);
        var text = OutboxDbContextExtensions.Truncate(error.GetType().Name + ": " + error.Message, NeoOutboxMessage.ErrorMaxLength);
        await set.Where(m => m.Id == message.Id && m.LockedBy == _instance)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Attempts, attempts)
                .SetProperty(m => m.LastError, text)
                .SetProperty(m => m.NextAttemptAtUtc, next)
                .SetProperty(m => m.FailedAtUtc, giveUp ? now : (DateTime?)null)
                .SetProperty(m => m.LockedUntilUtc, (DateTime?)null), CancellationToken.None)
            .ConfigureAwait(false);

        if (giveUp)
            _logger.LogError(error, "아웃박스 이벤트 {Event}({EventId}) 발행을 포기했습니다 ({Attempts}회 시도)", message.EventName, message.Id, attempts);
        else
            _logger.LogWarning(error, "아웃박스 이벤트 {Event}({EventId}) 발행 실패 — {Next:O} 에 다시 시도 ({Attempts}회째)", message.EventName, message.Id, next, attempts);
        return false;
    }

    internal TimeSpan RetryDelay(int attempts)
    {
        var factor = Math.Pow(2, Math.Min(attempts - 1, 30));
        var ticks = Math.Min(_options.RetryBaseDelay.Ticks * factor, _options.RetryMaxDelay.Ticks);
        return TimeSpan.FromTicks((long)Math.Max(ticks, 0));
    }

    private async Task CleanupAsync(DbSet<NeoOutboxMessage> set, CancellationToken cancellationToken)
    {
        if (_options.RetainProcessed <= TimeSpan.Zero) return;
        var now = Now();
        if (now - _lastCleanup < TimeSpan.FromMinutes(10)) return;
        _lastCleanup = now;
        var before = now - _options.RetainProcessed;
        await set.Where(m => m.ProcessedAtUtc != null && m.ProcessedAtUtc < before).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private DateTime Now() => _clock.GetUtcNow().UtcDateTime;

    private static Func<IEventBus, IIntegrationEvent, CancellationToken, Task> Publisher(Type type)
        => Publishers.GetOrAdd(type, static t =>
        {
            var method = PublishMethod.MakeGenericMethod(t);
            return (bus, integrationEvent, ct) =>
            {
                try
                {
                    return (Task)method.Invoke(bus, [integrationEvent, ct])!;
                }
                catch (TargetInvocationException ex) when (ex.InnerException is not null)
                {
                    return Task.FromException(ex.InnerException);
                }
            };
        });
}

/// <summary>아웃박스 발행기 — PollInterval 마다 <see cref="IOutboxProcessor"/> 를 돌린다 (가득 찬 배치면 바로 다음 배치).</summary>
internal sealed class OutboxPublisherService : BackgroundService
{
    private readonly IOutboxProcessor _processor;
    private readonly OutboxOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<OutboxPublisherService> _logger;

    public OutboxPublisherService(IOutboxProcessor processor, OutboxOptions options, TimeProvider clock, ILogger<OutboxPublisherService> logger)
    {
        _processor = processor;
        _options = options;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                published = await _processor.ProcessOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "아웃박스 발행 중 오류");
            }

            if (published >= _options.BatchSize) continue;
            try
            {
                await Task.Delay(_options.PollInterval, _clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
