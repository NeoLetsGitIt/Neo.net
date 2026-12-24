using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Neo.Utilities.Threading;

namespace Neo.Network.Http;

/// <summary>일시적 오류(네트워크, 408, 429, 5xx)에 대해 멱등 요청을 지수 백오프로 재시도한다.</summary>
public sealed class RetryHandler : DelegatingHandler
{
    private static readonly HashSet<HttpMethod> IdempotentMethods = new()
    {
        HttpMethod.Get, HttpMethod.Head, HttpMethod.Options, HttpMethod.Put, HttpMethod.Delete,
    };

    private readonly int _maxRetries;
    private readonly TimeSpan _baseDelay;

    public RetryHandler(int maxRetries = 3, TimeSpan? baseDelay = null)
    {
        _maxRetries = maxRetries;
        _baseDelay = baseDelay ?? TimeSpan.FromMilliseconds(300);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IdempotentMethods.Contains(request.Method) || _maxRetries == 0)
            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (!IsTransient(response.StatusCode) || attempt >= _maxRetries)
                    return response;
            }
            catch (HttpRequestException) when (attempt < _maxRetries)
            {
            }

            var delay = response?.Headers.RetryAfter?.Delta ?? RetryHelper.GetDelay(_baseDelay, attempt);
            response?.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;
}

/// <summary>요청 메서드/URL/상태/소요 시간을 기록한다.</summary>
public sealed class LoggingHandler : DelegatingHandler
{
    private readonly ILogger<LoggingHandler> _logger;

    public LoggingHandler(ILogger<LoggingHandler> logger)
    {
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("HTTP {Method} {Uri} → {Status} ({Elapsed:0}ms)",
            request.Method, request.RequestUri, (int)response.StatusCode, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return response;
    }
}

/// <summary>서비스 간 호출 추적을 위해 X-Correlation-ID 헤더를 전파한다.</summary>
public sealed class CorrelationIdHandler : DelegatingHandler
{
    public const string HeaderName = "X-Correlation-ID";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Headers.Contains(HeaderName))
        {
            var id = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
            request.Headers.TryAddWithoutValidation(HeaderName, id);
        }

        return base.SendAsync(request, cancellationToken);
    }
}

/// <summary>액세스 토큰 제공자. 앱에서는 로그인 세션, 서버에서는 클라이언트 자격 증명 등이 구현한다.</summary>
public interface ITokenProvider
{
    ValueTask<string?> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>서버가 401 로 거부한 토큰을 대신할 새 토큰. 갱신할 수 없으면 null (기본).</summary>
    ValueTask<string?> RenewAccessTokenAsync(string rejectedToken, CancellationToken cancellationToken = default) => ValueTask.FromResult<string?>(null);
}

/// <summary>Authorization: Bearer 헤더를 붙인다. 401 이면 토큰을 갱신해 한 번 다시 보낸다 (다시 읽을 수 없는 스트림 본문은 제외).</summary>
public sealed class BearerTokenHandler : DelegatingHandler
{
    private readonly ITokenProvider _tokenProvider;

    public BearerTokenHandler(ITokenProvider tokenProvider)
    {
        _tokenProvider = tokenProvider;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization is not null) return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        var token = await _tokenProvider.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(token)) return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Unauthorized || !CanResend(request.Content)) return response;

        var renewed = await _tokenProvider.RenewAccessTokenAsync(token, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(renewed)) return response;

        response.Dispose();
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", renewed);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static bool CanResend(HttpContent? content) => content is null or JsonContent or ByteArrayContent;
}
