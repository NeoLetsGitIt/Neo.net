namespace Neo.World.Zones;

/// <summary>
/// 심리스 대륙 (<c>Neo:World:Continents</c>, docs/MMORPG_SERVER_DESIGN.md §13): 맵 여러 개를 평면에 이어 붙여 경계를 걸어서 넘는다.
/// 채널은 번호로 잇는다 — 맵 1 의 채널 3 은 맵 2 의 채널 3 과 이웃이다.
/// </summary>
public sealed class WorldContinentDefinition
{
    /// <summary>대륙 ID (1 이상, <c>ZoneInfo.continent</c>).</summary>
    public ushort Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>이웃 땅으로 이만큼(m) 들어갈 때까지는 원래 존이 맡을 수 있다. 넘기기가 늦어도(다른 서버) 이 안에서는 막히지 않는다.</summary>
    public float Overlap { get; set; } = 8;

    /// <summary>대륙을 이루는 맵과 놓인 자리.</summary>
    public List<ContinentZone> Zones { get; set; } = [];
}

/// <summary>대륙 안에 놓인 맵 하나.</summary>
public sealed class ContinentZone
{
    public ushort MapId { get; set; }

    /// <summary>대륙 좌표에서 이 맵의 왼쪽 위 (m, 0 이상의 정수).</summary>
    public int X { get; set; }

    public int Z { get; set; }
}

/// <summary>대륙 안의 맵 하나 — 원점 · 이웃 · 좌표 범위 (서버가 뜰 때 한 번 계산한다).</summary>
internal sealed class ContinentPlace
{
    /// <summary>대륙 한 변의 상한 (m) — 위치는 q16 이라 이때 한 칸이 12.5cm.</summary>
    private const int MaxSize = 8192;

    /// <summary>이만큼(m) 이웃 땅으로 들어가야 넘어간다 — 경계선 위에서 왔다 갔다 해도 바뀌지 않게.</summary>
    public const float CrossDistance = 1;

    private ContinentPlace(WorldContinentDefinition continent, ZoneDefinition definition, ContinentZone at, int index)
    {
        Continent = continent;
        Definition = definition;
        OriginX = at.X;
        OriginZ = at.Z;
        Index = index;
    }

    public WorldContinentDefinition Continent { get; }

    public ZoneDefinition Definition { get; }

    public ushort MapId => Definition.MapId;

    public int OriginX { get; }

    public int OriginZ { get; }

    /// <summary>대륙 안에서 이 맵의 순번 — 엔터티 ID 가 대륙 안에서 겹치지 않게 (번호 × 맵 수 + 순번).</summary>
    public int Index { get; }

    public int Count => Continent.Zones.Count;

    /// <summary>대륙 전체 크기 (좌표 범위).</summary>
    public float Width { get; private set; }

    public float Height { get; private set; }

    public float Overlap => Continent.Overlap;

    /// <summary>이웃 땅에서 이 거리 안의 엔터티를 이웃에 복제한다: 이웃 땅에 있는 상대에게도, Overlap 만큼 들어온 상대에게도 시야만큼 보이게.</summary>
    public float Depth => Definition.ViewRadius + Overlap;

    /// <summary>복제 거리 안에 있는 맵들 (모서리로 닿은 맵 포함).</summary>
    public ContinentPlace[] Neighbors { get; private set; } = [];

    /// <summary>대륙 좌표의 점이 이 맵에서 떨어진 거리² (안이면 0).</summary>
    public float Distance2(float x, float z)
    {
        var dx = MathF.Max(0, MathF.Max(OriginX - x, x - (OriginX + Definition.Width)));
        var dz = MathF.Max(0, MathF.Max(OriginZ - z, z - (OriginZ + Definition.Height)));
        return dx * dx + dz * dz;
    }

    public bool Contains(float x, float z)
        => x >= OriginX && z >= OriginZ && x < OriginX + Definition.Width && z < OriginZ + Definition.Height;

    /// <summary>맵 → 대륙 안의 자리. 설정이 어긋나면 예외.</summary>
    public static IReadOnlyDictionary<ushort, ContinentPlace> Build(WorldOptions options)
    {
        var places = new Dictionary<ushort, ContinentPlace>();
        var ids = new HashSet<ushort>();
        foreach (var continent in options.Continents)
        {
            if (continent.Id == 0 || !ids.Add(continent.Id) || continent.Overlap < 2 || continent.Zones.Count < 1)
            {
                throw new InvalidOperationException($"Neo:World:Continents {continent.Id}: Id(1 이상, 겹치지 않게) · Overlap(2 이상) · Zones 를 확인하세요.");
            }

            var members = new List<ContinentPlace>();
            foreach (var at in continent.Zones)
            {
                var definition = options.Zones.Find(z => z.MapId == at.MapId)
                    ?? throw new InvalidOperationException($"대륙 {continent.Id}: 맵 {at.MapId} 의 정의가 Neo:World:Zones 에 없습니다 (이 서버가 띄우지 않는 맵도 정의는 있어야 합니다 — 띄울 맵은 Neo:World:Maps 로).");
                if (definition.InstanceOnly || at.X < 0 || at.Z < 0)
                {
                    throw new InvalidOperationException($"대륙 {continent.Id}: 맵 {at.MapId} 는 인스턴스 전용이 아니어야 하고 X · Z 는 0 이상이어야 합니다.");
                }

                var place = new ContinentPlace(continent, definition, at, members.Count);
                if (!places.TryAdd(at.MapId, place))
                {
                    throw new InvalidOperationException($"맵 {at.MapId} 가 대륙에 두 번 들어 있습니다.");
                }

                members.Add(place);
            }

            var first = members[0].Definition;
            if (members.Exists(m => m.Definition.TickRate != first.TickRate || m.Definition.ViewRadius != first.ViewRadius || m.Definition.MaxSpeed != first.MaxSpeed))
            {
                throw new InvalidOperationException($"대륙 {continent.Id}: 맵들의 TickRate · ViewRadius · MaxSpeed 가 같아야 합니다.");
            }

            var width = members.Max(m => m.OriginX + m.Definition.Width);
            var height = members.Max(m => m.OriginZ + m.Definition.Height);
            if (width > MaxSize || height > MaxSize)
            {
                throw new InvalidOperationException($"대륙 {continent.Id}: 한 변은 {MaxSize}m 까지입니다 ({width}×{height}).");
            }

            foreach (var m in members)
            {
                (m.Width, m.Height) = (width, height);
                m.Neighbors = [.. members.Where(o => o != m && Gap(m, o) < m.Depth)];
                if (members.Exists(o => o != m && Overlaps(m, o)))
                {
                    throw new InvalidOperationException($"대륙 {continent.Id}: 맵 {m.MapId} 가 다른 맵과 겹칩니다.");
                }
            }
        }

        return places;
    }

    private static bool Overlaps(ContinentPlace a, ContinentPlace b)
        => a.OriginX < b.OriginX + b.Definition.Width && b.OriginX < a.OriginX + a.Definition.Width
            && a.OriginZ < b.OriginZ + b.Definition.Height && b.OriginZ < a.OriginZ + a.Definition.Height;

    private static float Gap(ContinentPlace a, ContinentPlace b)
    {
        var dx = MathF.Max(0, MathF.Max(b.OriginX - (a.OriginX + a.Definition.Width), a.OriginX - (b.OriginX + b.Definition.Width)));
        var dz = MathF.Max(0, MathF.Max(b.OriginZ - (a.OriginZ + a.Definition.Height), a.OriginZ - (b.OriginZ + b.Definition.Height)));
        return MathF.Sqrt(dx * dx + dz * dz);
    }
}
