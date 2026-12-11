// 엔진에서 미검증: Unity 에디터·빌드에서 아직 돌려 보지 않은 코드다.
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

        private readonly IMainThreadDispatcher _dispatcher;

        public UnityWebRequestHandler(IMainThreadDispatcher dispatcher = null)
            => _dispatcher = dispatcher ?? UnityMainThreadDispatcher.Instance;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            var source = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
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
                source.TrySetException(ex);
                return;
            }

            var registration = cancellationToken.Register(() => source.TrySetCanceled(cancellationToken));
            var operation = web.SendWebRequest();
            operation.completed += _ =>
            {
                registration.Dispose();
                try
                {
                    if (web.result == UnityWebRequest.Result.ConnectionError)
                    {
                        // NeoClient 가 network_error 로 바꾼다
                        source.TrySetException(new HttpRequestException(web.error));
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

                    source.TrySetResult(response);
                }
                catch (Exception ex)
                {
                    source.TrySetException(ex);
                }
                finally
                {
                    web.Dispose();
                }
            };
        }
    }
}
