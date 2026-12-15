using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Realtime;
using Neo.Web.Security;

namespace Neo.Realtime;

/// <summary>같은 사용자가 다른 기기·탭으로 또 접속했을 때.</summary>
public enum DuplicateConnectionPolicy
{
    /// <summary>모두 허용 (여러 기기 동시 접속).</summary>
    Allow = 0,

    /// <summary>이전 연결에 <see cref="NeoRealtimeMethods.Kicked"/> 를 보내고 끊는다 (게임의 "다른 기기에서 로그인").</summary>
    KickPrevious = 1,
}

/// <summary>프레임워크가 클라이언트로 보내는 메시지 이름 (클라이언트 SDK Neo.Client.Realtime 과 같은 값).</summary>
public static class NeoRealtimeMethods
{
    /// <summary>서버가 연결을 끊는다 (중복 접속 · 제재). 인자: <see cref="KickedMessage"/>. 클라이언트는 자동 재연결하지 않는다.</summary>
    public const string Kicked = "neo.kicked";

    /// <summary>사용자가 접속했거나 나갔다 (사람 단위). 인자: <see cref="PresenceChangedMessage"/>. Neo:Realtime:PresenceEvents 를 켜면 모든 클라이언트에 보낸다.</summary>
    public const string PresenceChanged = "neo.presence";
}

/// <summary><see cref="KickedMessage.Reason"/> 값.</summary>
public static class KickReasons
{
    /// <summary>같은 사용자의 다른 연결이 들어왔다 (<see cref="DuplicateConnectionPolicy.KickPrevious"/>).</summary>
    public const string Duplicate = "duplicate";

    /// <summary>계정이 제재됐다 (Neo.Identity 제재 · <see cref="IUserAccessGuard"/>).</summary>
    public const string Sanctioned = "sanctioned";
}

/// <summary><see cref="NeoRealtimeMethods.Kicked"/> 의 인자. Reason: <see cref="KickReasons"/> ("duplicate" · "sanctioned" …).</summary>
public sealed record KickedMessage(string Reason);

/// <summary>
/// Neo 허브 기반 클래스. 상속만 하면 연결·해제 때 프레즌스(<see cref="IPresenceTracker"/>)가 기록되고
/// 중복 접속 정책(<see cref="NeoRealtimeOptions.DuplicateConnections"/>)이 적용된다 (<see cref="NeoHubFilter"/> 가 처리 — 생성자 인자를 요구하지 않는다).
/// 사용자 ID 는 <see cref="HubCallerContext.UserIdentifier"/> (JWT·쿠키의 NameIdentifier 클레임).
/// </summary>
public abstract class NeoHub : Hub
{
    /// <summary>호출마다 필터가 넣어 주는 서비스 공급자 (연결 스코프).</summary>
    protected IServiceProvider Services { get; private set; } = null!;

    internal void Attach(IServiceProvider services) => Services = services;

    protected IPresenceTracker Presence => Services.GetRequiredService<IPresenceTracker>();

    /// <summary>현재 연결의 사용자 ID (인증 안 된 연결이면 null).</summary>
    protected string? UserId => Context.UserIdentifier;

    /// <summary>사용자가 처음 접속(true)하거나 마지막 연결이 끊겼을(false) 때. 친구 목록 알림 등에 쓴다.</summary>
    protected internal virtual Task OnPresenceChangedAsync(string userId, bool online) => Task.CompletedTask;
}

/// <summary>이 서버에 붙어 있는 연결 (중복 접속 시 이전 연결을 끊는 데 쓴다 — 다른 서버의 연결은 메시지를 받고 클라이언트가 스스로 끊는다).</summary>
public sealed class NeoConnectionRegistry
{
    private readonly ConcurrentDictionary<string, HubCallerContext> _local = new(StringComparer.Ordinal);

    public int Count => _local.Count;

    /// <summary>이 서버에 붙은 로그인 사용자의 연결 (프레즌스 임대 갱신).</summary>
    public IReadOnlyCollection<PresenceConnection> Snapshot()
        => _local.Values.Where(c => c.UserIdentifier is not null).Select(c => new PresenceConnection(c.UserIdentifier!, c.ConnectionId)).ToArray();

