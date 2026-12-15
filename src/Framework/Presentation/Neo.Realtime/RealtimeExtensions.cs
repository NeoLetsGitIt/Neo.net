using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Infrastructure.Realtime;
using Neo.Web.Security;
using StackExchange.Redis;

namespace Neo.Realtime;

/// <summary>appsettings 의 "Neo:Realtime" 섹션.</summary>
public sealed class NeoRealtimeOptions
{
    public const string SectionName = "Neo:Realtime";

    /// <summary>같은 사용자가 또 접속했을 때 (기본 Allow — 여러 기기 허용).</summary>
    public DuplicateConnectionPolicy DuplicateConnections { get; set; } = DuplicateConnectionPolicy.Allow;

    /// <summary>MessagePack 프로토콜도 받는다 (JSON 은 항상). Unity IL2CPP 클라이언트는 JSON 을 쓴다 — MessagePack 은 런타임 코드 생성이 필요하다.</summary>
    public bool EnableMessagePack { get; set; } = true;

    /// <summary>Neo:Redis:ConnectionString 이 있으면 Redis 백플레인으로 서버 여러 대가 메시지를 주고받는다.</summary>
    public bool UseRedisBackplane { get; set; } = true;

    /// <summary>허브 메서드 예외 내용을 클라이언트에 보낸다 (개발용 — 운영에서는 끈다).</summary>
    public bool EnableDetailedErrors { get; set; }

    /// <summary>클라이언트 → 서버 메시지 최대 크기 (바이트, 기본 32KB).</summary>
    public long MaximumReceiveMessageSize { get; set; } = 32 * 1024;

    /// <summary>
    /// 허브 메서드 호출마다 접근 가드(IUserAccessGuard — 제재 등)를 확인하고, 막히면 연결을 끊는다 (기본 false).
    /// 제재는 적용할 때 연결을 끊지만, 서버가 여러 대면 다른 서버의 연결은 클라이언트가 스스로 끊는 데 기댄다 — 고친 클라이언트까지 막으려면 켠다 (호출마다 캐시 조회 한 번).
    /// </summary>
    public bool CheckAccessOnInvoke { get; set; }

    /// <summary>
    /// 접속 · 퇴장을 모든 클라이언트에 neo.presence({ userId, online }) 로 보낸다 (기본 false — 접속 여부를 모두에게 알리므로 게임 성격에 맞춰 켠다).
    /// AddNeoRealtime&lt;THub&gt; 의 허브로 보낸다. 친구에게만 알리려면 끄고 <see cref="IPresenceChangeHandler"/> 를 직접 등록한다.
    /// </summary>
    public bool PresenceEvents { get; set; }

    /// <summary>
    /// 이 서버의 연결을 프레즌스에 다시 알리는 간격 (기본 30초, 0 이면 끈다). Redis 프레즌스는 알림이 끊긴 연결(죽은 서버)을
    /// Neo:Redis:PresenceLease(기본 2분)가 지나면 접속자 목록 · 수에서 뺀다 — 임대보다 넉넉히 짧게 (1/3 이하).
    /// </summary>
    public TimeSpan PresenceRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);
}

/// <summary><see cref="IRealtimeNotifier"/> 의 SignalR 구현 — THub 에 연결된 클라이언트로 보낸다.</summary>
public sealed class SignalRRealtimeNotifier<THub> : IRealtimeNotifier where THub : Hub
{
    private readonly IHubContext<THub> _hub;

    public SignalRRealtimeNotifier(IHubContext<THub> hub) => _hub = hub;

    public Task SendToUserAsync(string userId, string method, object? payload, CancellationToken cancellationToken = default)
        => _hub.Clients.User(userId).SendCoreAsync(method, new[] { payload }, cancellationToken);

    public Task SendToGroupAsync(string group, string method, object? payload, CancellationToken cancellationToken = default)
        => _hub.Clients.Group(group).SendCoreAsync(method, new[] { payload }, cancellationToken);

    public Task BroadcastAsync(string method, object? payload, CancellationToken cancellationToken = default)
        => _hub.Clients.All.SendCoreAsync(method, new[] { payload }, cancellationToken);
}

