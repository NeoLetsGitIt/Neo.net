using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Neo.World.Characters;
using Neo.World.Protocol;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>
/// 존 서버의 콘텐츠 기능 하나 (우편 · 거래 · 길드 …). 입장 호스트(<see cref="WorldEntryHost"/>)는 누가 어디 있는지만 맡고,
/// 기능은 여기 있는 때에 불려 자기 일을 한다. 게임도 자기 콘텐츠를 같은 방법으로 붙인다: <c>AddNeoWorld(...).AddEntry().AddFeature&lt;MyFeature&gt;()</c>.
/// <list type="bullet">
/// <item>받을 패킷 · 서버 간 메시지는 <see cref="Register"/> 에서 연결한다</item>
/// <item>플레이어마다 드는 상태는 <see cref="WorldPlayer.State{T}"/> 에 둔다 (플레이어가 이 서버를 떠나면 함께 사라진다)</item>
/// <item>다른 기능이 필요하면 생성자로 받는다 (예: <c>WorldInventory</c>)</item>
/// </list>
/// 불리는 순서는 등록한 순서. 한 기능의 예외는 기록만 하고 다른 기능 · 입장을 막지 않는다.
/// </summary>
/// <example>
/// <code>
/// public sealed class Fishing(WorldFeatureContext context, WorldInventory inventory, ILogger&lt;Fishing&gt; logger) : WorldFeature(context, logger)
/// {
///     protected override void Register(WorldFeatureRegistry registry) =&gt; registry.On&lt;CastRod&gt;((player, cast) =&gt; { ... });
/// }
/// </code>
/// </example>
public abstract class WorldFeature(WorldFeatureContext context, ILogger logger)
{
    /// <summary>이 서버에 있는 플레이어들 · 보내기 · 거리.</summary>
    protected WorldPlayers Players { get; } = context.Players;

    protected WorldOptions Options { get; } = context.Options;

    protected WorldCombatOptions Combat => Options.Combat;

    protected TimeProvider Time { get; } = context.Time;

    /// <summary>저장 · 원장 (<c>AddPersistence</c> 를 안 했으면 null).</summary>
    protected WorldPersistence? Persistence { get; } = context.Persistence;

    protected ILogger Logger { get; } = logger;

    protected string ServerId => Players.ServerId;

    /// <summary>받을 패킷 · 서버 간 메시지를 연결한다 (서버를 띄울 때 한 번).</summary>
    protected internal virtual void Register(WorldFeatureRegistry registry)
    {
    }

    /// <summary>서버가 도는 동안의 뒤 작업 (만료 처리 · 정산 등). <paramref name="stopping"/> 이 취소되면 끝낸다.</summary>
    protected internal virtual Task RunAsync(CancellationToken stopping) => Task.CompletedTask;

    /// <summary>들어왔다 (새 입장 · 다른 서버에서 옮겨 옴). 가방은 아직 읽는 중이다. 기다리는 일은 따로 돌린다.</summary>
    protected internal virtual void OnEntered(WorldPlayer player)
    {
    }

    /// <summary>재접속 유예 안에 같은 캐릭터로 다시 붙었다 — 새 세션에 상태를 다시 보낸다.</summary>
    protected internal virtual void OnReattached(WorldPlayer player)
    {
    }

    /// <summary>캐릭터 · 가방을 읽었다 (입장 · 재접속 뒤, 저장을 안 켰으면 바로). 목록 · 진행을 보낼 때. 가방을 못 읽었으면 불리지 않는다.</summary>
    protected internal virtual Task OnReadyAsync(WorldPlayer player) => Task.CompletedTask;

    /// <summary>같은 서버의 다른 존에 들어갔다 (출구 · 인스턴스 · 되돌림) — 존에 건 것(능력치 등)을 다시 건다. 심리스 경계는 존이 옮겨 준다.</summary>
    protected internal virtual void OnZoneChanged(WorldPlayer player)
    {
    }

    /// <summary>자리를 뜬다 (끊김 · 존 이동 · 퇴장). 한 자리에 있어야 하는 일(거래)을 닫는다. 여러 번 불릴 수 있고, 이 뒤에 재접속할 수도 있다.</summary>
    protected internal virtual void OnLeaving(WorldPlayer player)
    {
    }

    /// <summary>월드에서 나갔다 (유예 끝 · 제재 — 다른 서버로 옮긴 것은 아니다). 저장과 잠금 해제는 끝났다.</summary>
    protected internal virtual Task OnLogoutAsync(WorldPlayer player) => Task.CompletedTask;

