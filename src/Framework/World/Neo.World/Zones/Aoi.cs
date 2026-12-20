using System.Runtime.InteropServices;
using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 균일 그리드 AOI (§8.3): 셀 크기 = 시야 반경, 관찰자는 자기 셀 + 주변 8칸(3×3)을 본다.
/// 셀마다 마지막으로 구성원이 바뀐 틱을 적어 두어, 3×3 안에 변화가 없는 관찰자는 보이는 집합을 다시 계산하지 않는다.
/// </summary>
internal sealed class AoiGrid
{
    private readonly List<int>[] _cells;
    private readonly uint[] _changedTick;

    public AoiGrid(float width, float height, float cellSize)
    {
        CellSize = cellSize;
        Columns = Math.Max(1, (int)MathF.Ceiling(width / cellSize));
        Rows = Math.Max(1, (int)MathF.Ceiling(height / cellSize));
        _cells = new List<int>[Columns * Rows];
        _changedTick = new uint[_cells.Length];
        for (var i = 0; i < _cells.Length; i++)
        {
            _cells[i] = new List<int>(16);
        }
    }

    public float CellSize { get; }

    public int Columns { get; }

    public int Rows { get; }

    public int CellOf(float x, float z)
    {
        var cx = Math.Clamp((int)(x / CellSize), 0, Columns - 1);
        var cz = Math.Clamp((int)(z / CellSize), 0, Rows - 1);
        return cz * Columns + cx;
    }

    public List<int> Members(int cell) => _cells[cell];

    public void Add(int slot, int cell, uint tick)
    {
        _cells[cell].Add(slot);
        _changedTick[cell] = tick;
    }

    public void Remove(int slot, int cell, uint tick)
    {
        var members = _cells[cell];
        var index = members.IndexOf(slot);
        if (index >= 0)
        {
            members[index] = members[^1];
            members.RemoveAt(members.Count - 1);
        }

        _changedTick[cell] = tick;
    }

