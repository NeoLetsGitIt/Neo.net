using System.Collections.Concurrent;
using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>경계 프레임에 실리는 엔터티 하나 (좌표는 대륙 좌표) — 이웃 존이 유령으로 둔다.</summary>
internal struct BorderEntity
{
    public uint Id;
    public EntityKind Kind;
    public float X;
    public float Z;
    public byte Yaw;
    public byte Anim;
    public int Hp;
    public int MaxHp;
    public int Defense;
    public BorderEntityFlags Flags;
    public ushort InfoVersion;
    public EntityInfo Info;

    /// <summary>파티 (AOI 우선순위 · 경험치 나누기).</summary>
    public PartyLink? Party;

    /// <summary>같은 서버의 플레이어면 세션 ID (경계 너머 파티원과 경험치를 나눌 때). 다른 서버면 0.</summary>
    public long SessionId;
}

[Flags]
internal enum BorderEntityFlags : byte
{
    None = 0,
    Dead = 1,

    /// <summary>자리로 돌아가는 몬스터 — 때릴 수 없다.</summary>
    Invulnerable = 2,

    /// <summary>(다른 서버) 겉모습을 싣지 않았다 — 앞에 보낸 것과 같다.</summary>
    NoInfo = 4,

    /// <summary>(다른 서버) 파티 번호가 있다.</summary>
    HasParty = 8,
}

/// <summary>한 틱의 경계 엔터티 목록 (버퍼를 다시 쓴다).</summary>
internal sealed class BorderFrame
{
    public BorderEntity[] Items = new BorderEntity[64];

    public int Count;

    public ref BorderEntity Add()
    {
        if (Count == Items.Length)
        {
            Array.Resize(ref Items, Items.Length * 2);
        }

        return ref Items[Count++];
    }
}

internal enum BorderMessageKind : byte
{
    /// <summary>주인 존의 엔터티를 때렸다 (피해는 방어력까지 계산한 값).</summary>
    Damage = 1,

    /// <summary>전투 효과를 이쪽 시야에도.</summary>
    CombatEvent = 2,

    /// <summary>이쪽 플레이어가 이웃 존의 몬스터를 잡았다 — 보상을 준다.</summary>
    Killed = 3,

    /// <summary>주변 채팅을 이쪽 시야에도.</summary>
    Say = 4,

    /// <summary>플레이어를 넘긴다 (같은 서버).</summary>
    Handoff = 5,
}

/// <summary>존 사이의 일 하나 — 프레임과 달리 빠뜨리지 않고 차례대로 간다.</summary>
internal struct BorderMessage
{
    public BorderMessageKind Kind;
    public uint Source;
    public uint Target;

    /// <summary>스킬 ID · (Killed) 몬스터 종류.</summary>
    public ushort Skill;
    public int Amount;
    public byte Flags;
    public byte HpPct;

    /// <summary>존 사이를 다시 넘긴 횟수.</summary>
    public byte Hops;

    /// <summary>일어난 자리 (대륙 좌표).</summary>
    public float X;
    public float Z;
    public string? From;
    public string? Text;
    public PlayerHandoff? Player;
}

/// <summary>
/// 이웃 존 하나에서 오는 것: 최신 프레임(삼중 버퍼 — 쓰는 쪽도 읽는 쪽도 기다리지 않는다)과 차례대로 처리할 일.
/// 쓰는 스레드 하나(이웃 존 틱 또는 백플레인 받기), 읽는 스레드 하나(이 존의 틱).
/// </summary>
internal sealed class BorderInbox
{
    private const int Fresh = 4;
    private readonly BorderFrame[] _frames = [new(), new(), new()];
    private int _write;
    private int _shared = 1;
    private int _read = 2;

    public ConcurrentQueue<BorderMessage> Messages { get; } = new();

    /// <summary>쓰는 쪽: 비운 프레임을 받아 채운 뒤 <see cref="EndWrite"/>.</summary>
    public BorderFrame BeginWrite()
    {
        var frame = _frames[_write];
        frame.Count = 0;
        return frame;
    }

    public void EndWrite() => _write = Interlocked.Exchange(ref _shared, _write | Fresh) & 3;

    /// <summary>읽는 쪽: 지난번 뒤로 새 프레임이 있으면 준다 (다음 호출까지 쓸 수 있다).</summary>
    public bool TryRead(out BorderFrame frame)
    {
        if ((Volatile.Read(ref _shared) & Fresh) == 0)
        {
            frame = _frames[_read];
            return false;
        }

        _read = Interlocked.Exchange(ref _shared, _read) & 3;
        frame = _frames[_read];
        return true;
    }
}

/// <summary>이웃 존으로 보내는 길 (존 틱 스레드에서만 부른다).</summary>
internal interface IBorderPeer
{
    /// <summary>같은 서버의 이웃 존 (다른 서버면 null).</summary>
    Zone? Local { get; }

    BorderFrame BeginFrame();

    /// <summary>이번 틱의 프레임을 내보낸다 (그 앞에 보낸 일도 함께).</summary>
    void EndFrame(uint tick);

    void Send(in BorderMessage message);
}

/// <summary>같은 프로세스의 이웃 존: 상대의 받는 곳에 바로 쓴다.</summary>
internal sealed class LocalBorderPeer(Zone target, BorderInbox inbox) : IBorderPeer
{
    public Zone? Local => target;

    public BorderFrame BeginFrame() => inbox.BeginWrite();

    public void EndFrame(uint tick) => inbox.EndWrite();

    public void Send(in BorderMessage message) => inbox.Messages.Enqueue(message);
}

/// <summary>이웃 하나와 맞닿은 경계.</summary>
internal sealed class ZoneBorder(ContinentPlace neighbor, int index)
{
    public ContinentPlace Neighbor { get; } = neighbor;

