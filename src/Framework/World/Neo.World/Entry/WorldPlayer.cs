using System.Collections.Concurrent;
using Neo.World.Characters;
using Neo.World.Zones;

namespace Neo.World.Entry;

/// <summary>이 서버에 있는 월드 세션 하나 (한 계정의 한 캐릭터).</summary>
public sealed class WorldPlayer
{
    private readonly ConcurrentDictionary<Type, object> _states = new();
    private volatile WorldEntryHost.Crossing? _crossing;
    private volatile bool _handingOver;

    internal WorldPlayer(string userId, string characterId, string sessionToken, IWorldSession session, ZoneId zone)
    {
        UserId = userId;
        CharacterId = characterId;
        SessionToken = sessionToken;
        Session = session;
        Zone = zone;
    }

    public string UserId { get; }

    public string CharacterId { get; }

    /// <summary>지금 세션 — 재접속하면 바뀌고, 유예 중에는 받는 이가 없는 자리 표시다. 보내기는 <see cref="WorldPlayers.Send"/> 로.</summary>
    public IWorldSession Session { get; internal set; }

    public ZoneId Zone { get; internal set; }

    /// <summary>읽어 온 캐릭터 (저장을 켰을 때).</summary>
    public WorldCharacterState? Character { get; internal set; }

    /// <summary>채팅에 쓰는 이름 — 읽어 온 캐릭터 · 티켓의 이름, 둘 다 없으면 캐릭터 ID.</summary>
    public string ChatName => Character?.Name ?? Name ?? CharacterId;

    /// <summary>끊긴 채 유예 중이면 끝나는 시각.</summary>
    public DateTimeOffset? DetachedUntil { get; internal set; }

    /// <summary>기능이 플레이어마다 드는 상태 — 처음 부를 때 만든다. 여러 스레드가 함께 쓰므로 안의 것은 기능이 지킨다.</summary>
    public T State<T>() where T : class, new() => (T)_states.GetOrAdd(typeof(T), static _ => new T());

    /// <summary>세션 잠금의 세션 ID (재접속해도 같다).</summary>
    internal string SessionToken { get; }

    /// <summary>티켓에 실려 온 캐릭터 이름.</summary>
    internal string? Name { get; init; }

    /// <summary>심리스 경계: 다른 서버의 이웃 존에 미리 붙는 중이면 (§13).</summary>
    internal WorldEntryHost.Crossing? Crossing { get => _crossing; set => _crossing = value; }

    /// <summary>이 서버의 존은 이미 놓았고 다른 서버에 넘기는 중.</summary>
    internal bool HandingOver { get => _handingOver; set => _handingOver = value; }

    internal WorldSessionLease Lease(string serverId) => new()
    {
        UserId = UserId,
        ServerId = serverId,
        SessionId = SessionToken,
        CharacterId = CharacterId,
        MapId = Zone.MapId,
        Channel = Zone.Channel,
        Instance = Zone.Instance,
        Detached = DetachedUntil is not null,
    };
}