public static class RealtimeExtensions
{
    /// <summary>
    /// SignalR 을 등록한다: JSON(+MessagePack) 프로토콜, <see cref="NeoHub"/> 필터(프레즌스·중복 접속), Neo:Redis 가 있으면 Redis 백플레인.
    /// 허브 인증은 기존 회원 인증(Neo.Smart: 쿠키 또는 JWT)을 그대로 쓰고, WebSocket 용 ?access_token= 은 <see cref="MapNeoHub{THub}"/> 가 경로를 허용한다.
    /// </summary>
    public static ISignalRServerBuilder AddNeoRealtime(this IServiceCollection services, IConfiguration configuration, Action<NeoRealtimeOptions>? configure = null)
    {
        var options = configuration.GetSection(NeoRealtimeOptions.SectionName).Get<NeoRealtimeOptions>() ?? new NeoRealtimeOptions();
        configure?.Invoke(options);
        services.AddSingleton(options);

        services.TryAddSingleton<IPresenceTracker, InMemoryPresenceTracker>();
        services.TryAddSingleton<IRealtimeNotifier, NullRealtimeNotifier>();
        services.TryAddSingleton<JwtQueryTokenPaths>();
        services.TryAddSingleton<NeoConnectionRegistry>();
        services.TryAddSingleton<PresenceChangeDispatcher>();
        services.TryAddSingleton<NeoHubFilter>();
        services.AddHostedService<PresenceRefreshService>();
        if (options.PresenceEvents) services.TryAddEnumerable(ServiceDescriptor.Singleton<IPresenceChangeHandler, BroadcastPresenceHandler>());

        var signalR = services.AddSignalR(o =>
        {
            o.EnableDetailedErrors = options.EnableDetailedErrors;
            o.MaximumReceiveMessageSize = options.MaximumReceiveMessageSize;
            o.AddFilter<NeoHubFilter>();
        });
        signalR.AddJsonProtocol();
        if (options.EnableMessagePack) signalR.AddMessagePackProtocol();

        var redis = configuration.GetSection("Neo:Redis");
        var redisConnection = redis["ConnectionString"];
        if (options.UseRedisBackplane && !string.IsNullOrWhiteSpace(redisConnection))
        {
            // 서비스끼리 같은 Redis 를 써도 섞이지 않게 InstanceName 을 채널 접두사로
            signalR.AddStackExchangeRedis(redisConnection, o =>
            {
                o.Configuration.AbortOnConnectFail = false;
                o.Configuration.ChannelPrefix = RedisChannel.Literal((redis["InstanceName"] ?? string.Empty) + "signalr");
            });
        }

        return signalR;
    }

    /// <summary>
    /// <see cref="AddNeoRealtime"/> + 애플리케이션의 <see cref="IRealtimeNotifier"/> 가 THub 의 클라이언트로 보내고,
    /// <see cref="IRealtimeConnectionManager"/>(제재 시 연결 끊기)가 THub 의 연결을 끊게 한다.
    /// </summary>
    public static ISignalRServerBuilder AddNeoRealtime<THub>(this IServiceCollection services, IConfiguration configuration, Action<NeoRealtimeOptions>? configure = null)
        where THub : Hub
    {
        var builder = services.AddNeoRealtime(configuration, configure);
        services.Replace(ServiceDescriptor.Singleton<IRealtimeNotifier, SignalRRealtimeNotifier<THub>>());
        services.Replace(ServiceDescriptor.Singleton<IRealtimeConnectionManager, SignalRConnectionManager<THub>>());   // 제재 등으로 연결 끊기
        return builder;
    }

    /// <summary>
    /// 허브를 경로에 연결한다. 기본으로 로그인한 사용자만 연결할 수 있고(미인증 협상은 401),
    /// 이 경로에서는 WebSocket 이 헤더를 못 붙이는 환경(브라우저·WebGL)을 위해 ?access_token= 으로 JWT 를 받는다.
    /// </summary>
    public static HubEndpointConventionBuilder MapNeoHub<THub>(this IEndpointRouteBuilder endpoints, string path, bool requireAuthorization = true)
        where THub : Hub
    {
        endpoints.ServiceProvider.GetRequiredService<JwtQueryTokenPaths>().Add(path);
        var hub = endpoints.MapHub<THub>(path);
        if (requireAuthorization) hub.RequireAuthorization();
        return hub;
    }
}
