namespace Neo.Utilities.Threading;

/// <summary>지수 백오프(+지터) 재시도. 외부 연동/일시적 오류 처리에 사용한다.</summary>
public static class RetryHelper
{
    public static async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        int maxRetries = 3,
        TimeSpan? baseDelay = null,
        Func<Exception, bool>? shouldRetry = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRetries);
        var delay = baseDelay ?? TimeSpan.FromMilliseconds(200);

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await action(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < maxRetries
                                       && ex is not OperationCanceledException
                                       && (shouldRetry?.Invoke(ex) ?? true))
            {
                await Task.Delay(GetDelay(delay, attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    public static Task ExecuteAsync(
        Func<CancellationToken, Task> action,
        int maxRetries = 3,
        TimeSpan? baseDelay = null,
        Func<Exception, bool>? shouldRetry = null,
        CancellationToken cancellationToken = default)
        => ExecuteAsync(async ct =>
        {
            await action(ct).ConfigureAwait(false);
            return true;
        }, maxRetries, baseDelay, shouldRetry, cancellationToken);

    /// <summary>attempt 번째(0부터) 재시도 대기 시간: base * 2^attempt + 0~20% 지터.</summary>
    public static TimeSpan GetDelay(TimeSpan baseDelay, int attempt)
    {
        var exponential = baseDelay.TotalMilliseconds * Math.Pow(2, attempt);
        var jitter = exponential * 0.2 * Random.Shared.NextDouble();
        return TimeSpan.FromMilliseconds(Math.Min(exponential + jitter, TimeSpan.FromSeconds(30).TotalMilliseconds));
    }
}
