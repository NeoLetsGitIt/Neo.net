using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World;

/// <summary>
/// 존 서버 연결 관리: TCP(Kestrel 연결 처리기) · WebSocket 연결을 세션으로 감싸 돌리고, 받은 메시지를 처리기에 넘긴다.
/// </summary>
public sealed partial class WorldServer
{
    private readonly ConcurrentDictionary<long, WorldSession> _sessions = new();
    private readonly IWorldMessageHandler _handler;
    private readonly ILogger<WorldServer> _logger;
    private readonly CancellationToken _stopping;

    public WorldServer(IOptions<WorldOptions> options, IWorldMessageHandler handler, ILogger<WorldServer> logger, IHostApplicationLifetime lifetime, WorldMetrics metrics)
    {
        Options = options.Value;
        Options.Validate();
        _handler = handler;
        _logger = logger;
        _stopping = lifetime.ApplicationStopping;
        Metrics = metrics;
    }

    public WorldOptions Options { get; }

    /// <summary>지금 연결된 세션 수.</summary>
    public int SessionCount => _sessions.Count;

    /// <summary>지금 연결된 세션.</summary>
    public IEnumerable<IWorldSession> Sessions => _sessions.Values;

    internal WorldMetrics Metrics { get; }

    /// <summary>세션이 끊겼다 (세션 ID).</summary>
    internal event Action<long>? SessionClosed;

    public bool TryGetSession(long id, out IWorldSession? session)
    {
        var found = _sessions.TryGetValue(id, out var s);
        session = s;
        return found;
    }

    /// <summary>원시 TCP 연결 (Kestrel 연결 처리기에서).</summary>
    internal Task RunTcpAsync(ConnectionContext connection)
    {
        var session = new TcpWorldSession(this, connection);
        return session.RunAsync(connection.Transport.Input, _stopping);
    }

    /// <summary>WebSocket 연결 (<c>Neo:World:WebSocketPath</c>).</summary>
    internal async Task RunWebSocketAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync(new WebSocketAcceptContext { DangerousEnableCompression = false });
        var session = new WebSocketWorldSession(this, socket, context.Connection.RemoteIpAddress is { } ip ? new System.Net.IPEndPoint(ip, context.Connection.RemotePort) : null);
        await session.RunAsync(context.RequestAborted);
    }

    internal void OnConnected(WorldSession session)
    {
        _sessions[session.Id] = session;
        Metrics.Connected(session.Transport);
        LogConnected(session.Id, session.Transport, session.RemoteEndPoint?.ToString());
        _handler.OnConnected(session);
    }

    internal void OnDisconnected(WorldSession session, WorldDisconnectReason reason)
    {
        if (!_sessions.TryRemove(session.Id, out _))
        {
            return;
        }

        Metrics.Disconnected(session.Transport, reason);
        SessionClosed?.Invoke(session.Id);
        LogDisconnected(session.Id, reason);
        try
        {
            _handler.OnDisconnected(session, reason);
        }
        catch (Exception ex)
        {
            LogHandlerFailed(ex, session.Id, 0);
        }
    }

    internal void Dispatch(WorldSession session, ushort messageId, ref WorldReader body)
    {
        if (messageId == WorldMessageIds.Ping)
        {
            session.ReplyPong(ref body);
            return;
        }

        _handler.OnMessage(session, messageId, ref body);
    }

    internal void HandlerFailed(WorldSession session, ushort messageId, Exception ex) => LogHandlerFailed(ex, session.Id, messageId);

    [LoggerMessage(1, LogLevel.Debug, "월드 세션 {SessionId} 연결 ({Transport}, {Remote})")]
    private partial void LogConnected(long sessionId, string transport, string? remote);

    [LoggerMessage(2, LogLevel.Debug, "월드 세션 {SessionId} 끊김: {Reason}")]
    private partial void LogDisconnected(long sessionId, WorldDisconnectReason reason);

    [LoggerMessage(3, LogLevel.Error, "월드 세션 {SessionId} 메시지 0x{MessageId:X4} 처리 중 예외 — 연결을 끊습니다")]
    private partial void LogHandlerFailed(Exception ex, long sessionId, ushort messageId);
}

/// <summary>존 서버 지표 (OpenTelemetry 미터 <c>Neo.World</c> — Neo.Observability 의 AddMeter 로 내보낸다).</summary>
public sealed class WorldMetrics : IDisposable
{
    public const string MeterName = "Neo.World";

    private readonly Meter _meter;
    private readonly UpDownCounter<long> _sessions;
    private readonly Counter<long> _bytesReceived;
    private readonly Counter<long> _bytesSent;
    private readonly Counter<long> _messagesReceived;
    private readonly Counter<long> _dropped;
    private readonly Counter<long> _disconnects;

    public WorldMetrics(IMeterFactory factory)
    {
        _meter = factory.Create(MeterName);
        _sessions = _meter.CreateUpDownCounter<long>("neo.world.sessions", description: "연결된 월드 세션 수");
        _bytesReceived = _meter.CreateCounter<long>("neo.world.received", "By", "받은 바이트");
        _bytesSent = _meter.CreateCounter<long>("neo.world.sent", "By", "보낸 바이트");
        _messagesReceived = _meter.CreateCounter<long>("neo.world.messages", description: "받은 메시지 수");
        _dropped = _meter.CreateCounter<long>("neo.world.rate_limited", description: "속도 제한으로 버린 메시지 수");
        _disconnects = _meter.CreateCounter<long>("neo.world.disconnects", description: "끊긴 세션 수 (reason)");
    }

