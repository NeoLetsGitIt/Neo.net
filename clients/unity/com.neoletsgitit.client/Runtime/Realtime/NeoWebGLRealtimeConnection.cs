// 엔진 검증: Unity 6 (6000.0.64f1) WebGL 빌드에서 실제 서버로 확인했다 (Chrome — 연결 · 푸시 · kick · 토큰 요청).
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Neo.Client.Realtime;

namespace Neo.Client.Unity
{
    /// <summary>
    /// Unity WebGL 용 실시간 연결. WebGL 에는 스레드 · 소켓이 없어 SignalR .NET 클라이언트가 동작하지 않으므로
    /// 브라우저의 @microsoft/signalr 를 묶은 브리지(Plugins/WebGL/NeoRealtimeBridge.jspre + NeoRealtime.jslib)를 부른다.
    /// <see cref="NeoRealtimeConnection"/> 과 같은 <see cref="INeoRealtimeConnection"/> — 보통 <see cref="NeoRealtime.Create"/> 로 만든다.
    /// </summary>
    /// <remarks>
    /// 토큰은 이 C# 세션(<see cref="NeoClient.Auth"/>)이 준다 — 연결 · 재연결 때마다 브리지가 묻는다.
    /// 다른 점: 허브 메서드 오류는 HubException 이 아니라 <see cref="InvalidOperationException"/> (메시지는 서버 오류),
    /// <see cref="NeoRealtimeOptions.Transports"/> · ConfigureHttpConnection · ConfigureBuilder 는 쓰지 않는다 (브라우저가 정한다).
    /// </remarks>
    public sealed class NeoWebGLRealtimeConnection : INeoRealtimeConnection
    {
        private static readonly Dictionary<int, NeoWebGLRealtimeConnection> Connections = new Dictionary<int, NeoWebGLRealtimeConnection>();
        private static readonly Dictionary<int, TaskCompletionSource<Completion>> Pending = new Dictionary<int, TaskCompletionSource<Completion>>();
        private static int _nextRequest;
        private static bool _callbacksSet;

        private readonly NeoClient _client;
        private readonly int _handle;
        private readonly Dictionary<string, List<Action<JsonElement>>> _handlers = new Dictionary<string, List<Action<JsonElement>>>(StringComparer.Ordinal);
        private RealtimeState _state;
        private bool _kicked;
        private bool _disposed;

        public NeoWebGLRealtimeConnection(NeoClient client, string hubPath, NeoRealtimeOptions? options = null)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            if (hubPath is null) throw new ArgumentNullException(nameof(hubPath));
            options ??= new NeoRealtimeOptions();
            EnsureCallbacks();

            var url = new Uri(client.BaseUrl, hubPath.TrimStart('/'));
            _handle = Native.Create(url.AbsoluteUri, OptionsJson(client, options));
            Connections[_handle] = this;
            On<KickedMessage>(NeoRealtimeMethods.Kicked, OnKicked);
        }

        public RealtimeState State => _state;

        public string? ConnectionId
        {
            get
            {
                var id = _disposed ? string.Empty : Native.ConnectionId(_handle);
                return string.IsNullOrEmpty(id) ? null : id;
            }
        }

        public bool WasKicked => _kicked;

        public event Action<RealtimeState>? StateChanged;

        public event Action<Exception?>? Closed;

        public event Action<string>? Kicked;

        public async Task<ApiResult> StartAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();
            if (await _client.Auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(true) is null)
                return ApiResult.Failure(new ApiError(ApiErrorCodes.NotSignedIn, NotSignedInText(), 401));

