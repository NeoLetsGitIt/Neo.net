using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Realtime;

namespace Neo.Realtime;

/// <summary><see cref="NeoRealtimeMethods.PresenceChanged"/> 의 인자: 사용자가 처음 접속(Online=true)했거나 마지막 연결이 끊겼다(false).</summary>
public sealed record PresenceChangedMessage(string UserId, bool Online);

/// <summary>접속자 수 (<see cref="PresenceEndpoints.MapNeoPresenceEndpoints"/>).</summary>
public sealed record OnlineCountDto(long Count);

/// <summary>
/// 접속 · 퇴장(사람 단위 — 여러 기기 중 처음 연결 · 마지막 연결)을 받는다. DI 에 여러 개 등록할 수 있다.
/// 허브의 연결 · 해제 때와, 죽은 서버의 연결이 정리돼 오프라인이 됐을 때(<see cref="PresenceRefreshService"/>) 모두 불린다 —
/// <see cref="NeoHub.OnPresenceChangedAsync"/> 는 허브 인스턴스가 있는 연결 · 해제 때만 불린다.
/// </summary>
public interface IPresenceChangeHandler
{
    Task OnPresenceChangedAsync(string userId, bool online, CancellationToken cancellationToken = default);
}

/// <summary>Neo:Realtime:PresenceEvents 가 켜져 있으면 모든 클라이언트에 neo.presence 를 보낸다 (AddNeoRealtime&lt;THub&gt; 의 허브로).</summary>
internal sealed class BroadcastPresenceHandler : IPresenceChangeHandler
{
    private readonly IRealtimeNotifier _notifier;

    public BroadcastPresenceHandler(IRealtimeNotifier notifier) => _notifier = notifier;

    public Task OnPresenceChangedAsync(string userId, bool online, CancellationToken cancellationToken = default)
        => _notifier.BroadcastAsync(NeoRealtimeMethods.PresenceChanged, new PresenceChangedMessage(userId, online), cancellationToken);
}

/// <summary>프레즌스 변화를 <see cref="IPresenceChangeHandler"/> 들에 알린다 — 하나가 실패해도 나머지는 부른다.</summary>
public sealed class PresenceChangeDispatcher
{
    private readonly IServiceProvider _services;
    private readonly ILogger<PresenceChangeDispatcher> _logger;

    public PresenceChangeDispatcher(IServiceProvider services, ILogger<PresenceChangeDispatcher> logger)
    {
        _services = services;
        _logger = logger;
    }

    public async Task DispatchAsync(string userId, bool online, CancellationToken cancellationToken = default)
    {
        foreach (var handler in _services.GetServices<IPresenceChangeHandler>())
        {
            try
            {
                await handler.OnPresenceChangedAsync(userId, online, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "프레즌스 처리기 실패: {Handler} {UserId} {Online}", handler.GetType().Name, userId, online);
            }
        }
    }
}

/// <summary>
/// 이 서버에 붙은 연결을 <see cref="NeoRealtimeOptions.PresenceRefreshInterval"/> 마다 프레즌스에 알린다 (<see cref="IPresenceTracker.RefreshAsync"/>).
/// Redis 프레즌스는 알림이 끊긴 연결(죽은 서버)의 임대가 끝나면 지우고, 그래서 오프라인이 된 사용자를 처리기에 알린다.
/// </summary>
public sealed class PresenceRefreshService : BackgroundService
{
    private readonly IPresenceTracker _presence;
    private readonly NeoConnectionRegistry _registry;
    private readonly PresenceChangeDispatcher _dispatcher;
    private readonly NeoRealtimeOptions _options;
    private readonly ILogger<PresenceRefreshService> _logger;

    public PresenceRefreshService(IPresenceTracker presence, NeoConnectionRegistry registry, PresenceChangeDispatcher dispatcher, NeoRealtimeOptions options, ILogger<PresenceRefreshService> logger)
    {
        _presence = presence;
        _registry = registry;
        _dispatcher = dispatcher;
        _options = options;
        _logger = logger;
    }

    /// <summary>한 번 알린다 (테스트 · 수동 실행). 오프라인이 된 사용자 ID 를 돌려준다.</summary>
    public async Task<IReadOnlyList<string>> RefreshOnceAsync(CancellationToken cancellationToken = default)
    {
        var offline = await _presence.RefreshAsync(_registry.Snapshot(), cancellationToken).ConfigureAwait(false);
        foreach (var userId in offline)
        {
            _logger.LogInformation("응답 없는 서버의 연결 정리 — 오프라인: {UserId}", userId);
            await _dispatcher.DispatchAsync(userId, online: false, cancellationToken).ConfigureAwait(false);
        }

        return offline;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.PresenceRefreshInterval <= TimeSpan.Zero) return;
        using var timer = new PeriodicTimer(_options.PresenceRefreshInterval);
        do
        {
            try
            {
                await RefreshOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "프레즌스 갱신 실패 — 다음 주기에 다시");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}

/// <summary>접속자 목록 · 수 REST API.</summary>
public static class PresenceEndpoints
{
    /// <summary>
    /// GET {prefix}/online?after=&amp;take= (사용자 ID 순서 쪽 나누기, take 기본 100 · 최대 500) · GET {prefix}/online/count.
    /// 로그인한 사용자만 (기본). 누가 접속해 있는지는 개인정보일 수 있다 — 공개 범위를 정해 policy 로 좁힌다 (예: 관리자 · 친구).
    /// </summary>
    public static RouteGroupBuilder MapNeoPresenceEndpoints(this IEndpointRouteBuilder endpoints, string prefix = PresenceRoutes.Prefix, string? policy = null)
    {
        var group = endpoints.MapGroup(prefix).WithTags("Presence");
        if (policy is null) group.RequireAuthorization();
        else group.RequireAuthorization(policy);

        group.MapGet("online", async (string? after, int? take, IPresenceTracker presence, CancellationToken ct)
            => Results.Ok(await presence.GetOnlineUsersAsync(after, Math.Clamp(take ?? 100, 1, IPresenceTracker.MaxPageSize), ct).ConfigureAwait(false)))
            .WithName("GetOnlineUsers").Produces<OnlineUsersPage>();
        group.MapGet("online/count", async (IPresenceTracker presence, CancellationToken ct)
            => Results.Ok(new OnlineCountDto(await presence.CountOnlineAsync(ct).ConfigureAwait(false))))
            .WithName("GetOnlineCount").Produces<OnlineCountDto>();
        return group;
    }
}

/// <summary>프레즌스 API 주소 (클라이언트 SDK 와 같은 값).</summary>
public static class PresenceRoutes
{
    public const string Prefix = "api/presence";
}