    /// <summary>경계 순번 + 1 — <see cref="EntityStore.Ghost"/> 에 적는 값.</summary>
    public int Mark { get; } = index + 1;

    public BorderInbox Inbox { get; } = new();

    private IBorderPeer? _peer;

    /// <summary>보내는 길 — 이웃 존이 떠 있을 때만.</summary>
    public IBorderPeer? Peer { get => Volatile.Read(ref _peer); set => Volatile.Write(ref _peer, value); }

    /// <summary>이웃의 프레임이 오고 있다 (존 틱) — 아니면 경계는 벽이다.</summary>
    public bool Live;

    public uint LastFrameTick;

    // ── 다른 서버의 이웃 (받기 스레드만 쓴다) ──

    /// <summary>이웃 존이 마지막으로 보낸 틱 번호 (존 틱이 읽는다).</summary>
    public uint RemoteTick;

    public Dictionary<uint, (ushort Version, EntityInfo Info)> Infos { get; } = [];

    public Dictionary<long, PartyLink> Parties { get; } = [];
}

/// <summary>경계를 넘는 플레이어의 상태. 틱으로 재는 것은 남은 · 지난 틱 수로 옮긴다 (존마다 틱 번호가 다르다).</summary>
internal sealed class PlayerHandoff
{
    public uint Id { get; init; }

    public required IWorldSession Session { get; init; }

    /// <summary>대륙 좌표.</summary>
    public float X { get; init; }

    public float Z { get; init; }

    public byte Yaw { get; init; }

    public byte Anim { get; init; }

    public int Hp { get; init; }

    public int MaxHp { get; init; }

    public int SentHp { get; init; }

    public int Attack { get; init; }

    public int Defense { get; init; }

    public float MoveBudget { get; init; }

    public ushort LastSeq { get; init; }

    public uint TargetId { get; init; }

    public uint GlobalCooldown { get; init; }

    /// <summary>스킬마다 남은 틱 (스킬 순서는 대륙의 존이 모두 같다 — 설정이 하나).</summary>
    public uint[] Cooldowns { get; init; } = [];

    public uint SinceCombat { get; init; }

    public PartyLink? Party { get; init; }

    public EntityInfo Info { get; init; }

    public ushort InfoVersion { get; init; }

    public required AoiObserver Observer { get; init; }

    /// <summary>넘긴 존의 틱 — 관찰자의 틱 차이를 맞춘다.</summary>
    public uint Tick { get; init; }

    /// <summary>다른 서버에서 왔으면 떠나온 맵 (같은 서버면 0) — 새 연결이라 입장 응답부터 모두 새로 보낸다.</summary>
    public ushort FromMap { get; init; }

    /// <summary>클라이언트가 마지막으로 본 틱 (다른 서버에서 왔을 때).</summary>
    public uint ClientTick { get; init; }
}

/// <summary>다른 서버로 넘기는 플레이어 상태 (서버 간 메시지의 본문). <see cref="PlayerHandoff"/> 에서 세션 · 관찰자를 뺀 것.</summary>
internal sealed record PlayerHandoffState
{
    public uint Id { get; init; }

    public float X { get; init; }

    public float Z { get; init; }

    public byte Yaw { get; init; }

    public byte Anim { get; init; }

    public int Hp { get; init; }

    public int MaxHp { get; init; }

    public int Attack { get; init; }

    public int Defense { get; init; }

    public float MoveBudget { get; init; }

    public ushort LastSeq { get; init; }

    public uint TargetId { get; init; }

    public uint GlobalCooldown { get; init; }

    public uint[] Cooldowns { get; init; } = [];

    public uint SinceCombat { get; init; }

    public ushort InfoVersion { get; init; }

    public ushort Level { get; init; }

    public string Name { get; init; } = "";

    public ushort Weapon { get; init; }

    public ushort Armor { get; init; }

    public uint Tick { get; init; }

    public uint ClientTick { get; init; }

    public ushort FromMap { get; init; }

    public static PlayerHandoffState From(PlayerHandoff p, ushort fromMap) => new()
    {
        Id = p.Id, X = p.X, Z = p.Z, Yaw = p.Yaw, Anim = p.Anim, Hp = p.Hp, MaxHp = p.MaxHp, Attack = p.Attack, Defense = p.Defense, MoveBudget = p.MoveBudget, LastSeq = p.LastSeq,
        TargetId = p.TargetId, GlobalCooldown = p.GlobalCooldown, Cooldowns = p.Cooldowns, SinceCombat = p.SinceCombat, InfoVersion = p.InfoVersion,
        Level = p.Info.Level, Name = p.Info.Name ?? "", Weapon = p.Info.Weapon, Armor = p.Info.Armor,
        Tick = p.Tick, ClientTick = unchecked(p.Tick + p.Observer.TickOffset), FromMap = fromMap,
    };

    public PlayerHandoff With(IWorldSession session) => new()
    {
        Id = Id, Session = session, X = X, Z = Z, Yaw = Yaw, Anim = Anim, Hp = Hp, MaxHp = MaxHp, SentHp = -1, Attack = Attack, Defense = Defense, MoveBudget = MoveBudget, LastSeq = LastSeq,
        TargetId = TargetId, GlobalCooldown = GlobalCooldown, Cooldowns = Cooldowns, SinceCombat = SinceCombat, InfoVersion = InfoVersion,
        Info = new EntityInfo { Id = Id, Level = Level, Name = Name, Weapon = Weapon, Armor = Armor },
        Observer = new AoiObserver(), Tick = Tick, ClientTick = ClientTick, FromMap = FromMap,
    };
}
