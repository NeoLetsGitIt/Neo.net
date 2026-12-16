namespace Neo.World.Zones;

/// <summary>
/// 존 하나의 엔터티 저장소 — ID + 컴포넌트 배열(구조체 배열이 아닌 배열 묶음, §8.2).
/// 존 스레드에서만 쓴다 (잠금 없음). 슬롯은 재사용하고, 배열은 용량이 모자랄 때만 두 배로 늘린다.
/// </summary>
internal sealed class EntityStore
{
    private readonly Dictionary<uint, int> _slotById;
    private int[] _free;
    private int _freeCount;
    private uint _nextId;

    public EntityStore(int capacity)
    {
        Capacity = Math.Max(16, capacity);
        _slotById = new Dictionary<uint, int>(Capacity);
        _free = new int[Capacity];
        Ids = new uint[Capacity];
        Alive = new bool[Capacity];
        Kind = new EntityKind[Capacity];
        X = new float[Capacity];
        Z = new float[Capacity];
        Yaw = new byte[Capacity];
        VX = new float[Capacity];
        VZ = new float[Capacity];
        MoveBudget = new float[Capacity];
        LastSeq = new ushort[Capacity];
        Hp = new int[Capacity];
        MaxHp = new int[Capacity];
        Anim = new byte[Capacity];
        Cell = new int[Capacity];
        Session = new IWorldSession?[Capacity];
        Observer = new AoiObserver?[Capacity];
    }

    public int Capacity { get; private set; }

    /// <summary>쓴 적 있는 가장 큰 슬롯 + 1 (반복 범위).</summary>
    public int High { get; private set; }

    public int Count { get; private set; }

    // ── 컴포넌트 ──
    public uint[] Ids;
    public bool[] Alive;
    public EntityKind[] Kind;

    // 위치 (transform)
    public float[] X;
    public float[] Z;
    public byte[] Yaw;

    // 이동 (NPC 속도 · 플레이어 이동 예산 · 마지막 입력 번호)
    public float[] VX;
    public float[] VZ;
    public float[] MoveBudget;
    public ushort[] LastSeq;

    // 전투 (자리만 — 스킬 · 피해는 다음 단계)
    public int[] Hp;
    public int[] MaxHp;
    public byte[] Anim;

    // AOI · 세션
    public int[] Cell;
    public IWorldSession?[] Session;
    public AoiObserver?[] Observer;

    public bool TryGetSlot(uint id, out int slot) => _slotById.TryGetValue(id, out slot);

    public int Spawn(EntityKind kind, float x, float z)
    {
        int slot;
        if (_freeCount > 0)
        {
            slot = _free[--_freeCount];
        }
        else
        {
            if (High == Capacity)
            {
                Grow();
            }

            slot = High++;
        }

        var id = ++_nextId;
        Ids[slot] = id;
        Alive[slot] = true;
        Kind[slot] = kind;
        X[slot] = x;
        Z[slot] = z;
        Yaw[slot] = 0;
        VX[slot] = 0;
        VZ[slot] = 0;
        MoveBudget[slot] = 0;
        LastSeq[slot] = 0;
        Hp[slot] = MaxHp[slot] = 100;
        Anim[slot] = 0;
        Cell[slot] = -1;
        Session[slot] = null;
        Observer[slot] = null;
        _slotById[id] = slot;
        Count++;
        return slot;
    }

    public void Despawn(int slot)
    {
        if (!Alive[slot])
        {
            return;
        }

        _slotById.Remove(Ids[slot]);
        Alive[slot] = false;
        Session[slot] = null;
        Observer[slot] = null;
        _free[_freeCount++] = slot;
        Count--;
    }

    /// <summary>HP 백분율 (프로토콜 hpPct).</summary>
    public byte HpPct(int slot) => MaxHp[slot] <= 0 ? (byte)0 : (byte)Math.Clamp(Hp[slot] * 100 / MaxHp[slot], 0, 100);

    private void Grow()
    {
        var size = Capacity * 2;
        Array.Resize(ref _free, size);
        Array.Resize(ref Ids, size);
        Array.Resize(ref Alive, size);
        Array.Resize(ref Kind, size);
        Array.Resize(ref X, size);
        Array.Resize(ref Z, size);
        Array.Resize(ref Yaw, size);
        Array.Resize(ref VX, size);
        Array.Resize(ref VZ, size);
        Array.Resize(ref MoveBudget, size);
        Array.Resize(ref LastSeq, size);
        Array.Resize(ref Hp, size);
        Array.Resize(ref MaxHp, size);
        Array.Resize(ref Anim, size);
        Array.Resize(ref Cell, size);
        Array.Resize(ref Session, size);
        Array.Resize(ref Observer, size);
        Capacity = size;
    }
}

/// <summary>막힌 칸 격자 (처음은 균일 격자, §8.2).</summary>
internal sealed class CollisionGrid
{
    private readonly bool[] _blocked;
    private readonly int _cols;
    private readonly int _rows;
    private readonly float _cell;

    public CollisionGrid(ZoneDefinition definition)
    {
        _cell = definition.CollisionCellSize;
        _cols = (int)MathF.Ceiling(definition.Width / _cell);
        _rows = (int)MathF.Ceiling(definition.Height / _cell);
        _blocked = new bool[_cols * _rows];
        foreach (var r in definition.Obstacles)
        {
            var x0 = Math.Max(0, (int)MathF.Floor(r.X / _cell));
            var z0 = Math.Max(0, (int)MathF.Floor(r.Z / _cell));
            var x1 = Math.Min(_cols - 1, (int)MathF.Ceiling((r.X + r.Width) / _cell) - 1);
            var z1 = Math.Min(_rows - 1, (int)MathF.Ceiling((r.Z + r.Height) / _cell) - 1);
            for (var z = z0; z <= z1; z++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    _blocked[z * _cols + x] = true;
                }
            }
        }
    }

    public bool IsBlocked(float x, float z)
    {
        var cx = (int)(x / _cell);
        var cz = (int)(z / _cell);
        if (cx < 0 || cz < 0 || cx >= _cols || cz >= _rows)
        {
            return true;
        }

        return _blocked[cz * _cols + cx];
    }

    /// <summary>선분 위를 반 칸 간격으로 확인한다 (벽 뚫기 방지).</summary>
    public bool IsPathBlocked(float x0, float z0, float x1, float z1)
    {
        var dx = x1 - x0;
        var dz = z1 - z0;
        var length = MathF.Sqrt(dx * dx + dz * dz);
        var steps = Math.Max(1, (int)MathF.Ceiling(length / (_cell * 0.5f)));
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (float)steps;
            if (IsBlocked(x0 + dx * t, z0 + dz * t))
            {
                return true;
            }
        }

        return false;
    }
}
