using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Client.Realtime;
using Neo.Core.Abstractions;

namespace Neo.Client.Tests;

/// <summary>테스트가 움직이는 서버 시계 (토큰 발급 시각).</summary>
public sealed class ServerClock : IClock
{
    public TimeSpan Offset { get; set; }

    public DateTime UtcNow => DateTime.UtcNow + Offset;
}

/// <summary>Neo.Identity.TestHost (회원 + 리프레시 토큰 + 실시간 허브) 를 띄운다.</summary>
public class ClientHostFactory : WebApplicationFactory<Program>
{
    public ServerClock Clock { get; } = new();

    /// <summary>가짜 Apple · Google (OIDC 메타데이터 · JWKS · 테스트 키로 만든 ID 토큰).</summary>
    public Neo.Identity.TestHost.FakeIdTokenIssuer IdTokens { get; } = new();

    protected virtual string DuplicateConnections => "Allow";

    /// <summary>회원 제재를 켠다 (Neo:Identity:Sanctions:Enabled).</summary>
    protected virtual bool Sanctions => false;

    /// <summary>접속 · 퇴장을 모두에게 보낸다 (Neo:Realtime:PresenceEvents).</summary>
    protected virtual bool PresenceEvents => false;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Neo:Database:DatabaseName", "neo-client-" + Guid.NewGuid().ToString("N"));
        if (Sanctions) builder.UseSetting("Neo:Identity:Sanctions:Enabled", "true");
        builder.UseSetting("Neo:Realtime:DuplicateConnections", DuplicateConnections);
        if (PresenceEvents) builder.UseSetting("Neo:Realtime:PresenceEvents", "true");
        builder.UseSetting("Neo:Identity:Guest:Enabled", "true");
        builder.UseSetting("Neo:Identity:External:Apple:ClientIds:0", Neo.Identity.TestHost.FakeIdTokenIssuer.AppleAudience);
        builder.UseSetting("Neo:Identity:External:Google:ClientIds:0", Neo.Identity.TestHost.FakeIdTokenIssuer.GoogleAudience);
        builder.ConfigureTestServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IClock>(Clock));
            services.AddHttpClient(Neo.Identity.OidcExternalIdTokenValidator.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => IdTokens.CreateHandler());
        });
    }

    /// <summary>서버에 붙는 NeoClient (요청 수를 세는 처리기).</summary>
    public (NeoClient Client, CountingHandler Handler) NewClient(ITokenStore? store = null, Func<DateTime>? clock = null, string? language = "ko", IDeviceCredentialStore? devices = null)
    {
        var handler = new CountingHandler(Server.CreateHandler());
        var client = new NeoClient(new NeoClientOptions
        {
            BaseUrl = Server.BaseAddress,
            HttpMessageHandler = handler,
            Language = language,
            ClientVersion = "neo-client-tests/1.0",
            DeviceName = "xunit",
            TokenStore = store,
            DeviceCredentialStore = devices,
            UtcNow = clock ?? (() => DateTime.UtcNow),
        });
        return (client, handler);
    }

    /// <summary>
    /// 허브 연결: TestServer 의 WebSocket 으로 붙고, 토큰은 ?access_token= 으로 보낸다 (브라우저·WebGL 과 같은 길 — 서버의 쿼리 토큰 경로를 함께 검증).
    /// </summary>
    public NeoRealtimeConnection NewHub(NeoClient client, string path)
        => new(client, path, new NeoRealtimeOptions
        {
            Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.WebSockets,
            ReconnectDelays = [TimeSpan.Zero, TimeSpan.FromMilliseconds(200)],
            ConfigureHttpConnection = http => http.WebSocketFactory = async (context, ct) =>
            {
                var token = await client.Auth.GetAccessTokenAsync(ct);
                var uri = new UriBuilder(context.Uri);
                uri.Query = uri.Query.TrimStart('?') + (token is null ? string.Empty : "&access_token=" + Uri.EscapeDataString(token));
                return await Server.CreateWebSocketClient().ConnectAsync(uri.Uri, ct);
            },
        });
}

/// <summary>회원 제재를 켠 호스트.</summary>
public sealed class SanctionHostFactory : ClientHostFactory
{
    protected override bool Sanctions => true;
}

/// <summary>접속 · 퇴장 알림(neo.presence)을 켠 호스트.</summary>
public sealed class PresenceEventsHostFactory : ClientHostFactory
{
    protected override bool PresenceEvents => true;
}

/// <summary>이전 연결을 끊는 정책 (게임의 "다른 기기에서 로그인").</summary>
public sealed class KickPreviousHostFactory : ClientHostFactory
{
    protected override string DuplicateConnections => "KickPrevious";
}

/// <summary>경로별 요청 수를 센다 (리프레시가 몇 번 갔는지 확인).</summary>
public sealed class CountingHandler : DelegatingHandler
{
    private readonly ConcurrentDictionary<string, int> _counts = new();

    public CountingHandler(HttpMessageHandler inner) : base(inner)
    {
    }

    /// <summary>다음 요청 전에 기다릴 시간 (시간 초과 테스트).</summary>
    public TimeSpan Delay { get; set; }

    public int Count(string path) => _counts.TryGetValue(path.TrimStart('/'), out var n) ? n : 0;

    public ConcurrentQueue<HttpRequestMessage> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _counts.AddOrUpdate(request.RequestUri!.AbsolutePath.TrimStart('/'), 1, (_, n) => n + 1);
        Requests.Enqueue(request);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay, cancellationToken);
        return await base.SendAsync(request, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        // TestServer 처리기는 팩토리가 정리한다
    }
}

/// <summary>저장 내용을 들여다볼 수 있는 저장소.</summary>
public sealed class InspectableTokenStore : ITokenStore
{
    public StoredTokens? Tokens { get; set; }

    public int Saves { get; private set; }

    public Task<StoredTokens?> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Tokens);

    public Task SaveAsync(StoredTokens tokens, CancellationToken cancellationToken = default)
    {
        Tokens = tokens;
        Saves++;
        return Task.CompletedTask;
    }

    public Task ClearAsync(CancellationToken cancellationToken = default)
    {
        Tokens = null;
        return Task.CompletedTask;
    }
}

internal static class Wait
{
    /// <summary>조건이 참이 될 때까지 (최대 timeout).</summary>
    public static async Task UntilAsync(Func<bool> condition, TimeSpan? timeout = null, string? because = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("시간 안에 조건이 맞지 않았습니다: " + because);
            await Task.Delay(25);
        }
    }

    public static async Task<T> ForAsync<T>(TaskCompletionSource<T> source, TimeSpan? timeout = null)
    {
        var completed = await Task.WhenAny(source.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(10)));
        Assert.True(completed == source.Task, "시간 안에 메시지가 오지 않았습니다.");
        return await source.Task;
    }
}