            _kicked = false;
            var done = await Run(id => Native.Start(_handle, id), cancellationToken).ConfigureAwait(true);
            if (done.Status == 0) return ApiResult.Success(200);
            SetState(RealtimeState.Disconnected);
            return ApiResult.Failure(done.Status switch
            {
                401 => new ApiError("unauthorized", NotSignedInText(), 401),
                403 => new ApiError("forbidden", done.Error, 403),
                404 => new ApiError("not_found", done.Error, 404),
                _ => new ApiError(ApiErrorCodes.NetworkError, done.Error, 0),
            });
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) return;
            await Run(id => Native.Stop(_handle, id), cancellationToken).ConfigureAwait(true);
            SetState(RealtimeState.Disconnected);
        }

        public IDisposable On<T>(string method, Action<T> handler)
        {
            if (handler is null) throw new ArgumentNullException(nameof(handler));
            return Subscribe(method, args =>
            {
                // 문서가 사라지기 전에(동기로) 바꾼다
                var value = args.ValueKind == JsonValueKind.Array && args.GetArrayLength() > 0
                    ? args[0].Deserialize<T>(_client.Json)
                    : default;
                _client.Dispatcher.Post(() => handler(value!));
            });
        }

        public IDisposable On(string method, Action handler)
        {
            if (handler is null) throw new ArgumentNullException(nameof(handler));
            return Subscribe(method, _ => _client.Dispatcher.Post(handler));
        }

        public Task<T> InvokeAsync<T>(string method, params object?[] args)
            => InvokeAsync<T>(method, args, CancellationToken.None);

        public async Task<T> InvokeAsync<T>(string method, object?[] args, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            var json = JsonSerializer.Serialize(args ?? Array.Empty<object?>(), _client.Json);
            var done = await Run(id => Native.Invoke(_handle, id, method, json), cancellationToken).ConfigureAwait(true);
            if (done.Status != 0) throw new InvalidOperationException(done.Error);
            return string.IsNullOrEmpty(done.Result) ? default! : JsonSerializer.Deserialize<T>(done.Result, _client.Json)!;
        }

        public async Task SendAsync(string method, params object?[] args)
        {
            ThrowIfDisposed();
            var json = JsonSerializer.Serialize(args ?? Array.Empty<object?>(), _client.Json);
            var done = await Run(id => Native.Send(_handle, id, method, json), CancellationToken.None).ConfigureAwait(true);
            if (done.Status != 0) throw new InvalidOperationException(done.Error);
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed) return default;
            _disposed = true;
            Connections.Remove(_handle);
            Native.Dispose(_handle);
            SetState(RealtimeState.Disconnected);
            return default;
        }

        private IDisposable Subscribe(string method, Action<JsonElement> handler)
        {
            ThrowIfDisposed();
            if (!_handlers.TryGetValue(method, out var list))
            {
                list = new List<Action<JsonElement>>();
                _handlers[method] = list;
                Native.On(_handle, method);
            }

            list.Add(handler);
            return new Subscription(() =>
            {
                if (!list.Remove(handler) || list.Count > 0) return;
                _handlers.Remove(method);
                if (!_disposed) Native.Off(_handle, method);
            });
        }

        private void OnKicked(KickedMessage message)
        {
            _kicked = true;
            var reason = string.IsNullOrEmpty(message?.Reason) ? "duplicate" : message!.Reason;
            _ = KickedAsync(reason);
        }

        private async Task KickedAsync(string reason)
        {
            try
            {
                await StopAsync().ConfigureAwait(true);
            }
            catch (Exception)
            {
                // 이미 끊겼다
            }

            _client.Dispatcher.Post(() => Kicked?.Invoke(reason));
        }

        private void SetState(RealtimeState state)
        {
            if (_state == state) return;
            _state = state;
            _client.Dispatcher.Post(() => StateChanged?.Invoke(state));
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(NeoWebGLRealtimeConnection));
        }

        private string NotSignedInText()
            => _client.Language is { } l && !l.StartsWith("ko", StringComparison.OrdinalIgnoreCase) ? "Please sign in." : "로그인이 필요합니다.";

        private static async Task<Completion> Run(Action<int> call, CancellationToken cancellationToken)
        {
            var id = ++_nextRequest;
            var source = new TaskCompletionSource<Completion>();
            Pending[id] = source;                 // 브리지가 같은 호출 안에서 바로 답할 수도 있으니 먼저 등록한다
            using (cancellationToken.Register(() =>
            {
                Pending.Remove(id);
                source.TrySetCanceled(cancellationToken);
            }))
            {
                call(id);
                return await source.Task.ConfigureAwait(true);
            }
        }

        private static string OptionsJson(NeoClient client, NeoRealtimeOptions options)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartArray("reconnectDelaysMs");
                foreach (var delay in options.ReconnectDelays ?? Array.Empty<TimeSpan>()) w.WriteNumberValue((long)delay.TotalMilliseconds);
                w.WriteEndArray();
                w.WriteBoolean("skipNegotiation", options.SkipNegotiation);
                w.WriteStartObject("headers");
                if (!string.IsNullOrWhiteSpace(client.Language)) w.WriteString("Accept-Language", client.Language);
                if (!string.IsNullOrWhiteSpace(client.Options.ClientVersion)) w.WriteString(NeoClient.ClientVersionHeader, client.Options.ClientVersion);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void EnsureCallbacks()
        {
            if (_callbacksSet) return;
            Native.SetCallbacks(OnMessage, OnState, OnClosed, OnToken, OnCompleted);
            _callbacksSet = true;
        }

        // ── 브리지(JS) → C# 콜백. WebGL 은 스레드가 하나라 모두 메인 스레드에서 온다 ──

        [AOT.MonoPInvokeCallback(typeof(Native.MessageCallback))]
        private static void OnMessage(int handle, string method, string argsJson)
        {
            if (!Connections.TryGetValue(handle, out var connection) || !connection._handlers.TryGetValue(method, out var list)) return;
            using var document = JsonDocument.Parse(argsJson);
            foreach (var handler in list.ToArray())
            {
                try
                {
                    handler(document.RootElement);
                }
                catch (JsonException)
                {
                    // 형식이 맞지 않는 메시지는 이 구독만 건너뛴다 (.NET 클라이언트처럼)
                }
            }
        }

        [AOT.MonoPInvokeCallback(typeof(Native.StateCallback))]
        private static void OnState(int handle, int state)
        {
            if (Connections.TryGetValue(handle, out var connection)) connection.SetState((RealtimeState)state);
        }

        [AOT.MonoPInvokeCallback(typeof(Native.ClosedCallback))]
        private static void OnClosed(int handle, string error)
        {
            if (!Connections.TryGetValue(handle, out var connection)) return;
            connection.SetState(RealtimeState.Disconnected);
            Exception? e = string.IsNullOrEmpty(error) ? null : new InvalidOperationException(error);
            connection._client.Dispatcher.Post(() => connection.Closed?.Invoke(e));
        }

        [AOT.MonoPInvokeCallback(typeof(Native.TokenCallback))]
        private static void OnToken(int handle, int requestId)
        {
            if (!Connections.TryGetValue(handle, out var connection))
            {
                Native.ProvideToken(requestId, string.Empty);
                return;
            }

            _ = ProvideTokenAsync(connection._client, requestId);
        }

        private static async Task ProvideTokenAsync(NeoClient client, int requestId)
        {
            string? token = null;
            try
            {
                token = await client.Auth.GetAccessTokenAsync().ConfigureAwait(true);   // 만료가 가까우면 여기서 갱신된다
            }
            finally
            {
                Native.ProvideToken(requestId, token ?? string.Empty);
            }
        }

        [AOT.MonoPInvokeCallback(typeof(Native.CompletedCallback))]
        private static void OnCompleted(int requestId, int status, string resultJson, string error)
        {
            if (!Pending.TryGetValue(requestId, out var source)) return;
            Pending.Remove(requestId);
            source.TrySetResult(new Completion(status, resultJson ?? string.Empty, error ?? string.Empty));
        }

        private readonly struct Completion
        {
            public Completion(int status, string result, string error)
            {
                Status = status;
                Result = result;
                Error = error;
            }

            /// <summary>0 성공, HTTP 상태(401 등), -1 그 밖의 실패.</summary>
            public int Status { get; }

            public string Result { get; }

            public string Error { get; }
        }

        private sealed class Subscription : IDisposable
        {
            private Action? _dispose;

            public Subscription(Action dispose) => _dispose = dispose;

            public void Dispose()
            {
                _dispose?.Invoke();
                _dispose = null;
            }
        }

        /// <summary>NeoRealtime.jslib 의 함수. WebGL 플레이어 밖(에디터 등)에서는 쓸 수 없다 — NeoRealtime.Create 가 .NET 클라이언트를 고른다.</summary>
        private static class Native
        {
            public delegate void MessageCallback(int handle, string method, string argsJson);

            public delegate void StateCallback(int handle, int state);

            public delegate void ClosedCallback(int handle, string error);

            public delegate void TokenCallback(int handle, int requestId);

            public delegate void CompletedCallback(int requestId, int status, string resultJson, string error);

#if UNITY_WEBGL && !UNITY_EDITOR
            [DllImport("__Internal", EntryPoint = "NeoRt_SetCallbacks")]
            public static extern void SetCallbacks(MessageCallback onMessage, StateCallback onState, ClosedCallback onClosed, TokenCallback onToken, CompletedCallback onCompleted);

            [DllImport("__Internal", EntryPoint = "NeoRt_Create")]
            public static extern int Create(string url, string optionsJson);

            [DllImport("__Internal", EntryPoint = "NeoRt_Start")]
            public static extern void Start(int handle, int requestId);

            [DllImport("__Internal", EntryPoint = "NeoRt_Stop")]
            public static extern void Stop(int handle, int requestId);

            [DllImport("__Internal", EntryPoint = "NeoRt_Invoke")]
            public static extern void Invoke(int handle, int requestId, string method, string argsJson);

            [DllImport("__Internal", EntryPoint = "NeoRt_Send")]
            public static extern void Send(int handle, int requestId, string method, string argsJson);

            [DllImport("__Internal", EntryPoint = "NeoRt_On")]
            public static extern void On(int handle, string method);

            [DllImport("__Internal", EntryPoint = "NeoRt_Off")]
            public static extern void Off(int handle, string method);

            [DllImport("__Internal", EntryPoint = "NeoRt_ProvideToken")]
            public static extern void ProvideToken(int requestId, string token);

            [DllImport("__Internal", EntryPoint = "NeoRt_ConnectionId")]
            public static extern string ConnectionId(int handle);

            [DllImport("__Internal", EntryPoint = "NeoRt_Dispose")]
            public static extern void Dispose(int handle);
#else
            public static void SetCallbacks(MessageCallback onMessage, StateCallback onState, ClosedCallback onClosed, TokenCallback onToken, CompletedCallback onCompleted)
                => throw NotWebGL();

            public static int Create(string url, string optionsJson) => throw NotWebGL();

            public static void Start(int handle, int requestId) => throw NotWebGL();

            public static void Stop(int handle, int requestId) => throw NotWebGL();

            public static void Invoke(int handle, int requestId, string method, string argsJson) => throw NotWebGL();

            public static void Send(int handle, int requestId, string method, string argsJson) => throw NotWebGL();

            public static void On(int handle, string method) => throw NotWebGL();

            public static void Off(int handle, string method) => throw NotWebGL();

            public static void ProvideToken(int requestId, string token) => throw NotWebGL();

            public static string ConnectionId(int handle) => throw NotWebGL();

            public static void Dispose(int handle) => throw NotWebGL();

            private static PlatformNotSupportedException NotWebGL()
                => new PlatformNotSupportedException("NeoWebGLRealtimeConnection 은 WebGL 플레이어에서만 동작합니다. NeoRealtime.Create 를 쓰세요.");
#endif
        }
    }
}