    /// <summary>3×3 안에서 이번 틱에 구성원이 바뀐 셀이 있는가.</summary>
    public bool NeighborhoodChanged(int cell, uint tick)
    {
        var (cx, cz) = (cell % Columns, cell / Columns);
        for (var z = Math.Max(0, cz - 1); z <= Math.Min(Rows - 1, cz + 1); z++)
        {
            for (var x = Math.Max(0, cx - 1); x <= Math.Min(Columns - 1, cx + 1); x++)
            {
                if (_changedTick[z * Columns + x] == tick)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>3×3 셀 범위 (경계에서 잘린다).</summary>
    public (int X0, int Z0, int X1, int Z1) Neighborhood(int cell)
    {
        var (cx, cz) = (cell % Columns, cell / Columns);
        return (Math.Max(0, cx - 1), Math.Max(0, cz - 1), Math.Min(Columns - 1, cx + 1), Math.Min(Rows - 1, cz + 1));
    }
}

/// <summary>관찰자(플레이어 한 명)가 지금 알고 있는 엔터티와, 마지막으로 보낸 값.</summary>
internal sealed class AoiObserver
{
    public readonly Dictionary<uint, KnownEntity> Known = new(64);

    /// <summary>마지막으로 보이는 집합을 계산한 셀 (-1 = 아직).</summary>
    public int LastCell = -1;

    /// <summary>예산 때문에 미룬 입장 · 퇴장이 있으면 다음 틱에 다시 계산한다.</summary>
    public bool Pending;

    // 이동 확인 (틱마다 한 번 MoveAck)
    public bool AckPending;
    public ushort AckSeq;
    public bool AckCorrected;
}

/// <summary>관찰자가 알고 있는 엔터티 하나 — 마지막으로 보낸 양자화 값.</summary>
internal struct KnownEntity
{
    public int Slot;
    public uint SeenGeneration;
    public uint LastSentTick;
    public ushort X;
    public ushort Z;
    public byte Yaw;
    public byte HpPct;
    public byte Anim;
}

/// <summary>예산 안에 넣을 후보 (가까운 · 파티 순).</summary>
internal struct AoiCandidate
{
    public float Priority;
    public int Slot;
    public uint Id;
}



/// <summary>
/// 관찰자별 AOI 갱신을 만든다 (존 스레드). 순서: 나간 엔터티 → 들어온 엔터티(가까운 순) → 바뀐 필드(가까운 순),
/// 세션당 틱 예산을 넘는 것은 보내지 않고 다음 틱으로 미룬다. 메시지 · 목록 · 정렬 버퍼는 존마다 하나를 재사용한다 — 할당 없음.
/// </summary>
internal sealed class AoiSystem
{
    private readonly AoiUpdate _update = new();
    private readonly MoveAck _ack = new();
    private readonly WorldAoiOptions _options;
    private readonly float _near2;
    private readonly float _radius2;
    private readonly float _width;
    private readonly float _height;
    private AoiCandidate[] _appear = new AoiCandidate[256];
    private AoiCandidate[] _updates = new AoiCandidate[256];
    private uint _generation;

    public AoiSystem(ZoneDefinition definition, WorldAoiOptions options)
    {
        _options = options;
        _radius2 = definition.ViewRadius * definition.ViewRadius;
        var near = definition.ViewRadius * options.NearFraction;
        _near2 = near * near;
        _width = definition.Width;
        _height = definition.Height;
    }

    public ushort QX(float x) => Q16.Encode(x, 0, _width);

    public ushort QZ(float z) => Q16.Encode(z, 0, _height);

    /// <summary>한 관찰자에게 이번 틱 갱신을 보낸다. 보낸 바이트 수.</summary>
    public int Update(int observerSlot, EntityStore store, AoiGrid grid, uint tick)
    {
        var observer = store.Observer[observerSlot]!;
        var session = store.Session[observerSlot]!;
        var cell = store.Cell[observerSlot];
        var ox = store.X[observerSlot];
        var oz = store.Z[observerSlot];
        var party = store.Party[observerSlot]?.Key ?? 0;
        var sent = 0;

        if (observer.AckPending)
        {
            _ack.Seq = observer.AckSeq;
            _ack.X = QX(ox);
            _ack.Z = QZ(oz);
            _ack.Corrected = observer.AckCorrected;
            observer.AckPending = false;
            observer.AckCorrected = false;
            session.Send(_ack);
            sent += WorldFrame.HeaderSize + _ack.GetSize();
        }

        _update.Tick = tick;
        _update.Appear.Clear();
        _update.Disappear.Clear();
        _update.Updates.Clear();
        var budget = _options.TickBudgetBytes - WorldFrame.HeaderSize - 4 - 3; // 헤더 + tick + 목록 개수 3개
        var appearCount = 0;
        var updateCount = 0;

        var recompute = observer.Pending || cell != observer.LastCell || grid.NeighborhoodChanged(cell, tick);
        if (recompute)
        {
            observer.Pending = false;
            observer.LastCell = cell;
            var generation = ++_generation;
            var (x0, z0, x1, z1) = grid.Neighborhood(cell);
            for (var cz = z0; cz <= z1; cz++)
            {
                for (var cx = x0; cx <= x1; cx++)
                {
                    var members = grid.Members(cz * grid.Columns + cx);
                    for (var i = 0; i < members.Count; i++)
                    {
                        var slot = members[i];
                        if (slot == observerSlot)
                        {
                            continue;
                        }

                        ref var known = ref CollectionsMarshal.GetValueRefOrNullRef(observer.Known, store.Ids[slot]);
                        if (!System.Runtime.CompilerServices.Unsafe.IsNullRef(ref known))
                        {
                            known.SeenGeneration = generation;
                            continue;
                        }

                        Push(ref _appear, ref appearCount, new AoiCandidate { Slot = slot, Id = store.Ids[slot], Priority = Priority(party, store, slot, ox, oz) });
                    }
                }
            }

            // 나간 엔터티 (이번 계산에서 보이지 않은 것)
            foreach (var (id, known) in observer.Known)
            {
                if (known.SeenGeneration == generation)
                {
                    continue;
                }

                var size = WorldEncoding.VarUIntSize(id);
                if (size > budget)
                {
                    observer.Pending = true;
                    continue;
                }

                budget -= size;
                _update.Disappear.Add(id);
                observer.Known.Remove(id); // .NET Core 3+ 는 순회 중 Remove 를 허용한다
            }

            // 들어온 엔터티 — 가까운 순
            SortByPriority(_appear.AsSpan(0, appearCount));
            for (var i = 0; i < appearCount; i++)
            {
                var slot = _appear[i].Slot;
                var state = new EntityState
                {
                    Id = store.Ids[slot], X = QX(store.X[slot]), Z = QZ(store.Z[slot]), Yaw = store.Yaw[slot], HpPct = store.HpPct(slot), Anim = store.Anim[slot],
                    Kind = (byte)store.Kind[slot],
                };
                var size = state.GetSize();
                if (size > budget)
                {
                    observer.Pending = true;
                    continue;
                }

                budget -= size;
                _update.Appear.Add(state);
                observer.Known[state.Id] = new KnownEntity
                {
                    Slot = slot, SeenGeneration = generation, LastSentTick = tick, X = state.X, Z = state.Z, Yaw = state.Yaw, HpPct = state.HpPct, Anim = state.Anim,
                };
            }
        }

        // 바뀐 필드 — 거리에 따라 보내는 주기를 낮춘다 (가까우면 매 틱, 반경 안 2틱, 모서리 4틱)
        foreach (var (id, known) in observer.Known)
        {
            if (known.LastSentTick == tick)
            {
                continue; // 방금 입장으로 보냈다
            }

            var slot = known.Slot;
            var dx = store.X[slot] - ox;
            var dz = store.Z[slot] - oz;
            var d2 = dx * dx + dz * dz;
            var interval = d2 <= _near2 || IsPartyMember(party, store, slot) ? 1u : d2 <= _radius2 ? (uint)_options.MidInterval : (uint)_options.FarInterval;
            if (tick - known.LastSentTick < interval)
            {
                continue;
            }

            if (QX(store.X[slot]) == known.X && QZ(store.Z[slot]) == known.Z && store.Yaw[slot] == known.Yaw
                && store.HpPct(slot) == known.HpPct && store.Anim[slot] == known.Anim)
            {
                continue;
            }

            Push(ref _updates, ref updateCount, new AoiCandidate { Slot = slot, Id = id, Priority = Priority(party, store, slot, ox, oz) });
        }

        SortByPriority(_updates.AsSpan(0, updateCount));
        for (var i = 0; i < updateCount; i++)
        {
            var slot = _updates[i].Slot;
            ref var known = ref CollectionsMarshal.GetValueRefOrNullRef(observer.Known, _updates[i].Id);
            var x = QX(store.X[slot]);
            var z = QZ(store.Z[slot]);
            var yaw = store.Yaw[slot];
            var hp = store.HpPct(slot);
            var anim = store.Anim[slot];
            var delta = new EntityDelta
            {
                Id = _updates[i].Id,
                X = x != known.X ? x : null,
                Z = z != known.Z ? z : null,
                Yaw = yaw != known.Yaw ? yaw : null,
                HpPct = hp != known.HpPct ? hp : null,
                Anim = anim != known.Anim ? anim : null,
            };
            var size = delta.GetSize();
            if (size > budget)
            {
                continue; // 다음 틱에 (보낸 값이 그대로라 다시 후보가 된다)
            }

            budget -= size;
            _update.Updates.Add(delta);
            known.X = x;
            known.Z = z;
            known.Yaw = yaw;
            known.HpPct = hp;
            known.Anim = anim;
            known.LastSentTick = tick;
        }

        if (_update.Appear.Count + _update.Disappear.Count + _update.Updates.Count > 0)
        {
            session.Send(_update);
            sent += WorldFrame.HeaderSize + _update.GetSize();
        }

        return sent;
    }

    /// <summary>작을수록 먼저: 파티원(가까운 순) → 거리.</summary>
    private static float Priority(long party, EntityStore store, int slot, float ox, float oz)
    {
        var dx = store.X[slot] - ox;
        var dz = store.Z[slot] - oz;
        var d2 = dx * dx + dz * dz;
        return IsPartyMember(party, store, slot) ? -1f / (1f + d2) : d2;
    }

    /// <summary>관찰자와 같은 파티의 플레이어 (파티원은 거리와 상관없이 매 틱 · 먼저 보낸다).</summary>
    private static bool IsPartyMember(long party, EntityStore store, int slot) => party != 0 && store.Party[slot] is { } link && link.Key == party;

    /// <summary>
    /// 우선순위 오름차순 정렬 (할당 없음). <c>Span.Sort(comparer)</c> 는 구조체 비교자도 상자에 담고 대리자를 만들어서 틱마다 할당한다.
    /// 같은 우선순위끼리의 순서는 정하지 않는다.
    /// </summary>
    internal static void SortByPriority(Span<AoiCandidate> items)
    {
        while (items.Length > 16)
        {
            // 세 값의 가운데를 기준으로 나눈다
            var mid = items.Length / 2;
            var last = items.Length - 1;
            Order(items, 0, mid);
            Order(items, 0, last);
            Order(items, mid, last);
            var pivot = items[mid].Priority;
            int i = 0, j = last;
            while (i <= j)
            {
                while (items[i].Priority < pivot)
                {
                    i++;
                }

                while (items[j].Priority > pivot)
                {
                    j--;
                }

                if (i <= j)
                {
                    (items[i], items[j]) = (items[j], items[i]);
                    i++;
                    j--;
                }
            }

            // 작은 쪽은 재귀, 큰 쪽은 반복 — 깊이 O(log n)
            if (j + 1 < items.Length - i)
            {
                SortByPriority(items[..(j + 1)]);
                items = items[i..];
            }
            else
            {
                SortByPriority(items[i..]);
                items = items[..(j + 1)];
            }
        }

        for (var k = 1; k < items.Length; k++)
        {
            var item = items[k];
            var m = k - 1;
            while (m >= 0 && items[m].Priority > item.Priority)
            {
                items[m + 1] = items[m];
                m--;
            }

            items[m + 1] = item;
        }
    }

    private static void Order(Span<AoiCandidate> items, int a, int b)
    {
        if (items[b].Priority < items[a].Priority)
        {
            (items[a], items[b]) = (items[b], items[a]);
        }
    }

    private static void Push(ref AoiCandidate[] buffer, ref int count, AoiCandidate candidate)
    {
        if (count == buffer.Length)
        {
            Array.Resize(ref buffer, buffer.Length * 2);
        }

        buffer[count++] = candidate;
    }
}
