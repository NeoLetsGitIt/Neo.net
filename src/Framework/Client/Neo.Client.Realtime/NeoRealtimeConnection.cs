using System.Net;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Http.Connections.Client;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace Neo.Client.Realtime;

/// <summary>연결 상태.</summary>
public enum RealtimeState
{
    Disconnected = 0,
    Connecting = 1,
    Connected = 2,

    /// <summary>끊겨서 다시 연결하는 중 (자동 재연결).</summary>
    Reconnecting = 3,
}

/// <summary>서버가 보내는 프레임워크 메시지 (서버 Neo.Realtime.NeoRealtimeMethods 와 같은 값).</summary>
public static class NeoRealtimeMethods
{
    /// <summary>같은 계정이 다른 곳에서 접속해 이 연결이 끊긴다 (서버 정책 KickPrevious). 자동 재연결하지 않는다.</summary>
    public const string Kicked = "neo.kicked";

    /// <summary>사용자가 접속했거나 나갔다 (사람 단위 — 서버 Neo:Realtime:PresenceEvents 를 켰을 때). 인자: <see cref="PresenceChangedMessage"/>.</summary>
    public const string PresenceChanged = "neo.presence";
}

/// <summary>neo.presence 메시지: Online 이 true 면 처음 접속, false 면 마지막 연결이 끊겼다.</summary>
public sealed class PresenceChangedMessage
{
    public string UserId { get; set; } = string.Empty;

    public bool Online { get; set; }
}

/// <summary>neo.kicked 메시지.</summary>
public sealed class KickedMessage
{
    /// <summary>"duplicate" — 다른 연결이 들어왔다.</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>실시간 연결 설정.</summary>
public sealed class NeoRealtimeOptions
{
    /// <summary>재연결 대기 시간 (차례로 시도 후 포기 → Disconnected). 기본 0·2·5·10·30초.</summary>
    public TimeSpan[] ReconnectDelays { get; set; } =
    {
        TimeSpan.Zero, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30),
    };

    /// <summary>쓸 전송 방식 (기본: WebSocket → SSE → 롱 폴링 자동). WebGL 등 제한된 환경에서 좁힌다.</summary>
    public HttpTransportType Transports { get; set; } = HttpTransportType.WebSockets | HttpTransportType.ServerSentEvents | HttpTransportType.LongPolling;

    /// <summary>
    /// 협상(negotiate)을 건너뛰고 바로 WebSocket 으로 붙는다 (Transports 가 WebSockets 하나일 때만). 서버가 여러 대인데 고정 세션이 없으면 켠다.
    /// </summary>
    public bool SkipNegotiation { get; set; }

    /// <summary>HTTP 연결 세부 설정 (테스트의 HttpMessageHandlerFactory · WebSocketFactory, 프록시 등).</summary>
    public Action<HttpConnectionOptions>? ConfigureHttpConnection { get; set; }

    /// <summary>허브 연결 빌더 세부 설정 (로깅 등).</summary>
    public Action<IHubConnectionBuilder>? ConfigureBuilder { get; set; }
}

/// <summary>
/// 서버 Neo.Realtime 허브에 붙는 연결 (SignalR). 세션의 액세스 토큰을 자동으로 쓰고(만료 전 갱신 포함 — 재연결 때 새 토큰),
/// 끊기면 자동으로 다시 붙는다. 서버 메시지 콜백·상태 이벤트는 모두 <see cref="NeoClient.Dispatcher"/>(메인 스레드)로 온다.
/// </summary>
/// <example>
/// var hub = new NeoRealtimeConnection(neo, "/hubs/heroes");
/// hub.On&lt;HeroRegistered&gt;("heroes.registered", m =&gt; ShowToast(m.HeroName));
/// hub.Kicked += reason =&gt; ShowLoggedInElsewhere();
/// var started = await hub.StartAsync();
/// </example>
public sealed class NeoRealtimeConnection : INeoRealtimeConnection
{
    private readonly NeoClient _client;
    private readonly HubConnection _connection;
    private readonly object _stateGate = new();
    private RealtimeState _state;
    private volatile bool _kicked;

