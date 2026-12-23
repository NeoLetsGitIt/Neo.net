using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 존 식별: 맵 · 채널 · 인스턴스 (docs/MMORPG_SERVER_DESIGN.md §8.4).
/// 채널 = 같은 맵의 복사본, 인스턴스 = 파티 · 던전 전용 일회성 존 (0 이면 채널 존). 어느 서버에 있는지는 디렉터리(<c>IWorldDirectory</c>).
/// </summary>
public readonly record struct ZoneId(ushort MapId, ushort Channel, uint Instance = 0)
{
    public bool IsInstance => Instance != 0;

    public override string ToString() => Instance == 0 ? $"{MapId}-{Channel}" : $"{MapId}-{Channel}#{Instance}";
}

/// <summary>맵 하나의 정의 — 설정 <c>Neo:World:Zones</c> 배열 또는 코드.</summary>
public sealed class ZoneDefinition
{
    public ushort MapId { get; set; }

    public string Name { get; set; } = "";

    /// <summary>너비 (m). 좌표는 [0, Width].</summary>
    public float Width { get; set; } = 512;

    /// <summary>높이 (m). 좌표는 [0, Height].</summary>
    public float Height { get; set; } = 512;

    /// <summary>초당 틱 (기본 20Hz = 50ms).</summary>
    public int TickRate { get; set; } = 20;

    /// <summary>시야 반경 (m) = AOI 셀 크기. 3×3 셀을 본다.</summary>
    public float ViewRadius { get; set; } = 32;

    /// <summary>최대 이동 속도 (m/s). 서버가 이 속도로 이동 입력을 검증한다.</summary>
    public float MaxSpeed { get; set; } = 7;

    /// <summary>충돌 격자 칸 크기 (m).</summary>
    public float CollisionCellSize { get; set; } = 1;

    /// <summary>막힌 영역 (벽 · 바위). 처음은 격자 — 내비메시는 나중 (§8.2).</summary>
    public List<ZoneRect> Obstacles { get; set; } = [];

    /// <summary>입장 위치 (비우면 가운데).</summary>
    public float? SpawnX { get; set; }

    public float? SpawnZ { get; set; }

    /// <summary>채널 정원.</summary>
    public int MaxPlayers { get; set; } = 500;

    /// <summary>존을 만들 때 돌아다니는 NPC 수 (개발 · 부하 측정).</summary>
    public int Npcs { get; set; }

    /// <summary>바닥에 늘 놓여 있는 골드 수 — 플레이어가 <see cref="PickupRadius"/> 안에 들어가면 줍고(<c>GoldPickup</c>), 다른 곳에 새로 생긴다.</summary>
    public int GoldPickups { get; set; }

    /// <summary>골드 하나의 양.</summary>
    public int GoldPerPickup { get; set; } = 1;

    /// <summary>줍는 거리 (m).</summary>
    public float PickupRadius { get; set; } = 1;

    /// <summary>출구 (존 이동, §8.4) — 플레이어가 이 사각형에 들어가면 대상 맵으로 옮긴다.</summary>
    public List<ZoneExit> Exits { get; set; } = [];

    /// <summary>몬스터를 놓는 자리 (종류는 <c>Neo:World:Combat:Monsters</c>).</summary>
    public List<ZoneMonsterSpawn> Monsters { get; set; } = [];

    /// <summary>부활 지점 (비우면 입장 위치).</summary>
    public float? RespawnX { get; set; }

    public float? RespawnZ { get; set; }

    /// <summary>인스턴스 전용 맵 (던전): 출구의 <see cref="ZoneExit.Instance"/> 로만 들어간다. 저장 위치는 <see cref="ReturnMapId"/> 의 돌아갈 곳 — 다시 접속하면 인스턴스 밖에서.</summary>
    public bool InstanceOnly { get; set; }

    /// <summary>인스턴스 전용 맵에서 나간(로그아웃 · 서버가 사라짐) 캐릭터가 저장되는 맵.</summary>
    public ushort? ReturnMapId { get; set; }

    public float? ReturnX { get; set; }

