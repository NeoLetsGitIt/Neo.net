namespace Neo.Dba.Web.Dba;

/// <summary>
/// 서버에 예약 작업이 없는 DB 의 상태를 이 화면이 켜져 있는 동안 주기적으로 점검한다 (<see cref="DbaServer.CollectMinutes"/>).
/// 마지막 점검이 간격 안에 있으면 건너뛰므로 화면을 여러 개 띄우거나 직접 점검해도 겹치지 않는다.
/// </summary>
public sealed class HealthCollector(DbaServers servers, HealthReader health, ILogger<HealthCollector> logger) : BackgroundService
{
    public static int Minutes(DbaServer server) => server.CollectMinutes ?? DbaDialect.Of(server).DefaultCollectMinutes;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do await CollectDueAsync(stoppingToken).ConfigureAwait(false);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            // 서버 종료
        }
    }

    /// <summary>점검할 때가 된 서버를 점검한다.</summary>
    internal Task CollectDueAsync(CancellationToken cancellationToken) => Task.WhenAll(servers.All.Where(s => Minutes(s) > 0).Select(async server =>
    {
        try
        {
            var last = await health.ReadAsync(server, cancellationToken).ConfigureAwait(false);
            if (last.Error is null && last.MinutesAgo < Minutes(server)) return;
            if ((last.Error ?? await health.CollectAsync(server, cancellationToken).ConfigureAwait(false)) is { } error)
                logger.LogWarning("상태 점검 실패: {Server} {Error}", server.Name, error);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(e, "상태 점검 실패: {Server}", server.Name);   // 서버 하나의 문제로 화면 전체가 멈추지 않게 한다
        }
    }));
}
