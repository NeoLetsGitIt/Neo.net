using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Network.Http;

/// <summary>
/// 외부/내부 HTTP API 호출용 타입 지정 클라이언트의 기반 클래스.
/// 응답을 Result&lt;T&gt; 로 변환하며, 오류 응답(ProblemDetails)을 Error 로 매핑한다.
/// <code>
/// public sealed class OrderApiClient(HttpClient http, ILogger&lt;OrderApiClient&gt; logger) : ApiClientBase(http, logger)
/// {
///     public Task&lt;Result&lt;OrderDto&gt;&gt; GetAsync(Guid id, CancellationToken ct) =&gt; GetAsync&lt;OrderDto&gt;($"api/orders/{id}", ct);
/// }
/// services.AddNeoApiClient&lt;OrderApiClient&gt;(o =&gt; o.BaseAddress = "https://orders.example.com/");
/// </code>
/// </summary>
public abstract class ApiClientBase
{
    protected static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected ApiClientBase(HttpClient http, ILogger logger)
    {
        Http = http;
        Logger = logger;
    }

    protected HttpClient Http { get; }

    protected ILogger Logger { get; }

    protected Task<Result<T>> GetAsync<T>(string uri, CancellationToken cancellationToken = default)
        => SendAsync<T>(new HttpRequestMessage(HttpMethod.Get, uri), cancellationToken);

    protected Task<Result<T>> PostAsync<TBody, T>(string uri, TBody body, CancellationToken cancellationToken = default)
        => SendAsync<T>(new HttpRequestMessage(HttpMethod.Post, uri) { Content = JsonContent.Create(body, options: JsonOptions) }, cancellationToken);

    protected Task<Result<T>> PutAsync<TBody, T>(string uri, TBody body, CancellationToken cancellationToken = default)
        => SendAsync<T>(new HttpRequestMessage(HttpMethod.Put, uri) { Content = JsonContent.Create(body, options: JsonOptions) }, cancellationToken);

    protected async Task<Result> DeleteAsync(string uri, CancellationToken cancellationToken = default)
    {
        var result = await SendAsync<object?>(new HttpRequestMessage(HttpMethod.Delete, uri), cancellationToken).ConfigureAwait(false);
        return result.IsSuccess ? Result.Success() : Result.Failure(result.Error);
    }

    protected virtual async Task<Result<T>> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            using (request)
            using (var response = await Http.SendAsync(request, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                    return Result.Failure<T>(await ToErrorAsync(response, cancellationToken).ConfigureAwait(false));

                if (response.StatusCode == HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
                    return Result.Success<T>(default!);

                var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken).ConfigureAwait(false);
                return Result.Success(value!);
            }
        }
        catch (HttpRequestException ex)
        {
            Logger.LogWarning(ex, "HTTP 요청 실패: {Method} {Uri}", request.Method, request.RequestUri);
            return Result.Failure<T>(Error.Failure("network.unavailable", NeoText.Get("neo.network.unavailable")));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning("HTTP 요청 시간 초과: {Method} {Uri}", request.Method, request.RequestUri);
            return Result.Failure<T>(Error.Failure("network.timeout", NeoText.Get("neo.network.timeout")));
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "응답 형식 오류: {Method} {Uri}", request.Method, request.RequestUri);
            return Result.Failure<T>(Error.Failure("network.invalid_response", NeoText.Get("neo.network.invalid_response")));
        }
    }

    /// <summary>RFC 7807 ProblemDetails 응답을 Error 로 변환한다.</summary>
    protected virtual async Task<Error> ToErrorAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var type = response.StatusCode switch
        {
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => ErrorType.Validation,
            HttpStatusCode.NotFound => ErrorType.NotFound,
            HttpStatusCode.Conflict => ErrorType.Conflict,
            HttpStatusCode.Unauthorized => ErrorType.Unauthorized,
            HttpStatusCode.Forbidden => ErrorType.Forbidden,
            HttpStatusCode.PreconditionFailed => ErrorType.PreconditionFailed,
            _ => ErrorType.Failure,
        };

        string? title = null, detail = null, code = null;
        Dictionary<string, string[]>? errors = null;
        try
        {
            var problem = await response.Content.ReadFromJsonAsync<ProblemPayload>(JsonOptions, cancellationToken).ConfigureAwait(false);
            title = problem?.Title;
            detail = problem?.Detail;
            code = problem?.Code;
            errors = problem?.Errors;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            // ProblemDetails 형식이 아니면 상태 코드만 사용한다.
        }

        var message = detail ?? title ?? NeoText.Get("neo.network.failed", (int)response.StatusCode);
        if (type == ErrorType.Validation && errors is { Count: > 0 })
            return Error.Validation(message, errors);

        return new Error(code ?? $"http.{(int)response.StatusCode}", message, type);
    }

    private sealed class ProblemPayload
    {
        public string? Title { get; set; }
        public string? Detail { get; set; }
        public string? Code { get; set; }
        public Dictionary<string, string[]>? Errors { get; set; }
    }
}