    public float? ReturnZ { get; set; }

    internal void Validate()
    {
        if (InstanceOnly && ReturnMapId is null or 0)
        {
            throw new InvalidOperationException($"존 {MapId}: InstanceOnly 맵은 ReturnMapId(돌아갈 맵)가 있어야 합니다.");
        }

        foreach (var exit in Exits)
        {
            if (exit.MinLevel < 0 || (exit.RequireParty && exit.Instance != ZoneInstanceMode.Party))
            {
                throw new InvalidOperationException($"존 {MapId}: 출구 → {exit.TargetMapId} — MinLevel ≥ 0, RequireParty 는 Instance = Party 일 때만.");
            }
        }

        if (Width is <= 0 or > 65535 || Height is <= 0 or > 65535)
        {
            throw new InvalidOperationException($"존 {MapId}: Width · Height 는 0~65535m 이어야 합니다.");
        }

        if (GoldPickups < 0 || GoldPerPickup <= 0 || PickupRadius <= 0)
        {
            throw new InvalidOperationException($"존 {MapId}: GoldPickups(0 이상) · GoldPerPickup · PickupRadius 를 확인하세요.");
        }

        if (TickRate is < 1 or > 120 || ViewRadius <= 0 || MaxSpeed <= 0 || CollisionCellSize <= 0)
        {
            throw new InvalidOperationException($"존 {MapId}: TickRate(1~120) · ViewRadius · MaxSpeed · CollisionCellSize 를 확인하세요.");
        }
    }
}

/// <summary>존 출구: 이 사각형에 들어가면 <see cref="TargetMapId"/> 로 옮긴다 (같은 서버면 메모리 이동, 다른 서버면 Transfer).</summary>
public sealed class ZoneExit
{
    public float X { get; set; }

    public float Z { get; set; }

    public float Width { get; set; }

    public float Height { get; set; }

    public ushort TargetMapId { get; set; }

    /// <summary>대상 맵의 도착 위치 (비우면 그 맵의 입장 위치).</summary>
    public float? TargetX { get; set; }

    public float? TargetZ { get; set; }

    /// <summary>인스턴스로 들어가는 출구 (던전): 파티(파티장이 만들고 파티원이 같은 곳에) · 혼자. 비우면 공용 채널.</summary>
    public ZoneInstanceMode Instance { get; set; }

    /// <summary>이 레벨부터 들어간다 (0 = 제한 없음).</summary>
    public int MinLevel { get; set; }

    /// <summary>파티가 있어야 들어간다 (<see cref="ZoneInstanceMode.Party"/> 만). 끄면 파티가 없는 사람은 혼자 쓰는 인스턴스로.</summary>
    public bool RequireParty { get; set; }

    internal bool Contains(float x, float z) => x >= X && x < X + Width && z >= Z && z < Z + Height;
}

/// <summary>출구가 여는 인스턴스의 주인.</summary>
public enum ZoneInstanceMode
{
    /// <summary>인스턴스가 아니다 — 공용 채널로 배치.</summary>
    None = 0,

    /// <summary>파티마다 하나 (파티장이 처음 들어갈 때 만든다, 파티가 없으면 혼자).</summary>
    Party = 1,

    /// <summary>사람마다 하나.</summary>
    Solo = 2,
}

public sealed class ZoneRect
{
    public float X { get; set; }

    public float Z { get; set; }

    public float Width { get; set; }

    public float Height { get; set; }
}

/// <summary>AOI 전송 설정 (<c>Neo:World:Aoi</c>).</summary>
public sealed class WorldAoiOptions
{
    /// <summary>세션당 틱 송신 예산 (바이트). 넘으면 우선순위(가까움 · 파티)가 낮은 것을 다음 틱으로 미룬다.</summary>
    public int TickBudgetBytes { get; set; } = 4096;

    /// <summary>시야 반경의 이 비율 안은 매 틱 보낸다.</summary>
    public float NearFraction { get; set; } = 0.5f;

    /// <summary>반경 안 · 가깝지 않은 엔터티는 이 틱마다.</summary>
    public int MidInterval { get; set; } = 2;

