using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Neo.Infrastructure.BackgroundJobs;

/// <summary>
/// 주기적으로 실행되는 백그라운드 작업의 기반 클래스 (정산, 만료 데이터 정리, 동기화 등).
/// 실행마다 새 DI 스코프를 만들어 DbContext 등 스코프 서비스를 안전하게 사용할 수 있다.
/// <code>services.AddHostedService&lt;ExpiredTokenCleanupJob&gt;();</code>
/// </summary>
public abstract class RecurringBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;

    protected RecurringBackgroundService(IServiceScopeFactory scopeFactory, ILogger logger)
    {
        _scopeFactory = scopeFactory;
        Logger = logger;
    }

    protected ILogger Logger { get; }

    /// <summary>실행 간격.</summary>
    protected abstract TimeSpan Interval { get; }

    /// <summary>시작 직후 한 번 실행할지 여부.</summary>
    protected virtual bool RunOnStart => true;

    protected abstract Task ExecuteOnceAsync(IServiceProvider services, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (RunOnStart) await RunSafeAsync(stoppingToken).ConfigureAwait(false);

        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            await RunSafeAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunSafeAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await ExecuteOnceAsync(scope.ServiceProvider, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // 한 번의 실패로 작업 전체가 중단되지 않도록 기록만 하고 다음 주기를 기다린다.
            Logger.LogError(ex, "{Job} 실행 중 오류가 발생했습니다.", GetType().Name);
        }
    }
}
