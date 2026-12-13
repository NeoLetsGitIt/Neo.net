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
        services.TryAddSingleton<NeoHubFilter>();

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

    /// <summary><see cref="AddNeoRealtime"/> + 애플리케이션의 <see cref="IRealtimeNotifier"/> 가 THub 의 클라이언트로 보내게 한다.</summary>
    public static ISignalRServerBuilder AddNeoRealtime<THub>(this IServiceCollection services, IConfiguration configuration, Action<NeoRealtimeOptions>? configure = null)
        where THub : Hub
    {
        var builder = services.AddNeoRealtime(configuration, configure);
        services.Replace(ServiceDescriptor.Singleton<IRealtimeNotifier, SignalRRealtimeNotifier<THub>>());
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