    /// <summary>반경 밖(3×3 셀 모서리) 엔터티는 이 틱마다.</summary>
    public int FarInterval { get; set; } = 4;
}

/// <summary>엔터티 종류.</summary>
public enum EntityKind : byte
{
    Player = 1,
    Npc = 2,

    /// <summary>바닥의 골드 (<see cref="ZoneDefinition.GoldPickups"/>).</summary>
    Gold = 3,

    /// <summary>몬스터 (<see cref="ZoneDefinition.Monsters"/>) — 공격할 수 있다.</summary>
    Monster = 4,
}

/// <summary>존 입력 큐 항목 (I/O 스레드 → 존 스레드). 값 타입 — 큐에 넣을 때 할당이 없다.</summary>
internal readonly struct ZoneCommand
{
    public ZoneCommandKind Kind { get; init; }

    public IWorldSession Session { get; init; }

    public ushort Seq { get; init; }

    public ushort X { get; init; }

    public ushort Z { get; init; }

    public byte Yaw { get; init; }

    public byte Flags { get; init; }

    /// <summary>타깃 · 스킬 명령의 엔터티 ID.</summary>
    public uint Target { get; init; }

    /// <summary>스킬 명령의 스킬 ID.</summary>
    public ushort Skill { get; init; }

    /// <summary>드문 명령의 덧붙임 (입장 위치 · 완료 알림 · 이전 세션) — 이동 입력에는 쓰지 않는다 (할당 없음).</summary>
    public object? Payload { get; init; }

    public static ZoneCommand Move(IWorldSession session, MoveInput input) => new()
    {
        Kind = ZoneCommandKind.Move, Session = session, Seq = input.Seq, X = input.X, Z = input.Z, Yaw = input.Yaw, Flags = input.Flags,
    };
}

internal enum ZoneCommandKind : byte
{
    Join,
    Leave,
    Move,

    /// <summary>캐릭터를 그대로 두고 세션만 바꾼다 (재접속 유예 · 끊김 → 자리 표시 세션).</summary>
    Reattach,

    /// <summary>위치를 읽는다 (저장용). 덧붙임: TaskCompletionSource&lt;ZonePosition?&gt;.</summary>
    Position,

    /// <summary>주변 · 존 채팅 (필터를 거친 뒤). 덧붙임: <see cref="ZoneChat"/>.</summary>
    Chat,

    /// <summary>타깃 고르기 (<see cref="ZoneCommand.Target"/>, 0 = 지우기).</summary>
    SelectTarget,

    /// <summary>스킬 쓰기 (<see cref="ZoneCommand.Seq"/> · <see cref="ZoneCommand.Skill"/> · <see cref="ZoneCommand.Target"/>).</summary>
    UseSkill,

    /// <summary>부활.</summary>
    Respawn,

    /// <summary>전투 능력치 바꾸기 (레벨 · 장비). 덧붙임: <see cref="ZonePlayerStats"/>.</summary>
    Stats,

    /// <summary>존에 있는 세션에 메시지를 보낸다 (입장 · 이동의 EnterResult · ZoneInfo 뒤에 가도록 존 큐로). 덧붙임: 메시지.</summary>
    Deliver,

    /// <summary>파티 연결을 바꾼다. 덧붙임: <see cref="PartyLink"/> (null = 파티 없음).</summary>
    Party,

    /// <summary>다른 서버의 이웃 존에서 걸어온 플레이어를 맡는다. 덧붙임: <see cref="PlayerHandoff"/>.</summary>
    Adopt,

    /// <summary>다른 서버의 이웃 존(<see cref="ZoneCommand.Target"/> = 맵)에 미리 붙었다 — 이제 걸어서 넘어갈 수 있다.</summary>
    BorderReady,
}

