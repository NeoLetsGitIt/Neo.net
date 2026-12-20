using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Neo.Client;

/// <summary>
/// Neo.net 서버의 클라이언트 (Unity · Godot · 콘솔). 한 서버에 하나를 만들어 앱 전체가 함께 쓴다.
/// <list type="bullet">
/// <item>호출 결과는 예외 대신 <see cref="ApiResult"/> — 서버 ProblemDetails·네트워크 오류·시간 초과가 모두 <see cref="ApiError"/> 로 온다 (취소만 OperationCanceledException)</item>
/// <item>로그인하면(<see cref="Auth"/>) 요청에 Bearer 토큰이 붙고, 만료가 가까우면 미리, 401 이면 한 번 리프레시 후 다시 보낸다 (동시 요청도 갱신은 한 번)</item>
/// <item>Accept-Language(<see cref="Language"/>) · X-Neo-Client-Version · If-Match · Idempotency-Key 헤더</item>
/// </list>
/// </summary>
/// <example>
/// var neo = new NeoClient(new NeoClientOptions { BaseUrl = new Uri("https://api.example.com/"), Language = "ko" });
/// var login = await neo.Auth.LoginAsync(email, password);
/// var heroes = await neo.GetAsync&lt;HeroPage&gt;("api/heroes?page=1");
/// if (heroes.IsFailure) ShowError(heroes.Error!.Message);
/// </example>
public sealed class NeoClient : IDisposable
{
    public const string ClientVersionHeader = "X-Neo-Client-Version";
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    private readonly HttpClient _http;

    public NeoClient(NeoClientOptions options)
    {
        Options = options ?? throw new ArgumentNullException(nameof(options));
        if (options.BaseUrl is null || !options.BaseUrl.IsAbsoluteUri)
            throw new ArgumentException("NeoClientOptions.BaseUrl 에 서버의 절대 주소를 지정하세요 (예: https://api.example.com/).", nameof(options));

        // 상대 경로가 기준 주소의 마지막 조각을 지우지 않게 '/' 로 끝낸다
        var baseUrl = options.BaseUrl.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? options.BaseUrl : new Uri(options.BaseUrl.AbsoluteUri + "/");
        _http = options.HttpMessageHandler is null
            ? new HttpClient()
            : new HttpClient(options.HttpMessageHandler, disposeHandler: false);
        _http.BaseAddress = baseUrl;
        _http.Timeout = System.Threading.Timeout.InfiniteTimeSpan; // 요청마다 Options.Timeout 으로 직접 잰다 (취소와 시간 초과를 구분)

        Json = NeoJson.Create(options);
        Dispatcher = options.Dispatcher ?? ImmediateDispatcher.Instance;
        Auth = new NeoAuthSession(this, options.TokenStore ?? new MemoryTokenStore(), options.DeviceCredentialStore ?? new MemoryDeviceCredentialStore());
        Economy = new NeoEconomy(this);
        Presence = new NeoPresence(this);
    }

    public NeoClientOptions Options { get; }

    /// <summary>회원 세션: 로그인 · 가입 · 내 정보 · 로그아웃 · 토큰 갱신.</summary>
    public NeoAuthSession Auth { get; }

    /// <summary>재화 · 아이템 (서버 MapNeoEconomyEndpoints): 내 지갑 · 원장 기록.</summary>
    public NeoEconomy Economy { get; }

    /// <summary>접속자 목록 · 수 (서버 MapNeoPresenceEndpoints).</summary>
    public NeoPresence Presence { get; }

    public IMainThreadDispatcher Dispatcher { get; }

    /// <summary>서버 주소 ('/' 로 끝남).</summary>
    public Uri BaseUrl => _http.BaseAddress!;

    /// <summary>서버가 이 클라이언트 버전을 더 받지 않는다 (426). 업데이트 안내 화면을 띄운다 — Dispatcher 스레드에서, 응답마다 한 번.</summary>
    public event Action<ApiError>? UpdateRequired;

    /// <summary>계정이 제재 중이다 (403 account.sanctioned — 로그인 · 갱신 · API 어디서든). Dispatcher 스레드에서.</summary>
    public event Action<ApiError>? Sanctioned;

    /// <summary>요청 언어 (Accept-Language). 바꾸면 다음 요청부터 적용된다.</summary>
    public string? Language
    {
        get => Options.Language;
        set => Options.Language = value;
    }

    /// <summary>직렬화 옵션 (사용자 리졸버 + 프레임워크 컨텍스트).</summary>
    public JsonSerializerOptions Json { get; }

    // ───────────────────────────── 호출