    /// <summary>주기 작업 (<see cref="WorldEntryOptions.RefreshInterval"/> 마다) — 오래된 기록을 치운다. 디렉터리 갱신과 같은 루프라 오래 걸리면 안 된다.</summary>
    protected internal virtual void Housekeep()
    {
    }
}

/// <summary>기능이 함께 쓰는 것 (<see cref="WorldFeature"/> 의 생성자로 넘긴다).</summary>
public sealed class WorldFeatureContext(WorldPlayers players, IOptions<WorldOptions> options, TimeProvider time, WorldPersistence? persistence = null)
{
    public WorldPlayers Players { get; } = players;

    public WorldOptions Options { get; } = options.Value;

    public TimeProvider Time { get; } = time;

    public WorldPersistence? Persistence { get; } = persistence;
}

/// <summary>패킷 · 서버 간 메시지 → 기능의 처리기.</summary>
public sealed class WorldFeatureRegistry
{
    private delegate void PacketHandler(IWorldSession session, ref WorldReader body);

    private readonly Dictionary<ushort, PacketHandler> _packets = [];
    private readonly Dictionary<WorldBusMessageKind, (Func<WorldBusMessage, Task> Handler, bool Background)> _bus = [];
    private readonly Dictionary<string, (Func<WorldBusMessage, Task> Handler, bool Background)> _topics = new(StringComparer.Ordinal);
    private readonly WorldPlayers _players;

    internal WorldFeatureRegistry(WorldPlayers players) => _players = players;

    /// <summary>이 패킷을 받는다. I/O 스레드에서 불리므로 기다리지 않는다. 입장하지 않은 세션의 것은 버린다.</summary>
    public void On<T>(Action<WorldPlayer, T> handler) where T : class, IWorldMessage, new()
        => OnSession<T>((session, message) =>
        {
            if (_players.TryGetBySession(session.Id, out var player))
            {
                handler(player, message);
            }
        });

    /// <summary><see cref="On{T}"/> 와 같지만 입장하지 않은 세션(개발용 티켓)의 것도 받는다.</summary>
    public void OnSession<T>(Action<IWorldSession, T> handler) where T : class, IWorldMessage, new()
    {
        var id = new T().MessageId;
        if (!_packets.TryAdd(id, Handle))
        {
            throw new InvalidOperationException($"패킷 {typeof(T).Name}(0x{id:X4}) 을 받는 기능이 이미 있습니다.");
        }

        void Handle(IWorldSession session, ref WorldReader body)
        {
            var message = new T();
            message.Read(ref body);
            handler(session, message);
        }
    }

    /// <summary>
    /// 이 이름(<see cref="WorldBusMessage.Topic"/>)의 서버 간 메시지를 받는다 — 게임의 기능용. 보내기는 <see cref="IWorldBus"/> · <see cref="WorldUserRouter"/> 로,
    /// <see cref="WorldBusMessageKind.Feature"/> 에 같은 이름을 적는다. <paramref name="background"/> 는 <see cref="IWorldBus.SubscribeAsync"/> 의 차례를 막지 않게 따로 돌린다 (DB 등을 기다릴 때).
    /// </summary>
    public void OnBus(string topic, Func<WorldBusMessage, Task> handler, bool background = false)
    {
        if (!_topics.TryAdd(topic, (handler, background)))
        {
            throw new InvalidOperationException($"서버 간 메시지 '{topic}' 을 받는 기능이 이미 있습니다.");
        }
    }

    internal void OnBus(WorldBusMessageKind kind, Func<WorldBusMessage, Task> handler, bool background = false) => _bus.Add(kind, (handler, background));

    internal void OnBus(WorldBusMessageKind kind, Action<WorldBusMessage> handler) => OnBus(kind, message =>
    {
        handler(message);
        return Task.CompletedTask;
    });

    internal bool TryDispatch(IWorldSession session, ushort messageId, ref WorldReader body)
    {
        if (!_packets.TryGetValue(messageId, out var handler))
        {
            return false;
        }

        handler(session, ref body);
        return true;
    }

    internal bool TryGetBus(WorldBusMessage message, [NotNullWhen(true)] out Func<WorldBusMessage, Task>? handler, out bool background)
    {
        var found = message.Kind == WorldBusMessageKind.Feature ? _topics.TryGetValue(message.Topic ?? "", out var entry) : _bus.TryGetValue(message.Kind, out entry);
        (handler, background) = entry;
        return found;
    }
}
