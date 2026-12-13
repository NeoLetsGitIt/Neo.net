// 엔진 검증: Unity 6 (6000.0.64f1) WebGL 빌드에서 실제 서버로 확인했다.
using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine.Networking;

namespace Neo.Client.Unity
{
    /// <summary>
    /// HttpClient 요청을 UnityWebRequest 로 보낸다. WebGL 에서는 System.Net.Http 소켓이 없으므로 이 처리기가 필요하다
    /// (모바일·PC 에서는 기본 HttpClient 처리기로 충분하다).
    /// UnityWebRequest 는 메인 스레드에서만 만들 수 있어 Dispatcher 로 넘긴다.
    /// <para>
    /// WebGL 에는 스레드 풀이 없다. 그런데 메인 스레드(SynchronizationContext = UnitySynchronizationContext)에서 Task 를 끝내면
    /// HttpClient · NeoClient 안의 <c>ConfigureAwait(false)</c> 이어짐은 그 자리에서 돌지 않고 스레드 풀로 넘어가 끝내 실행되지 않는다
    /// (응답은 왔는데 await 가 멈춘다). 그래서 결과를 넣는 동안만 SynchronizationContext 를 비워 이어짐이 그 자리(메인 스레드)에서 돌게 한다.
    /// 호출한 쪽의 await(ConfigureAwait 없이)는 여전히 Unity 컨텍스트로 돌아간다.
    /// </para>
    /// </summary>
    /// <example>
    /// var options = new NeoClientOptions { BaseUrl = new Uri("https://api.example.com/"), Dispatcher = UnityMainThreadDispatcher.Instance };
    /// #if UNITY_WEBGL &amp;&amp; !UNITY_EDITOR
    /// options.HttpMessageHandler = new UnityWebRequestHandler();
    /// #endif
    /// </example>
    public sealed class UnityWebRequestHandler : HttpMessageHandler
    {
        // 브라우저·UnityWebRequest 가 직접 정하는 헤더 (설정하면 오류)
        private static readonly string[] Forbidden = { "Content-Length", "Host", "Connection", "Accept-Encoding", "User-Agent" };

        // 진행 중인 요청을 completed 까지 붙잡아 둔다 (지역 변수뿐인 AsyncOperation 이 그 전에 GC 되지 않게 하는 예방). 메인 스레드에서만 만진다.
        private static readonly System.Collections.Generic.HashSet<UnityWebRequestAsyncOperation> InFlight = new System.Collections.Generic.HashSet<UnityWebRequestAsyncOperation>();

        private readonly IMainThreadDispatcher _dispatcher;

        public UnityWebRequestHandler(IMainThreadDispatcher dispatcher = null)
            => _dispatcher = dispatcher ?? UnityMainThreadDispatcher.Instance;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            // RunContinuationsAsynchronously 를 쓰지 않는다: 이어짐을 스레드 풀로 보내면 WebGL 에서는 실행되지 않는다 (Complete 참고)
            var source = new TaskCompletionSource<HttpResponseMessage>();
            _dispatcher.Post(() => Start(request, body, source, cancellationToken));
            return await source.Task.ConfigureAwait(false);
        }

        private static void Start(HttpRequestMessage request, byte[] body, TaskCompletionSource<HttpResponseMessage> source, CancellationToken cancellationToken)
        {
            UnityWebRequest web;
            try
            {
                web = new UnityWebRequest(request.RequestUri, request.Method.Method)
                {
                    downloadHandler = new DownloadHandlerBuffer(),
                    uploadHandler = body is null ? null : new UploadHandlerRaw(body),
                };
                foreach (var header in request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<System.Collections.Generic.KeyValuePair<string, System.Collections.Generic.IEnumerable<string>>>()))
                {
                    if (Forbidden.Contains(header.Key, StringComparer.OrdinalIgnoreCase)) continue;
                    web.SetRequestHeader(header.Key, string.Join(", ", header.Value));
                }
            }
            catch (Exception ex)
            {
                Complete(() => source.TrySetException(ex));
                return;
            }

            var registration = cancellationToken.Register(() => Complete(() => source.TrySetCanceled(cancellationToken)));
            var operation = web.SendWebRequest();
            InFlight.Add(operation);
            operation.completed += _ =>
            {
                InFlight.Remove(operation);
                registration.Dispose();
                try
                {
                    if (web.result == UnityWebRequest.Result.ConnectionError)
                    {
                        // NeoClient 가 network_error 로 바꾼다
                        var error = new HttpRequestException(web.error);
                        Complete(() => source.TrySetException(error));
                        return;
                    }

                    var response = new HttpResponseMessage((HttpStatusCode)web.responseCode)
                    {
                        RequestMessage = request,
                        Content = new ByteArrayContent(web.downloadHandler.data ?? Array.Empty<byte>()),
                    };
                    var headers = web.GetResponseHeaders();
                    if (headers != null)
                    {
                        foreach (var header in headers)
                        {
                            if (!response.Headers.TryAddWithoutValidation(header.Key, header.Value))
                                response.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                        }
                    }

                    Complete(() => source.TrySetResult(response));
                }
                catch (Exception ex)
                {
                    Complete(() => source.TrySetException(ex));
                }
                finally
                {
                    web.Dispose();
                }
            };
        }

        /// <summary>SynchronizationContext 를 잠시 비우고 Task 를 끝낸다 → ConfigureAwait(false) 이어짐이 스레드 풀 대신 이 자리에서 돈다.</summary>
        private static void Complete(Action complete)
        {
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                complete();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }
    }
}
