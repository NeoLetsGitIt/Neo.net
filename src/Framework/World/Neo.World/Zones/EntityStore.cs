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
    private readonly uint _idStep;
    private readonly uint _idOffset;
    private uint _nextId;

    /// <param name="capacity">처음 용량.</param>
    /// <param name="idStep">ID 간격 (대륙의 맵 수) — 이웃 존과 ID 가 겹치지 않게. 대륙이 아니면 1.</param>
    /// <param name="idOffset">ID 나머지 (대륙 안의 맵 순번).</param>
    public EntityStore(int capacity, int idStep = 1, int idOffset = 0)
    {
        _idStep = (uint)idStep;
        _idOffset = (uint)idOffset;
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
        Attack = new int[Capacity];
        Defense = new int[Capacity];
        TargetSlot = new int[Capacity];
        TargetId = new uint[Capacity];
        SentTargetHp = new int[Capacity];
        SentHp = new int[Capacity];
        GcdTick = new uint[Capacity];
        SkillReady = new uint[]?[Capacity];
        DeadUntil = new uint[Capacity];
        CombatTick = new uint[Capacity];
        Monster = new int[Capacity];
        Party = new PartyLink?[Capacity];
        Info = new Neo.World.Protocol.EntityInfo[Capacity];
        InfoVersion = new ushort[Capacity];
        Ghost = new int[Capacity];
        GhostUntil = new uint[Capacity];
        GhostSession = new long[Capacity];
        Invulnerable = new bool[Capacity];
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

    // 전투 (M6)
    public int[] Hp;
    public int[] MaxHp;
    public byte[] Anim;
    public int[] Attack;
    public int[] Defense;

    /// <summary>고른 타깃 (슬롯 · ID — 슬롯은 재사용되므로 ID 도 맞아야 같은 엔터티). 없으면 -1.</summary>
    public int[] TargetSlot;
    public uint[] TargetId;

    /// <summary>타깃 HP 를 마지막으로 보낸 값 (TargetInfo) · 내 HP 를 마지막으로 보낸 값 (Vitals). -1 = 아직.</summary>
    public int[] SentTargetHp;
    public int[] SentHp;

    /// <summary>플레이어: 전역 쿨다운이 끝나는 틱 · 스킬별 쓸 수 있는 틱 (스킬 순서).</summary>
    public uint[] GcdTick;
    public uint[]?[] SkillReady;

    /// <summary>플레이어: 죽었으면 부활할 수 있는 틱 (0 = 살아 있음).</summary>
    public uint[] DeadUntil;

    /// <summary>마지막으로 때리거나 맞은 틱 (전투 밖 회복).</summary>
    public uint[] CombatTick;

    /// <summary>몬스터: 몬스터 자리 번호 (다른 엔터티 -1).</summary>
    public int[] Monster;

    /// <summary>플레이어: 파티 연결 (없으면 null) — 같은 <see cref="PartyLink.Key"/> 끼리 파티원 (AOI 우선순위 · 경험치 나누기).</summary>
    public PartyLink?[] Party;

    /// <summary>겉모습 (이름 · 몬스터 종류 · 레벨 · 장비)과 그 판 번호 — 0 이면 알릴 것이 없다. 관찰자마다 보낸 판과 다르면 다시 보낸다.</summary>
    public Neo.World.Protocol.EntityInfo[] Info;
    public ushort[] InfoVersion;

    /// <summary>유령: 주인 존이 있는 경계의 <see cref="ZoneBorder.Mark"/> (0 = 이 존이 주인). 유령은 보이기만 한다 — 상태는 주인 존의 프레임이 정한다.</summary>
    public int[] Ghost;

    /// <summary>유령: 프레임에 없어도 이 틱까지는 남긴다 (존을 넘는 사이 깜빡이지 않게).</summary>
    public uint[] GhostUntil;

    /// <summary>유령 플레이어: 같은 서버면 세션 ID (경험치 나누기), 아니면 0.</summary>
    public long[] GhostSession;

    /// <summary>유령 몬스터: 때릴 수 없는 상태.</summary>
    public bool[] Invulnerable;

    // AOI · 세션
    public int[] Cell;
    public IWorldSession?[] Session;
    public AoiObserver?[] Observer;

    public bool TryGetSlot(uint id, out int slot) => _slotById.TryGetValue(id, out slot);

    /// <summary>슬롯이 아직 그 엔터티인가 (슬롯 재사용 확인).</summary>
    public bool Is(int slot, uint id) => slot >= 0 && slot < High && Alive[slot] && Ids[slot] == id;

    /// <param name="id">정해진 ID (경계를 넘어온 엔터티 · 유령). 0 이면 새 번호.</param>
    public int Spawn(EntityKind kind, float x, float z, uint id = 0)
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

        if (id == 0)
        {
            do
            {
                id = ++_nextId * _idStep + _idOffset;
            }
            while (_slotById.ContainsKey(id)); // 다시 뜬 서버: 이웃 서버로 넘어간 플레이어가 아직 그 번호를 쓴다
        }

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
        Attack[slot] = 0;
        Defense[slot] = 0;
        TargetSlot[slot] = -1;
        TargetId[slot] = 0;
        SentTargetHp[slot] = -1;
        SentHp[slot] = -1;
        GcdTick[slot] = 0;
        SkillReady[slot] = null;
        DeadUntil[slot] = 0;
        CombatTick[slot] = 0;
        Monster[slot] = -1;
        Party[slot] = null;
        Info[slot] = default;
        InfoVersion[slot] = 0;
        Ghost[slot] = 0;
        GhostUntil[slot] = 0;
        GhostSession[slot] = 0;
        Invulnerable[slot] = false;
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
        SkillReady[slot] = null;
        Party[slot] = null;
        _free[_freeCount++] = slot;
        Count--;
    }

    /// <summary>겉모습을 바꾼다 (같으면 그대로 — 관찰자에게 다시 보내지 않는다).</summary>
    public void SetInfo(int slot, ushort type, ushort level, string name, ushort weapon, ushort armor)
    {
        ref var info = ref Info[slot];
        if (InfoVersion[slot] != 0 && info.Type == type && info.Level == level && info.Name == name && info.Weapon == weapon && info.Armor == armor)
        {
            return;
        }

        info = new Neo.World.Protocol.EntityInfo { Id = Ids[slot], Type = type, Level = level, Name = name, Weapon = weapon, Armor = armor };
        var next = unchecked((ushort)(InfoVersion[slot] + 1));
        InfoVersion[slot] = next == 0 ? (ushort)1 : next;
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
        Array.Resize(ref Attack, size);
        Array.Resize(ref Defense, size);
        Array.Resize(ref TargetSlot, size);
        Array.Resize(ref TargetId, size);
        Array.Resize(ref SentTargetHp, size);
        Array.Resize(ref SentHp, size);
        Array.Resize(ref GcdTick, size);
        Array.Resize(ref SkillReady, size);
        Array.Resize(ref DeadUntil, size);
        Array.Resize(ref CombatTick, size);
        Array.Resize(ref Monster, size);
        Array.Resize(ref Party, size);
        Array.Resize(ref Info, size);
        Array.Resize(ref InfoVersion, size);
        Array.Resize(ref Ghost, size);
        Array.Resize(ref GhostUntil, size);
        Array.Resize(ref GhostSession, size);
        Array.Resize(ref Invulnerable, size);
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
    private readonly int _pad; // 대륙: 이웃 땅으로 이만큼(칸) 더 (Overlap)

    public int Columns => _cols;

    public int Rows => _rows;

    public float CellSize => _cell;

    public bool IsBlockedCell(int index) => _blocked[index];

    public int CellIndex(float x, float z) => Math.Clamp(CellOf(z), 0, _rows - 1) * _cols + Math.Clamp(CellOf(x), 0, _cols - 1);

    /// <summary>칸의 가운데 (맵 좌표).</summary>
    public (float X, float Z) Center(int index) => ((index % _cols - _pad + 0.5f) * _cell, (index / _cols - _pad + 0.5f) * _cell);

    private int CellOf(float value) => (int)MathF.Floor(value / _cell) + _pad;

    public CollisionGrid(ZoneDefinition definition, ContinentPlace? place = null)
    {
        _cell = definition.CollisionCellSize;
        _pad = place is { Neighbors.Length: > 0 } ? (int)MathF.Ceiling(place.Overlap / _cell) : 0;
        _cols = (int)MathF.Ceiling(definition.Width / _cell) + 2 * _pad;
        _rows = (int)MathF.Ceiling(definition.Height / _cell) + 2 * _pad;
        _blocked = new bool[_cols * _rows];
        if (_pad > 0)
        {
            // 맵 밖은 막고, 이웃 땅만 연다
            Array.Fill(_blocked, true);
            Fill(0, 0, definition.Width, definition.Height, false);
            foreach (var n in place!.Neighbors)
            {
                Fill(n.OriginX - place.OriginX, n.OriginZ - place.OriginZ, n.Definition.Width, n.Definition.Height, false);
            }

            foreach (var n in place.Neighbors)
            {
                foreach (var r in n.Definition.Obstacles)
                {
                    Fill(r.X + n.OriginX - place.OriginX, r.Z + n.OriginZ - place.OriginZ, r.Width, r.Height, true);
                }
            }
        }

        foreach (var r in definition.Obstacles)
        {
            Fill(r.X, r.Z, r.Width, r.Height, true);
        }
    }

    private void Fill(float x, float z, float width, float height, bool blocked)
    {
        var x0 = Math.Max(0, CellOf(x));
        var z0 = Math.Max(0, CellOf(z));
        var x1 = Math.Min(_cols - 1, (int)MathF.Ceiling((x + width) / _cell) - 1 + _pad);
        var z1 = Math.Min(_rows - 1, (int)MathF.Ceiling((z + height) / _cell) - 1 + _pad);
        for (var cz = z0; cz <= z1; cz++)
        {
            for (var cx = x0; cx <= x1; cx++)
            {
                _blocked[cz * _cols + cx] = blocked;
            }
        }
    }

    public bool IsBlocked(float x, float z)
    {
        var cx = CellOf(x);
        var cz = CellOf(z);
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
