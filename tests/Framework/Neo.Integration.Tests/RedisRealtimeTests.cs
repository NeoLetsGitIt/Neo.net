using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.Infrastructure;
using Neo.Infrastructure.Realtime;
using Neo.Infrastructure.Redis;
using Neo.Realtime;

namespace Neo.Integration.Tests;

/// <summary>
/// Neo.Realtime 을 실제 Redis 로: 서버 두 대(각자 Kestrel · 각자 Redis 연결)가 SignalR Redis 백플레인과 Redis 프레즌스를 나눈다.
/// 다른 서버에 붙은 사용자에게 push · 그룹 · 제재 kick 이 닿고, 중복 접속(KickPrevious)은 서버가 달라도 이전 연결을 내보내며,
/// 접속 알림(PresenceEvents)은 다른 서버의 클라이언트에게도 간다.
/// </summary>
public sealed class RedisRealtimeTests : IAsyncDisposable
{
    private const string Ping = "it.ping";
    private readonly string _instance = Env.Unique("it:") + ":";
    private readonly List<WebApplication> _servers = [];
    private readonly List<HubConnection> _clients = [];

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients) await client.DisposeAsync();
        foreach (var server in _servers) await server.DisposeAsync();
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Push_group_and_kick_reach_a_user_on_another_server()
    {
        var a = await StartAsync(DuplicateConnectionPolicy.Allow);
        var b = await StartAsync(DuplicateConnectionPolicy.Allow);

        var alice = await ConnectAsync(b, "alice");
        var pings = Listen<string>(alice, Ping);
        var kicks = Listen<KickedMessage>(alice, NeoRealtimeMethods.Kicked);
        await alice.InvokeAsync(nameof(ItHub.Join), "party-1");

        // 서버 A 의 프레즌스에도 서버 B 의 연결이 보인다
        var presence = a.Services.GetRequiredService<IPresenceTracker>();
        Assert.True(await presence.IsOnlineAsync("alice"));
        Assert.Equal([alice.ConnectionId!], await presence.GetConnectionsAsync("alice"));

        // 서버 A 에서 보낸 push · 그룹 메시지가 백플레인을 타고 서버 B 의 연결에 닿는다
        var notifier = a.Services.GetRequiredService<IRealtimeNotifier>();
        await notifier.SendToUserAsync("alice", Ping, "to-user");
        await notifier.SendToGroupAsync("party-1", Ping, "to-group");
        await notifier.BroadcastAsync(Ping, "to-all");
        // (사용자 · 그룹 · 모두는 서로 다른 Redis 채널이라 도착 순서는 정해지지 않는다)
        Assert.Equal(["to-all", "to-group", "to-user"], (await TakeAsync(pings, 3)).Order(StringComparer.Ordinal));

        // 서버 A 의 제재 kick 도 — 다른 서버의 연결은 메시지를 받고 클라이언트가 끊는다
        await a.Services.GetRequiredService<IRealtimeConnectionManager>().DisconnectUserAsync("alice", KickReasons.Sanctioned);
        Assert.Equal(KickReasons.Sanctioned, (await TakeAsync(kicks, 1))[0].Reason);

        // 다른 사용자 · 다른 접두사(서비스)의 서버에는 가지 않는다
        var other = await StartAsync(DuplicateConnectionPolicy.Allow, Env.Unique("it:") + ":");
        var bob = await ConnectAsync(other, "bob");
        var bobPings = Listen<string>(bob, Ping);
        await notifier.BroadcastAsync(Ping, "only-mine");
        var mine = await TakeAsync(pings, 1);
        Assert.True(mine is ["only-mine"], string.Join(", ", mine));
        await Task.Delay(300);
        Assert.Empty(bobPings);
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Duplicate_login_on_another_server_kicks_the_previous_connection()
    {
        var a = await StartAsync(DuplicateConnectionPolicy.KickPrevious);
        var b = await StartAsync(DuplicateConnectionPolicy.KickPrevious);
        var presence = a.Services.GetRequiredService<IPresenceTracker>();

        var first = await ConnectAsync(a, "carol");
        var firstKicks = Listen<KickedMessage>(first, NeoRealtimeMethods.Kicked);

        // 다른 서버로 또 들어오면 이전 연결(서버 A)이 duplicate 로 쫓겨나고 프레즌스에는 새 연결 하나만
        var second = await ConnectAsync(b, "carol");
        var secondKicks = Listen<KickedMessage>(second, NeoRealtimeMethods.Kicked);
        Assert.Equal(KickReasons.Duplicate, (await TakeAsync(firstKicks, 1))[0].Reason);
        Assert.Equal([second.ConnectionId!], await presence.GetConnectionsAsync("carol"));

        // 다른 서버의 이전 연결은 메시지를 받은 클라이언트가 끊는다 (Neo.Client.Realtime) — 끊겨도 새 연결의 접속 상태는 그대로
        await first.StopAsync();
        Assert.True(await presence.IsOnlineAsync("carol"));
        Assert.Equal([second.ConnectionId!], await presence.GetConnectionsAsync("carol"));

        // 다시 서버 A 로 — 이번에는 서버 B 의 연결이 쫓겨난다
        var third = await ConnectAsync(a, "carol");
        Assert.Equal(KickReasons.Duplicate, (await TakeAsync(secondKicks, 1))[0].Reason);
        Assert.Equal([third.ConnectionId!], await presence.GetConnectionsAsync("carol"));
        Assert.Equal(HubConnectionState.Connected, third.State);
    }

    [IntegrationFact("NEO_IT_REDIS")]
    public async Task Presence_events_reach_clients_on_every_server()
    {
        var a = await StartAsync(DuplicateConnectionPolicy.Allow);
        var b = await StartAsync(DuplicateConnectionPolicy.Allow);

        var watcher = await ConnectAsync(a, "dave");
        // dave 자신의 접속 알림은 Redis 를 돌아 ConnectAsync 가 끝난 뒤에 올 수도 있다 — erin 의 것만 모은다
        var changes = Listen<PresenceChangedMessage>(watcher, NeoRealtimeMethods.PresenceChanged, c => c.UserId == "erin");

        // 사람 단위: 첫 연결에 online, 두 번째 연결(다른 서버)은 알리지 않고, 마지막 연결이 끊기면 offline
        var erin1 = await ConnectAsync(b, "erin");
        Assert.Equal(new PresenceChangedMessage("erin", true), (await TakeAsync(changes, 1))[0]);
        var erin2 = await ConnectAsync(a, "erin");
        await erin1.StopAsync();
        Assert.True(await b.Services.GetRequiredService<IPresenceTracker>().IsOnlineAsync("erin"));
        await erin2.StopAsync();
        Assert.Equal(new PresenceChangedMessage("erin", false), (await TakeAsync(changes, 1))[0]);
        Assert.False(await a.Services.GetRequiredService<IPresenceTracker>().IsOnlineAsync("erin"));
    }

    // ── 도우미 ──────────────────────────────────────────────

    private async Task<WebApplication> StartAsync(DuplicateConnectionPolicy policy, string? instance = null)
    {
        var redis = Env.Get("NEO_IT_REDIS");
        instance ??= _instance;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Neo:Redis:ConnectionString"] = redis,
            ["Neo:Redis:InstanceName"] = instance,
        });
        builder.Services.AddNeoInfrastructure();
        builder.Services.AddNeoRedis(o =>
        {
            o.ConnectionString = redis;
            o.InstanceName = instance;
        });
        builder.Services.AddNeoRealtime<ItHub>(builder.Configuration, o =>
        {
            o.DuplicateConnections = policy;
            o.PresenceEvents = true;
        });
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>("test", null);
        builder.Services.AddAuthorization();

        var app = builder.Build();
        app.UseWebSockets();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapNeoHub<ItHub>("/hub");
        await app.StartAsync();
        _servers.Add(app);
        return app;
    }

    private async Task<HubConnection> ConnectAsync(WebApplication server, string user)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(new Uri(server.Urls.First()), "/hub"), o => o.Headers["X-User"] = user)
            .Build();
        _clients.Add(connection);
        await connection.StartAsync();

        // 서버의 접속 등록(프레즌스 · 중복 정리)은 핸드셰이크 뒤에 돈다 — 왕복 한 번으로 끝난 것을 본다
        await connection.InvokeAsync<string>(nameof(ItHub.Echo), "ready");
        return connection;
    }

    private static ConcurrentQueue<T> Listen<T>(HubConnection connection, string method, Func<T, bool>? where = null)
    {
        var queue = new ConcurrentQueue<T>();
        connection.On<T>(method, message =>
        {
            if (where is null || where(message)) queue.Enqueue(message);
        });
        return queue;
    }

    private static async Task<List<T>> TakeAsync<T>(ConcurrentQueue<T> queue, int count)
    {
        var taken = new List<T>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (taken.Count < count)
        {
            if (queue.TryDequeue(out var item)) taken.Add(item);
            else if (DateTime.UtcNow > deadline) throw new TimeoutException($"{count}개를 기다렸지만 {taken.Count}개만 왔다: {string.Join(", ", taken)}");
            else await Task.Delay(20);
        }
        return taken;
    }

    /// <summary>X-User 헤더를 그대로 로그인 사용자로 (테스트 전용).</summary>
    private sealed class HeaderAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-User", out var user) || string.IsNullOrEmpty(user))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user.ToString())], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

/// <summary>통합 테스트 허브 (SignalR 이 찾을 수 있게 public).</summary>
public sealed class ItHub : NeoHub
{
    public string Echo(string value) => value;

    public Task Join(string group) => Groups.AddToGroupAsync(Context.ConnectionId, group);
}