    internal void Connected(string transport) => _sessions.Add(1, new KeyValuePair<string, object?>("transport", transport));

    internal void Disconnected(string transport, WorldDisconnectReason reason)
    {
        _sessions.Add(-1, new KeyValuePair<string, object?>("transport", transport));
        _disconnects.Add(1, new KeyValuePair<string, object?>("reason", reason.ToString()));
    }

    internal void Received(int bytes)
    {
        _bytesReceived.Add(bytes);
        _messagesReceived.Add(1);
    }

    internal void Sent(int bytes) => _bytesSent.Add(bytes);

    internal void Dropped() => _dropped.Add(1);

    // ── UDP 이동 채널 (§4.3) ──
    private Counter<long>? _udpReceived;
    private Counter<long>? _udpSent;
    private Counter<long>? _udpDropped;

    internal void UdpReceived(int bytes)
    {
        _udpReceived ??= _meter.CreateCounter<long>("neo.world.udp.received", description: "받은 UDP 데이터그램 수");
        _udpReceived.Add(1);
        _bytesReceived.Add(bytes);
    }

    internal void UdpSent(int bytes)
    {
        _udpSent ??= _meter.CreateCounter<long>("neo.world.udp.sent", description: "보낸 UDP 데이터그램 수");
        _udpSent.Add(1);
        _bytesSent.Add(bytes);
    }

    internal void UdpDropped(Neo.World.Udp.UdpReceiveResult reason) => UdpDropped(reason switch
    {
        Neo.World.Udp.UdpReceiveResult.Malformed => "malformed",
        Neo.World.Udp.UdpReceiveResult.UnknownChannel => "unknown_channel",
        Neo.World.Udp.UdpReceiveResult.BadSignature => "bad_signature",
        Neo.World.Udp.UdpReceiveResult.Duplicate => "duplicate",
        _ => "rate_limited",
    });

    internal void UdpSendDropped() => UdpDropped("send");

    private void UdpDropped(string reason)
    {
        _udpDropped ??= _meter.CreateCounter<long>("neo.world.udp.dropped", description: "버린 UDP 데이터그램 수 (reason)");
        _udpDropped.Add(1, new KeyValuePair<string, object?>("reason", reason));
    }

    // ── 존 (M2) ── 태그는 존마다 한 번 만든 것을 재사용한다 (기록할 때 할당 없음)
    private Histogram<double>? _tickDuration;
    private Counter<long>? _tickOverruns;
    private Counter<long>? _zoneSent;

    internal void TickDuration(Zone zone, double milliseconds)
    {
        _tickDuration ??= _meter.CreateHistogram<double>("neo.world.tick.duration", "ms", "존 틱 처리 시간");
        _tickDuration.Record(milliseconds, ZoneTag(zone));
    }

    internal void TickOverrun(Zone zone)
    {
        _tickOverruns ??= _meter.CreateCounter<long>("neo.world.tick.overruns", description: "예정 시각보다 한 간격 넘게 밀린 틱");
        _tickOverruns.Add(1, ZoneTag(zone));
    }

    internal void ZoneSent(Zone zone, long bytes)
    {
        _zoneSent ??= _meter.CreateCounter<long>("neo.world.zone.sent", "By", "존이 틱마다 보낸 바이트 (AOI · 이동 확인)");
        if (bytes > 0)
        {
            _zoneSent.Add(bytes, ZoneTag(zone));
        }
    }

    /// <summary>존별 엔터티 · 플레이어 수 (수집할 때만 계산).</summary>
    internal void ObserveZones(WorldZones zones)
    {
        _meter.CreateObservableGauge("neo.world.zone.entities", () => zones.Zones.Select(z => new Measurement<int>(z.EntityCount, ZoneTag(z))), description: "존별 엔터티 수");
        _meter.CreateObservableGauge("neo.world.zone.players", () => zones.Zones.Select(z => new Measurement<int>(z.PlayerCount, ZoneTag(z))), description: "존별 플레이어 수");
    }

    private readonly ConcurrentDictionary<ZoneId, KeyValuePair<string, object?>> _zoneTags = new();

    private KeyValuePair<string, object?> ZoneTag(Zone zone) =>
        _zoneTags.TryGetValue(zone.Id, out var tag) ? tag : _zoneTags.GetOrAdd(zone.Id, id => new("zone", id.ToString()));

    public void Dispose() => _meter.Dispose();
}

/// <summary>Kestrel 연결 처리기 — 원시 TCP 를 월드 세션으로 (IOCP / epoll 위의 Kestrel 소켓 전송, 버퍼는 메모리 풀).</summary>
public sealed class WorldConnectionHandler(WorldServer server) : ConnectionHandler
{
    public override Task OnConnectedAsync(ConnectionContext connection) => server.RunTcpAsync(connection);
}