    internal void Add(HubCallerContext context) => _local[context.ConnectionId] = context;

    internal void Remove(string connectionId) => _local.TryRemove(connectionId, out _);

    /// <summary>이 서버에 있는 연결이면 끊고 true.</summary>
    public bool Abort(string connectionId)
    {
        if (!_local.TryRemove(connectionId, out var context)) return false;
        context.Abort();
        return true;
    }
}

/// <summary>
/// <see cref="NeoHub"/> 의 연결 수명 처리: 서비스 공급자 연결, 프레즌스 기록, 중복 접속 정책.
/// AddNeoRealtime 이 전역 허브 필터로 등록한다 (NeoHub 가 아닌 허브는 그대로 지나간다).
/// </summary>
public sealed class NeoHubFilter : IHubFilter
{
    /// <summary>끊기 전에 neo.kicked 메시지가 클라이언트에 닿을 시간.</summary>
    internal static TimeSpan KickGrace { get; set; } = TimeSpan.FromMilliseconds(500);

    private readonly NeoRealtimeOptions _options;
    private readonly NeoConnectionRegistry _registry;
    private readonly ILogger<NeoHubFilter> _logger;
    private readonly PresenceChangeDispatcher? _presenceChanges;

    public NeoHubFilter(NeoRealtimeOptions options, NeoConnectionRegistry registry, ILogger<NeoHubFilter> logger)
        : this(options, registry, logger, null)
    {
    }

    [ActivatorUtilitiesConstructor]
    public NeoHubFilter(NeoRealtimeOptions options, NeoConnectionRegistry registry, ILogger<NeoHubFilter> logger, PresenceChangeDispatcher? presenceChanges)
    {
        _options = options;
        _registry = registry;
        _logger = logger;
        _presenceChanges = presenceChanges;
    }

    private async Task PresenceChangedAsync(NeoHub hub, string userId, bool online)
    {
        await hub.OnPresenceChangedAsync(userId, online).ConfigureAwait(false);
        if (_presenceChanges is not null) await _presenceChanges.DispatchAsync(userId, online).ConfigureAwait(false);
    }

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (invocationContext.Hub is NeoHub hub)
        {
            hub.Attach(invocationContext.ServiceProvider);

            // 다른 서버에서 제재된 사용자의 연결은 이 서버가 끊을 수 없다 — 호출마다 가드를 확인해 막는다 (켰을 때만)
            if (_options.CheckAccessOnInvoke && invocationContext.Context.UserIdentifier is { } userId
                && await UserAccessGuards.CheckAsync(invocationContext.ServiceProvider, userId).ConfigureAwait(false) is { } error)
            {
                _logger.LogInformation("접근이 막힌 사용자의 허브 호출 — 연결 종료: {UserId} ({Code})", userId, error.Code);
                await invocationContext.Hub.Clients.Caller.SendAsync(NeoRealtimeMethods.Kicked, new KickedMessage(KickReasonOf(error.Code))).ConfigureAwait(false);
                AbortLater([invocationContext.Context.ConnectionId]);
                throw new HubException(error.Message);
            }
        }