    public NeoRealtimeConnection(NeoClient client, string hubPath, NeoRealtimeOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        options ??= new NeoRealtimeOptions();
        var url = new Uri(client.BaseUrl, (hubPath ?? throw new ArgumentNullException(nameof(hubPath))).TrimStart('/'));

        var builder = new HubConnectionBuilder()
            .WithUrl(url, http =>
            {
                http.Transports = options.Transports;
                http.SkipNegotiation = options.SkipNegotiation;
                http.AccessTokenProvider = () => client.Auth.GetAccessTokenAsync();
                if (!string.IsNullOrWhiteSpace(client.Language)) http.Headers["Accept-Language"] = client.Language!;
                if (!string.IsNullOrWhiteSpace(client.Options.ClientVersion)) http.Headers[NeoClient.ClientVersionHeader] = client.Options.ClientVersion!;
                if (client.Options.HttpMessageHandler is { } handler) http.HttpMessageHandlerFactory = _ => new NonDisposingHandler(handler);
                options.ConfigureHttpConnection?.Invoke(http);
            })
            .AddJsonProtocol(json => json.PayloadSerializerOptions = PayloadJson(client.Json))
            .WithAutomaticReconnect(options.ReconnectDelays);
        options.ConfigureBuilder?.Invoke(builder);
        _connection = builder.Build();

        _connection.Reconnecting += _ =>
        {
            SetState(RealtimeState.Reconnecting);
            return Task.CompletedTask;
        };
        _connection.Reconnected += _ =>
        {
            SetState(RealtimeState.Connected);
            return Task.CompletedTask;
        };
        _connection.Closed += error =>
        {
            SetState(RealtimeState.Disconnected);
            var e = error;
            _client.Dispatcher.Post(() => Closed?.Invoke(e));
            return Task.CompletedTask;
        };

        _connection.On<KickedMessage>(NeoRealtimeMethods.Kicked, OnKicked);
        _connection.On<PresenceChangedMessage>(NeoRealtimeMethods.PresenceChanged, message =>
        {
            if (message is not null) _client.Dispatcher.Post(() => PresenceChanged?.Invoke(message));
        });
    }

    public RealtimeState State
    {
        get
        {
            lock (_stateGate) return _state;
        }
    }

    /// <summary>서버가 정한 연결 ID (연결 중일 때).</summary>
    public string? ConnectionId => _connection.ConnectionId;

    /// <summary>상태가 바뀌었다 (메인 스레드).</summary>
    public event Action<RealtimeState>? StateChanged;

    /// <summary>연결이 완전히 끊겼다 — 재연결 포기 · 중지 · 강제 종료 (메인 스레드). 인자는 원인 예외(정상 종료면 null).</summary>
    public event Action<Exception?>? Closed;

    /// <summary>같은 계정의 다른 접속 때문에 끊겼다 (메인 스레드). 인자는 이유 ("duplicate"). 자동 재연결하지 않는다.</summary>
    public event Action<string>? Kicked;

    /// <summary>다른 사용자가 접속했거나 나갔다 (메인 스레드 — 서버 Neo:Realtime:PresenceEvents 를 켰을 때).</summary>
    public event Action<PresenceChangedMessage>? PresenceChanged;

    /// <summary>
    /// 연결한다. 로그인하지 않았거나 토큰이 거부되면 401 ApiError, 서버에 닿지 못하면 network_error.
    /// 연결된 뒤 끊기면 자동 재연결이 맡는다.
    /// </summary>
    public async Task<ApiResult> StartAsync(CancellationToken cancellationToken = default)
    {
        if (await _client.Auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false) is null)
            return ApiResult.Failure(new ApiError(ApiErrorCodes.NotSignedIn, NotSignedInText(), 401));

        _kicked = false;
        SetState(RealtimeState.Connecting);
        try
        {
            await _connection.StartAsync(cancellationToken).ConfigureAwait(false);
            SetState(RealtimeState.Connected);
            return ApiResult.Success(200);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            SetState(RealtimeState.Disconnected);
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or WebException or System.Net.WebSockets.WebSocketException or TimeoutException)
        {
            SetState(RealtimeState.Disconnected);
            return ApiResult.Failure(ToError(ex));
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _connection.StopAsync(cancellationToken).ConfigureAwait(false);
        SetState(RealtimeState.Disconnected);
    }

