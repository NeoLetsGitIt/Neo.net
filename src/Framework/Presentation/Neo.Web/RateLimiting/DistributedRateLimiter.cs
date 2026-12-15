using System.Diagnostics;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.RateLimiting;

namespace Neo.Web.RateLimiting;

/// <summary>
/// 파티션 키 하나의 한도를 <see cref="IDistributedRateLimitStore"/>(Redis)에서 세는 RateLimiter. 상태는 저장소에만 있다 — 이 객체는 버려도 된다.
/// 동기 <see cref="AttemptAcquireCore"/> 는 저장소에 묻지 않고 "아직 모름"(실패 임대)을 돌려준다: RateLimiter 미들웨어는 그때
/// <see cref="AcquireAsyncCore"/> 로 다시 묻는다 (요청 스레드를 막지 않으려고).
/// </summary>
internal sealed partial class DistributedRateLimiter : RateLimiter
{
    private static readonly RateLimitLease Pending = new Lease(false, null);
    private static readonly RateLimitLease Granted = new Lease(true, null);
    private static long lastFailureLog;

    private readonly IDistributedRateLimitStore _store;
    private readonly string _key;
    private readonly DistributedRateLimitRule _rule;
    private readonly NeoRateLimitOptions _options;
    private readonly ILogger _logger;
    private long _lastUsed = Stopwatch.GetTimestamp();
    private int _inFlight;

    public DistributedRateLimiter(IDistributedRateLimitStore store, string key, DistributedRateLimitRule rule, NeoRateLimitOptions options, ILogger logger)
    {
        _store = store;
        _key = key;
        _rule = rule;
        _options = options;
        _logger = logger;
    }

    /// <summary>쓰는 중이 아니면 마지막으로 쓴 뒤 지난 시간 — PartitionedRateLimiter 가 오래 안 쓴 파티션을 치운다.</summary>
    public override TimeSpan? IdleDuration
        => Volatile.Read(ref _inFlight) > 0 ? null : Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastUsed));

    public override RateLimiterStatistics? GetStatistics() => null;

    protected override RateLimitLease AttemptAcquireCore(int permitCount) => permitCount == 0 ? Granted : Pending;

    protected override async ValueTask<RateLimitLease> AcquireAsyncCore(int permitCount, CancellationToken cancellationToken)
    {
        if (permitCount == 0) return Granted;
        Interlocked.Increment(ref _inFlight);
        try
        {
            var decision = await _store.AcquireAsync(_key, _rule, cancellationToken)
                .WaitAsync(_options.StoreTimeout, cancellationToken).ConfigureAwait(false);
            return decision.Allowed ? Granted : new Lease(false, decision.RetryAfter);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailure(ex);
            return _options.OnStoreFailure == NeoRateLimitFailureMode.Reject ? new Lease(false, TimeSpan.FromSeconds(1)) : Granted;
        }
        finally
        {
            Interlocked.Exchange(ref _lastUsed, Stopwatch.GetTimestamp());
            Interlocked.Decrement(ref _inFlight);
        }
    }

    // Redis 가 내려가면 모든 요청이 실패한다 — 경고는 10초에 한 번만
    private void LogFailure(Exception ex)
    {
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref lastFailureLog);
        if (last != 0 && Stopwatch.GetElapsedTime(last, now) < TimeSpan.FromSeconds(10)) return;
        if (Interlocked.CompareExchange(ref lastFailureLog, now, last) != last) return;
        LogStoreFailed(_logger, _options.OnStoreFailure, ex);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "요청 제한 저장소(Redis)를 쓸 수 없어 요청을 {Mode} 처리합니다 (10초에 한 번만 남김)")]
    private static partial void LogStoreFailed(ILogger logger, NeoRateLimitFailureMode mode, Exception exception);

    private sealed class Lease(bool acquired, TimeSpan? retryAfter) : RateLimitLease
    {
        public override bool IsAcquired => acquired;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            if (retryAfter is { } value && metadataName == MetadataName.RetryAfter.Name)
            {
                metadata = value;
                return true;
            }

            metadata = null;
            return false;
        }
    }
}