/// <summary>
/// 존 안의 플레이어와 파티를 잇는다 (M7): 같은 <see cref="Key"/> 끼리 파티원 — AOI 에서 먼저 · 매 틱 보내고, 몬스터를 잡으면 근처 파티원과 경험치 · 분배를 나눈다.
/// 존 틱이 틱마다 위치 · HP 를 적어 두고(할당 없음), 입장 호스트가 읽어 다른 존 · 서버의 파티원에게 보낸다 (<c>PartyVitals</c>).
/// </summary>
public sealed class PartyLink(long key)
{
    /// <summary>이 서버 안에서 파티 하나를 가리키는 번호 (0 아님).</summary>
    public long Key { get; } = key;

    // 존 틱이 쓰고 다른 스레드가 읽는다 (값 하나씩은 원자적 — 묶음이 한 틱 어긋나도 괜찮다)
    private uint _entityId;
    private float _x;
    private float _z;
    private int _hpPct;
    private int _dead;

    public uint EntityId => Volatile.Read(ref _entityId);

    public float X => Volatile.Read(ref _x);

    public float Z => Volatile.Read(ref _z);

    public byte HpPct => (byte)Volatile.Read(ref _hpPct);

    public bool Dead => Volatile.Read(ref _dead) != 0;

    internal void Write(uint entityId, float x, float z, byte hpPct, bool dead)
    {
        Volatile.Write(ref _entityId, entityId);
        Volatile.Write(ref _x, x);
        Volatile.Write(ref _z, z);
        Volatile.Write(ref _hpPct, hpPct);
        Volatile.Write(ref _dead, dead ? 1 : 0);
    }
}

/// <summary>Stats 덧붙임: 레벨 · 장비를 더한 능력치.</summary>
/// <param name="Appearance">다른 플레이어에게 보이는 이름 · 레벨 · 장비 (null 이면 그대로 둔다).</param>
public sealed record ZonePlayerStats(int MaxHp, int Attack, int Defense, ZonePlayerAppearance? Appearance = null);

/// <summary>다른 플레이어에게 보이는 겉모습 (<c>EntityInfos</c>).</summary>
/// <param name="Weapon">낀 무기 아이템 ID (없으면 0).</param>
/// <param name="Armor">낀 갑옷 아이템 ID (없으면 0).</param>
public sealed record ZonePlayerAppearance(string Name, ushort Level, ushort Weapon = 0, ushort Armor = 0);

/// <summary>Chat 덧붙임.</summary>
internal sealed record ZoneChat(byte Channel, string Speaker, string Text);

/// <summary>Join 덧붙임: 입장 위치 (존 이동 · 티켓).</summary>
internal sealed record ZoneJoinRequest(float? X, float? Z);

/// <summary>Reattach 덧붙임.</summary>
internal sealed record ZoneReattachRequest(long OldSessionId, TaskCompletionSource<bool> Done);

/// <summary>입장 결과 코드 (<c>EnterResult.code</c>).</summary>
public static class EnterResultCodes
{
    public const byte Ok = 0;
    public const byte InvalidTicket = 1;
    public const byte SchemaMismatch = 2;
    public const byte ZoneFull = 3;
    public const byte UnknownZone = 4;
    public const byte AlreadyInZone = 5;

    /// <summary>티켓이 다른 존 서버용이다.</summary>
    public const byte WrongServer = 6;

    /// <summary>같은 계정의 이전 접속을 정리하는 중 (이전 서버가 응답하지 않음) — 잠시 뒤 게이트웨이에서 다시.</summary>
    public const byte Busy = 7;

    /// <summary>캐릭터를 읽지 못했다 (없거나 이 계정의 것이 아니다, 또는 DB 장애).</summary>
    public const byte CharacterUnavailable = 8;
}

/// <summary>존 안의 위치 (저장용 — 존 틱이 읽어 준다).</summary>
public readonly record struct ZonePosition(ZoneId Zone, float X, float Z)
{
    /// <summary>심리스 대륙이면 대륙 ID (아니면 0).</summary>
    public ushort Continent { get; init; }

    /// <summary>대륙 좌표 (대륙이 아니면 맵 좌표와 같다) — 이웃 존에 있는 것과의 거리를 잴 때.</summary>
    public float WorldX { get; init; } = X;

    public float WorldZ { get; init; } = Z;
}