    /// <summary>서버 메시지 구독 (인자 1개). 콜백은 메인 스레드로 온다. Dispose 하면 구독을 끊는다.</summary>
    public IDisposable On<T>(string method, Action<T> handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        return _connection.On<T>(method, value => _client.Dispatcher.Post(() => handler(value)));
    }

    /// <summary>서버 메시지 구독 (인자 없음).</summary>
    public IDisposable On(string method, Action handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        return _connection.On(method, () => _client.Dispatcher.Post(handler));
    }

    /// <summary>허브 메서드 호출 (응답 기다림). 서버 예외는 HubException.</summary>
    public Task<T> InvokeAsync<T>(string method, params object?[] args)
        => _connection.InvokeCoreAsync<T>(method, args);

    public Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken)
        => _connection.InvokeCoreAsync<T>(method, args, cancellationToken);

    /// <summary>허브 메서드 호출 (응답 없음 — 보내고 끝).</summary>
    public Task SendAsync(string method, params object?[] args)
        => _connection.SendCoreAsync(method, args);

    public async ValueTask DisposeAsync()
    {
        await _connection.DisposeAsync().ConfigureAwait(false);
        SetState(RealtimeState.Disconnected);
    }

    private void OnKicked(KickedMessage message)
    {
        _kicked = true;
        var reason = string.IsNullOrEmpty(message?.Reason) ? "duplicate" : message!.Reason;
        // 콜백 안에서 StopAsync 를 기다리면 수신 루프가 막히므로 따로 멈춘다. 멈추면 자동 재연결도 하지 않는다
        _ = Task.Run(async () =>
        {
            try
            {
                await _connection.StopAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 이미 끊겼다
            }

            _client.Dispatcher.Post(() => Kicked?.Invoke(reason));
        });
    }

    /// <summary>중복 접속으로 끊겼는지 (다시 StartAsync 하면 지운다).</summary>
    public bool WasKicked => _kicked;

    /// <summary>허브 페이로드 옵션: 프레임워크 실시간 메시지 컨텍스트 → 클라이언트 옵션(사용자 컨텍스트 → 프레임워크 → 허용하면 리플렉션).</summary>
    internal static System.Text.Json.JsonSerializerOptions PayloadJson(System.Text.Json.JsonSerializerOptions clientJson)
    {
        var json = new System.Text.Json.JsonSerializerOptions(clientJson);
        json.TypeInfoResolver = System.Text.Json.Serialization.Metadata.JsonTypeInfoResolver.Combine(NeoRealtimeJsonContext.Default, clientJson.TypeInfoResolver);
        return json;
    }

    private void SetState(RealtimeState state)
    {
        lock (_stateGate)
        {
            if (_state == state) return;
            _state = state;
        }

        _client.Dispatcher.Post(() => StateChanged?.Invoke(state));
    }

    private ApiError ToError(Exception ex)
    {
        // netstandard 판 SignalR 클라이언트는 상태 코드를 메시지로만 알려 준다 ("... 401 (Unauthorized)")
        var message = ex.Message ?? string.Empty;
        if (message.Contains("401")) return new ApiError("unauthorized", NotSignedInText(), 401);
        if (message.Contains("403")) return new ApiError("forbidden", message, 403);
        if (message.Contains("404")) return new ApiError("not_found", message, 404);
        return new ApiError(ApiErrorCodes.NetworkError, message, 0);
    }

    private string NotSignedInText()
        => _client.Language is { } l && !l.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "Please sign in." : "로그인이 필요합니다.";

    /// <summary>NeoClientOptions 의 처리기는 앱이 소유한다 — SignalR 이 연결을 정리하며 해제하지 않게 감싼다.</summary>
    private sealed class NonDisposingHandler : DelegatingHandler
    {
        public NonDisposingHandler(HttpMessageHandler inner) : base(inner)
        {
        }

        protected override void Dispose(bool disposing)
        {
            // 안쪽 처리기는 해제하지 않는다
        }
    }
}
