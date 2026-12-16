using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 존 식별: 맵 · 채널 · 인스턴스 (docs/MMORPG_SERVER_DESIGN.md §8.4).
/// 채널 = 같은 맵의 복사본, 인스턴스 = 파티 · 던전 전용 일회성 존 (0 이면 채널 존). 배치(디렉터리)는 M3.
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

    internal void Validate()
    {
        if (Width is <= 0 or > 65535 || Height is <= 0 or > 65535)
        {
            throw new InvalidOperationException($"존 {MapId}: Width · Height 는 0~65535m 이어야 합니다.");
        }

        if (TickRate is < 1 or > 120 || ViewRadius <= 0 || MaxSpeed <= 0 || CollisionCellSize <= 0)
        {
            throw new InvalidOperationException($"존 {MapId}: TickRate(1~120) · ViewRadius · MaxSpeed · CollisionCellSize 를 확인하세요.");
        }
    }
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
}

/// <summary>입장 결과 코드 (<c>EnterResult.code</c>).</summary>
public static class EnterResultCodes
{
    public const byte Ok = 0;
    public const byte InvalidTicket = 1;
    public const byte SchemaMismatch = 2;
    public const byte ZoneFull = 3;
    public const byte UnknownZone = 4;
    public const byte AlreadyInZone = 5;
}