    public Task<ApiResult<T>> GetAsync<T>(string path, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync<T>(HttpMethod.Get, path, null, null, options, cancellationToken);

    public Task<ApiResult<T>> GetAsync<T>(string path, JsonTypeInfo<T> responseType, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Get, path, null, null, options, cancellationToken, responseType);

    public Task<ApiResult<TResponse>> PostAsync<TRequest, TResponse>(string path, TRequest body, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync<TResponse>(HttpMethod.Post, path, body, typeof(TRequest), options, cancellationToken);

    public Task<ApiResult> PostAsync<TRequest>(string path, TRequest body, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Post, path, body, typeof(TRequest), options, cancellationToken);

    public Task<ApiResult<TResponse>> PutAsync<TRequest, TResponse>(string path, TRequest body, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync<TResponse>(HttpMethod.Put, path, body, typeof(TRequest), options, cancellationToken);

    public Task<ApiResult> PutAsync<TRequest>(string path, TRequest body, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Put, path, body, typeof(TRequest), options, cancellationToken);

    public Task<ApiResult> DeleteAsync(string path, RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync(HttpMethod.Delete, path, null, null, options, cancellationToken);

    /// <summary>본문이 있는 응답. responseType 을 주면 그 소스 생성 정보로(IL2CPP 안전), 없으면 <see cref="Json"/> 으로 읽는다.</summary>
    public Task<ApiResult<T>> SendAsync<T>(
        HttpMethod method, string path, object? body, Type? bodyType, RequestOptions? options, CancellationToken cancellationToken, JsonTypeInfo<T>? responseType = null)
        => SendAsync(method, path, body, bodyType, options, cancellationToken, responseType, null);

    private async Task<ApiResult<T>> SendAsync<T>(
        HttpMethod method, string path, object? body, Type? bodyType, RequestOptions? options, CancellationToken cancellationToken, JsonTypeInfo<T>? responseType, byte[]? serialized)
    {
        var (response, error) = await ExecuteAsync(method, path, serialized ?? Serialize(body, bodyType), options, cancellationToken).ConfigureAwait(false);
        if (response is null) return ApiResult<T>.Failure(error!);

        using (response)
        {
            if (!response.IsSuccessStatusCode) return ApiResult<T>.Failure(await ReadErrorAsync(response).ConfigureAwait(false));

            var status = (int)response.StatusCode;
            var etag = ETagOf(response);
            var bytes = response.Content is null ? Array.Empty<byte>() : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length == 0) return ApiResult<T>.Success(default!, status, etag);

            try
            {
                var value = responseType is not null
                    ? JsonSerializer.Deserialize(bytes, responseType)
                    : (T?)JsonSerializer.Deserialize(bytes, Json.GetTypeInfo(typeof(T)));
                return ApiResult<T>.Success(value!, status, etag);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
            {
                return ApiResult<T>.Failure(new ApiError(ApiErrorCodes.InvalidResponse, ClientText.InvalidResponse(Language) + " " + ex.Message, status));
            }
        }
    }

    /// <summary>
    /// 요청 · 응답 모두 소스 생성 정보로 직렬화한다 (리플렉션 없음 — IL2CPP · NativeAOT 안전). 생성 C# 클라이언트가 쓴다.
    /// </summary>
    public Task<ApiResult<TResponse>> SendAsync<TRequest, TResponse>(
        HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TResponse> responseType,
        RequestOptions? options = null, CancellationToken cancellationToken = default)
        => SendAsync(method, path, body, requestType.Type, options, cancellationToken, responseType, JsonSerializer.SerializeToUtf8Bytes(body, requestType));

    /// <summary>요청 본문만 소스 생성 정보로 보내고 응답 본문은 읽지 않는다 (204 등 — 생성 C# 클라이언트의 출력 없는 액션).</summary>
    public async Task<ApiResult> SendAsync<TRequest>(
        HttpMethod method, string path, TRequest body, JsonTypeInfo<TRequest> requestType,
        RequestOptions? options = null, CancellationToken cancellationToken = default)
    {
        var (response, error) = await ExecuteAsync(method, path, JsonSerializer.SerializeToUtf8Bytes(body, requestType), options, cancellationToken).ConfigureAwait(false);
        if (response is null) return ApiResult.Failure(error!);

        using (response)
        {
            return response.IsSuccessStatusCode
                ? ApiResult.Success((int)response.StatusCode, ETagOf(response))
                : ApiResult.Failure(await ReadErrorAsync(response).ConfigureAwait(false));
        }
    }

        /// <summary>본문 없는 응답 (204 등).</summary>
    public async Task<ApiResult> SendAsync(HttpMethod method, string path, object? body, Type? bodyType, RequestOptions? options, CancellationToken cancellationToken)
    {
        var (response, error) = await ExecuteAsync(method, path, Serialize(body, bodyType), options, cancellationToken).ConfigureAwait(false);
        if (response is null) return ApiResult.Failure(error!);

        using (response)
        {
            return response.IsSuccessStatusCode
                ? ApiResult.Success((int)response.StatusCode, ETagOf(response))
                : ApiResult.Failure(await ReadErrorAsync(response).ConfigureAwait(false));
        }
    }

    // ───────────────────────────── 내부

    /// <summary>
    /// 토큰을 붙여 보내고, 401 이면 (토큰을 붙였을 때만) 리프레시 후 한 번 더 보낸다.
    /// 응답이 없으면 (null, 오류). 본문은 다시 보낼 수 있게 바이트로 받는다.
    /// </summary>
    internal async Task<(HttpResponseMessage? Response, ApiError? Error)> ExecuteAsync(
        HttpMethod method, string path, byte[]? body, RequestOptions? options, CancellationToken cancellationToken)
    {
        var token = options?.Anonymous == true ? null : await Auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
        var (response, error) = await SendOnceAsync(method, path, body, options, token, cancellationToken).ConfigureAwait(false);

        if (response is { StatusCode: HttpStatusCode.Unauthorized } && token is not null)
        {
            var renewed = await Auth.RenewAfterUnauthorizedAsync(token).ConfigureAwait(false);
            if (renewed is not null)
            {
                response.Dispose();
                token = renewed;
                (response, error) = await SendOnceAsync(method, path, body, options, renewed, cancellationToken).ConfigureAwait(false);
            }
        }

        // 429: Retry-After 만큼 기다렸다 다시 (켰을 때만)
        for (var attempt = 0; attempt < Options.RateLimitRetries && response is { StatusCode: (HttpStatusCode)429 }; attempt++)
        {
            var delay = RetryAfterOf(response) ?? TimeSpan.FromSeconds(1);
            if (delay > Options.MaxRateLimitDelay) break;
            response.Dispose();
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            (response, error) = await SendOnceAsync(method, path, body, options, token, cancellationToken).ConfigureAwait(false);
        }

        return (response, error);
    }

    private async Task<(HttpResponseMessage? Response, ApiError? Error)> SendOnceAsync(
        HttpMethod method, string path, byte[]? body, RequestOptions? options, string? accessToken, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path.TrimStart('/'));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrWhiteSpace(Language)) request.Headers.TryAddWithoutValidation("Accept-Language", Language);
        if (!string.IsNullOrWhiteSpace(Options.ClientVersion)) request.Headers.TryAddWithoutValidation(ClientVersionHeader, Options.ClientVersion);
        if (accessToken is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (options?.IfMatch is { } ifMatch) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        if (options?.IdempotencyKey is { } key) request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, key);
        if (options?.Headers is { } headers)
        {
            foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Options.Timeout);
        try
        {
            var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
            return (response, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, new ApiError(ApiErrorCodes.Timeout, ClientText.Timeout(Language), 0));
        }
        catch (HttpRequestException ex)
        {
            return (null, new ApiError(ApiErrorCodes.NetworkError, ClientText.NetworkError(Language), 0, traceId: ex.Message));
        }
    }

    private byte[]? Serialize(object? body, Type? bodyType)
        => body is null ? null : JsonSerializer.SerializeToUtf8Bytes(body, Json.GetTypeInfo(bodyType ?? body.GetType()));

    /// <summary>실패 응답 → ApiError. ProblemDetails 가 아니면 상태 코드로 만든다.</summary>
    internal async Task<ApiError> ReadErrorAsync(HttpResponseMessage response)
    {
        var status = (int)response.StatusCode;
        ProblemBody? problem = null;
        try
        {
            var bytes = response.Content is null ? Array.Empty<byte>() : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            if (bytes.Length > 0 && bytes[0] == (byte)'{')
                problem = JsonSerializer.Deserialize(bytes, NeoClientInternalJsonContext.Default.ProblemBody);
        }
        catch (JsonException)
        {
            // 본문이 ProblemDetails 가 아니다 (프록시 오류 페이지 등)
        }

        var code = problem?.Code ?? status switch
        {
            401 => "unauthorized",
            403 => "forbidden",
            404 => "not_found",
            409 => "conflict",
            412 => "version_mismatch",
            _ => "http_" + status,
        };
        var message = problem?.Detail ?? problem?.Title ?? ClientText.Failure(Language, status);
        var error = new ApiError(code, message, status, problem?.Errors, problem?.TraceId)
        {
            RetryAfter = RetryAfterOf(response) ?? (problem?.RetryAfterSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null),
            MinimumVersion = problem?.MinimumVersion,
            UpdateUrl = problem?.UpdateUrl,
            SanctionReason = problem?.SanctionReason,
            SanctionEndsAtUtc = problem?.SanctionEndsAtUtc,
            Shortfall = problem is { AssetKind: { } kind, AssetCode: { } assetCode, Required: { } required, Available: { } available }
                ? new BalanceShortfall(kind, assetCode, required, available)
                : null,
            Extensions = problem?.Extra is { Count: > 0 } extra ? extra : new Dictionary<string, JsonElement>(),
        };

        if (error.IsUpdateRequired) Dispatcher.Post(() => UpdateRequired?.Invoke(error));
        if (error.IsSanctioned) Dispatcher.Post(() => Sanctioned?.Invoke(error));
        return error;
    }

    /// <summary>Retry-After 헤더 (초 또는 HTTP 날짜).</summary>
    private TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        if (header?.Date is { } date)
        {
            var wait = date.UtcDateTime - Options.UtcNow();
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        return null;
    }

    private static string? ETagOf(HttpResponseMessage response) => response.Headers.ETag?.ToString();

    public void Dispose() => _http.Dispose();

}