        return await next(invocationContext).ConfigureAwait(false);
    }

    internal static string KickReasonOf(string code) => code == "account.sanctioned" ? KickReasons.Sanctioned : code;

    /// <summary>이 서버의 연결을 kicked 메시지가 닿을 시간을 준 뒤 끊는다.</summary>
    internal void AbortLater(IReadOnlyCollection<string> connectionIds)
        => _ = Task.Delay(KickGrace).ContinueWith(_ =>
        {
            foreach (var id in connectionIds) _registry.Abort(id);
        }, TaskScheduler.Default);

    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        if (context.Hub is not NeoHub hub)
        {
            await next(context).ConfigureAwait(false);
            return;
        }

        hub.Attach(context.ServiceProvider);
        _registry.Add(context.Context);

        var userId = context.Context.UserIdentifier;
        if (userId is not null)
        {
            var presence = context.ServiceProvider.GetRequiredService<IPresenceTracker>();
            if (_options.DuplicateConnections == DuplicateConnectionPolicy.KickPrevious)
                await KickPreviousAsync(hub, presence, userId, context.Context.ConnectionId).ConfigureAwait(false);
            else if (await presence.ConnectedAsync(userId, context.Context.ConnectionId).ConfigureAwait(false))
                await PresenceChangedAsync(hub, userId, online: true).ConfigureAwait(false);
        }

        await next(context).ConfigureAwait(false);
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        if (context.Hub is not NeoHub hub)
        {
            await next(context, exception).ConfigureAwait(false);
            return;
        }

        hub.Attach(context.ServiceProvider);
        _registry.Remove(context.Context.ConnectionId);

        var userId = context.Context.UserIdentifier;
        if (userId is not null)
        {
            var presence = context.ServiceProvider.GetRequiredService<IPresenceTracker>();
            if (await presence.DisconnectedAsync(userId, context.Context.ConnectionId).ConfigureAwait(false))
                await PresenceChangedAsync(hub, userId, online: false).ConfigureAwait(false);
        }

        await next(context, exception).ConfigureAwait(false);
    }

    private async Task KickPreviousAsync(NeoHub hub, IPresenceTracker presence, string userId, string connectionId)
    {
        // 기록 · 조회 · 지우기를 한 번에 — 따로 하면 거의 동시에 들어온 연결들이 서로를 이전 연결로 보고 모두 쫓겨났다.
        // 서버의 접속 등록은 클라이언트 핸드셰이크 뒤에 돌므로, "마지막"은 서버에 마지막으로 등록된 연결이다.
        var previous = await presence.ReplaceConnectionsAsync(userId, connectionId).ConfigureAwait(false);
        if (previous.Count == 0)
        {
            await PresenceChangedAsync(hub, userId, online: true).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("중복 접속 — 이전 연결 {Count}개 종료: {UserId}", previous.Count, userId);

        // 메시지는 백플레인을 타고 다른 서버의 연결에도 간다 (클라이언트 SDK 가 받고 스스로 끊는다)
        await hub.Clients.Clients(previous).SendAsync(NeoRealtimeMethods.Kicked, new KickedMessage(KickReasons.Duplicate)).ConfigureAwait(false);

        // 이 서버의 연결은 메시지가 닿을 시간을 준 뒤 서버가 끊는다
        AbortLater(previous);
    }
}

/// <summary>
/// <see cref="IRealtimeConnectionManager"/> 의 SignalR 구현: 사용자의 모든 연결에 neo.kicked(reason) 를 보내고(백플레인으로 다른 서버의 연결에도),
/// 이 서버의 연결은 잠시 뒤 끊는다. 다른 서버의 연결은 클라이언트 SDK 가 메시지를 받고 스스로 끊는다
/// (SDK 를 고친 클라이언트까지 막으려면 <see cref="NeoRealtimeOptions.CheckAccessOnInvoke"/>).
/// </summary>
public sealed class SignalRConnectionManager<THub> : IRealtimeConnectionManager where THub : Hub
{
    private readonly IHubContext<THub> _hub;
    private readonly IPresenceTracker _presence;
    private readonly NeoHubFilter _filter;
    private readonly ILogger<SignalRConnectionManager<THub>> _logger;

    public SignalRConnectionManager(IHubContext<THub> hub, IPresenceTracker presence, NeoHubFilter filter, ILogger<SignalRConnectionManager<THub>> logger)
    {
        _hub = hub;
        _presence = presence;
        _filter = filter;
        _logger = logger;
    }

    public async Task DisconnectUserAsync(string userId, string reason, CancellationToken cancellationToken = default)
    {
        var connections = await _presence.GetConnectionsAsync(userId, cancellationToken).ConfigureAwait(false);
        await _hub.Clients.User(userId).SendAsync(NeoRealtimeMethods.Kicked, new KickedMessage(reason), cancellationToken).ConfigureAwait(false);
        if (connections.Count == 0) return;

        _logger.LogInformation("사용자 연결 {Count}개 종료 ({Reason}): {UserId}", connections.Count, reason, userId);
        _filter.AbortLater(connections);
    }
}
