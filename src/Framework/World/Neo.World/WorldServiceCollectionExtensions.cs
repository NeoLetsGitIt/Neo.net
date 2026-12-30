using System.Net;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Transport.Sockets;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World;
using Neo.World.Zones;

// 등록 확장은 받는 쪽에서 using 없이 보이도록 Microsoft.Extensions.DependencyInjection 에 둔다 (다른 Neo 모듈과 같음)
namespace Microsoft.Extensions.DependencyInjection;

/// <summary>존 서버 등록 (docs/MMORPG_SERVER_DESIGN.md §4.2).</summary>
public static class WorldServiceCollectionExtensions
{
    /// <summary>
    /// 존 서버를 등록한다. 설정 <c>Neo:World</c> (<see cref="WorldOptions"/>).
    /// <c>TcpPort</c> 가 있으면 Kestrel 에 원시 TCP 포트를 연다. WebSocket 은 <see cref="UseNeoWorld"/> 가 연다.
    /// </summary>
    /// <example>
    /// <code>
    /// builder.Services.AddNeoWorld(builder.Configuration).UseHandler&lt;MyZoneInput&gt;();
    /// var app = builder.Build();
    /// app.UseNeoWorld();   // WebSocket /world
    /// </code>
    /// </example>
    /// <summary>
    /// <c>Neo:World</c> 를 한 번만 묶는다 — 게이트웨이와 존 서버를 한 프로세스에 띄우면(AddNeoWorldGateway + AddNeoWorld) 두 번 묶여
    /// 목록(Zones · Combat:Items · Monsters …)이 두 배가 된다.
    /// </summary>
    internal static void BindWorldOptions(this IServiceCollection services, IConfiguration configuration)
    {
        if (services.Any(d => d.ServiceType == typeof(WorldOptionsBound)))
        {
            return;
        }

        services.AddSingleton<WorldOptionsBound>();
        services.AddOptions<WorldOptions>().Bind(configuration.GetSection(WorldOptions.SectionName));
    }

    private sealed class WorldOptionsBound;

    public static WorldBuilder AddNeoWorld(this IServiceCollection services, IConfiguration configuration)
    {
        services.BindWorldOptions(configuration);
        services.AddMetrics();
        services.TryAddSingleton<WorldMetrics>();
        services.TryAddSingleton<WorldServer>();
        services.TryAddSingleton<IWorldMessageHandler, NullWorldMessageHandler>();

        // Nagle 끔 — 배치로 모아 한 번에 쓰므로 지연만 생긴다 (Kestrel 기본도 true 지만 명시)
        services.Configure<SocketTransportOptions>(o => o.NoDelay = true);
        services.AddSingleton<IConfigureOptions<KestrelServerOptions>, WorldKestrelSetup>();
        return new WorldBuilder(services);
    }

    /// <summary>WebSocket 경로(<c>Neo:World:WebSocketPath</c>)를 연다. <c>UseWebSockets</c> 도 함께 켠다.</summary>
    public static WebApplication UseNeoWorld(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<WorldOptions>>().Value;
        if (!string.IsNullOrEmpty(options.WebSocketPath))
        {
            app.UseWebSockets();
            var server = app.Services.GetRequiredService<WorldServer>();
            app.Map(options.WebSocketPath, server.RunWebSocketAsync);
        }

        return app;
    }

    /// <summary>코드에서 원시 TCP 포트를 연다 (설정 대신 · 테스트).</summary>
    public static ListenOptions UseNeoWorld(this ListenOptions listen) => listen.UseNeoWorld(null);

    /// <summary>
    /// 코드에서 원시 TCP 포트를 TLS 로 연다. <c>UseHttps</c> 대신 이것을 쓴다 — <c>UseHttps</c> 는 그 포트를 웹의 HTTPS 주소로 올려
    /// <c>UseHttpsRedirection</c> 이 HTTP 요청을 존 포트로 보내게 한다. 클라이언트에 알리려면 <c>Neo:World:Entry:PublicTcpTls = true</c>.
    /// </summary>
    /// <param name="listen">열 포트.</param>
    /// <param name="certificate">비밀 키가 든 서버 인증서. null 이면 평문.</param>
    /// <param name="intermediates">함께 보낼 중간 인증서 — 공인 인증서는 이것이 없으면 클라이언트가 발급자를 확인하지 못할 수 있다.</param>
    public static ListenOptions UseNeoWorld(this ListenOptions listen, X509Certificate2? certificate, X509Certificate2Collection? intermediates = null)
    {
        if (certificate is not null)
        {
            var logger = listen.ApplicationServices.GetRequiredService<ILoggerFactory>().CreateLogger<WorldServer>();
            listen.Use(next => new WorldTls(next, certificate, intermediates, logger).OnConnectedAsync);
        }

        listen.UseConnectionHandler<WorldConnectionHandler>();
        return listen;
    }
}

