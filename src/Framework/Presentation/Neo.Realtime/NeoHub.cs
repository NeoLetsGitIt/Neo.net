using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Infrastructure.Realtime;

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
    /// <summary>중복 접속으로 끊긴다. 인자: <see cref="KickedMessage"/>. 클라이언트는 자동 재연결하지 않는다.</summary>
    public const string Kicked = "neo.kicked";
}

/// <summary><see cref="NeoRealtimeMethods.Kicked"/> 의 인자. Reason: "duplicate" (다른 연결이 들어옴).</summary>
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

    public NeoHubFilter(NeoRealtimeOptions options, NeoConnectionRegistry registry, ILogger<NeoHubFilter> logger)
    {
        _options = options;
        _registry = registry;
        _logger = logger;
    }

    public ValueTask<object?> InvokeMethodAsync(HubInvocationContext invocationContext, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        (invocationContext.Hub as NeoHub)?.Attach(invocationContext.ServiceProvider);
        return next(invocationContext);
    }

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
            var cameOnline = await presence.ConnectedAsync(userId, context.Context.ConnectionId).ConfigureAwait(false);

            if (_options.DuplicateConnections == DuplicateConnectionPolicy.KickPrevious)
                await KickPreviousAsync(hub, presence, userId, context.Context.ConnectionId).ConfigureAwait(false);
            else if (cameOnline)
                await hub.OnPresenceChangedAsync(userId, online: true).ConfigureAwait(false);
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
                await hub.OnPresenceChangedAsync(userId, online: false).ConfigureAwait(false);
        }

        await next(context, exception).ConfigureAwait(false);
    }

    private async Task KickPreviousAsync(NeoHub hub, IPresenceTracker presence, string userId, string connectionId)
    {
        var previous = (await presence.GetConnectionsAsync(userId).ConfigureAwait(false)).Where(c => c != connectionId).ToList();
        if (previous.Count == 0)
        {
            await hub.OnPresenceChangedAsync(userId, online: true).ConfigureAwait(false);
            return;
        }

        _logger.LogInformation("중복 접속 — 이전 연결 {Count}개 종료: {UserId}", previous.Count, userId);

        // 메시지는 백플레인을 타고 다른 서버의 연결에도 간다 (클라이언트 SDK 가 받고 스스로 끊는다)
        await hub.Clients.Clients(previous).SendAsync(NeoRealtimeMethods.Kicked, new KickedMessage("duplicate")).ConfigureAwait(false);
        foreach (var id in previous) await presence.DisconnectedAsync(userId, id).ConfigureAwait(false);

        // 이 서버의 연결은 메시지가 닿을 시간을 준 뒤 서버가 끊는다
        _ = Task.Delay(KickGrace).ContinueWith(_ =>
        {
            foreach (var id in previous) _registry.Abort(id);
        }, TaskScheduler.Default);
    }
}