/// <summary>
/// <see cref="WorldOptions.TcpPort"/> 가 있으면 Kestrel 에 원시 TCP 포트를 연다 (TLS 인증서가 있으면 TLS).
/// 코드에서 Listen 하면 Kestrel 은 urls 설정(<c>ASPNETCORE_URLS</c> · <c>--urls</c> · <c>UseUrls</c>)과 .NET 컨테이너 이미지가 쓰는 <c>ASPNETCORE_HTTP_PORTS</c> 를 무시하므로, 그 http 주소도 여기서 함께 연다
/// (같은 프로세스의 게이트웨이 API · WebSocket 이 계속 열리게). https 주소는 Kestrel 설정(<c>Kestrel:Endpoints</c>)으로 준다.
/// </summary>
internal sealed class WorldKestrelSetup(IOptions<WorldOptions> options, IConfiguration configuration) : IConfigureOptions<KestrelServerOptions>
{
    public void Configure(KestrelServerOptions kestrel)
    {
        var o = options.Value;
        if (o.TcpPort <= 0)
        {
            return;
        }

        foreach (var url in HttpAddresses())
        {
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var uri = new Uri(url.Replace("://*", "://0.0.0.0", StringComparison.Ordinal).Replace("://+", "://0.0.0.0", StringComparison.Ordinal));
            if (uri.Host is "localhost")
            {
                kestrel.ListenLocalhost(uri.Port);
            }
            else if (IPAddress.TryParse(uri.Host, out var address))
            {
                kestrel.Listen(address, uri.Port);
            }
            else
            {
                kestrel.ListenAnyIP(uri.Port);
            }
        }

        kestrel.Listen(IPAddress.Parse(o.TcpAddress), o.TcpPort, listen =>
        {
            if (string.IsNullOrEmpty(o.TlsCertificatePath))
            {
                listen.UseNeoWorld();
                return;
            }

            // PFX 에 함께 든 중간 인증서도 보낸다
            var chain = X509CertificateLoader.LoadPkcs12CollectionFromFile(o.TlsCertificatePath, o.TlsCertificatePassword);
            var certificate = chain.FirstOrDefault(c => c.HasPrivateKey)
                ?? throw new InvalidOperationException("Neo:World:TlsCertificatePath 의 PFX 에 비밀 키가 든 인증서가 없습니다.");
            chain.Remove(certificate);
            listen.UseNeoWorld(certificate, chain);
        });
    }

    /// <summary>ASP.NET Core 와 같은 순서: urls 가 있으면 그것만, 없으면 <c>http_ports</c>.</summary>
    private IEnumerable<string> HttpAddresses()
    {
        const StringSplitOptions trim = StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries;
        return configuration["urls"] is { Length: > 0 } urls
            ? urls.Split(';', trim)
            : (configuration["http_ports"] ?? "").Split(';', trim).Select(port => $"http://*:{port}");
    }
}

/// <summary><see cref="WorldServiceCollectionExtensions.AddNeoWorld"/> 이어 쓰기.</summary>
public sealed class WorldBuilder(IServiceCollection services)
{
    public IServiceCollection Services { get; } = services;

    /// <summary>받은 메시지를 처리할 게임 코드 (싱글턴).</summary>
    public WorldBuilder UseHandler<THandler>() where THandler : class, IWorldMessageHandler
    {
        Services.Replace(ServiceDescriptor.Singleton<IWorldMessageHandler, THandler>());
        return this;
    }

    /// <summary>
    /// 존 시뮬레이션 (M2): 틱 워커 · 존 액터 · 서버 권위 이동 · AOI. 메시지 처리기를 <see cref="ZoneMessageHandler"/> 로 바꾼다.
    /// 맵은 <c>Neo:World:Zones</c>, 워커 수는 <c>Neo:World:Workers</c>.
    /// </summary>
    public WorldBuilder AddZones()
    {
        Services.TryAddSingleton<WorldZones>();
        Services.AddHostedService(sp => sp.GetRequiredService<WorldZones>());
        Services.TryAddSingleton<Neo.World.Udp.WorldUdp>();
        Services.AddHostedService(sp => sp.GetRequiredService<Neo.World.Udp.WorldUdp>());
        Services.TryAddSingleton<Neo.World.Chat.IChatFilter, Neo.World.Chat.PassThroughChatFilter>();
        Services.TryAddSingleton<Neo.World.Chat.WorldChat>();
        return UseHandler<ZoneMessageHandler>();
    }

    /// <summary>채팅 필터 (금칙어 · 스팸, 싱글턴 — <see cref="Neo.World.Chat.IChatFilter"/>). <see cref="AddZones"/> 와 함께 쓴다.</summary>
    public WorldBuilder UseChatFilter<TFilter>() where TFilter : class, Neo.World.Chat.IChatFilter
    {
        Services.Replace(ServiceDescriptor.Singleton<Neo.World.Chat.IChatFilter, TFilter>());
        return this;
    }
}
