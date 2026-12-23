namespace Neo.World.Zones;

/// <summary>
/// 몬스터 AI (M6): 쉼 → (어그로 반경 안의 플레이어 · 때린 플레이어) 쫓기 → 사거리 안이면 공격 →
/// 자리에서 <see cref="MonsterDefinition.LeashRadius"/> 를 넘거나 타깃이 없어지면 돌아가기(무적, 도착하면 HP 가 찬다) → 쉼.
/// 죽으면 잠깐 쓰러져 있다가 사라지고 <see cref="MonsterDefinition.RespawnSeconds"/> 뒤 자리에 새로 생긴다 (새 ID).
/// 길은 곧게 갈 수 있으면 곧게, 막혔으면 충돌 격자 위 A* (<see cref="GridPathfinder"/>, 버퍼는 미리 — 할당 없음).
/// </summary>
public sealed partial class Zone
{
    private const int MonsterPathLength = 48;
    private const uint CorpseSeconds = 2;

    private readonly MonsterState[] _monsters = [];
    private readonly GridPathfinder? _pathfinder;

    /// <summary>몬스터 수 (살아 있는 것 · 죽어 있는 것 모두 — 자리 수).</summary>
    public int MonsterSlots => _monsters.Length;

    private enum MonsterAi : byte
    {
        Idle,
        Chase,
        Return,
        Dead,
    }

    private sealed class MonsterState(MonsterDefinition definition, float homeX, float homeZ)
    {
        public readonly MonsterDefinition Definition = definition;
        public readonly float HomeX = homeX;
        public readonly float HomeZ = homeZ;
        public readonly int[] Path = new int[MonsterPathLength];
        public int Slot = -1;
        public uint Id;
        public MonsterAi State;
        public int Target = -1;
        public uint TargetId;
        public uint NextAttack;
        public uint NextAggroCheck;
        public uint CorpseUntil;
        public uint RespawnAt;
        public int PathLength;
        public int PathIndex;
        public uint NextRepath;
    }

    private MonsterState[] CreateMonsters()
    {
        var list = new List<MonsterState>();
        foreach (var spawn in Definition.Monsters)
        {
            var type = _combat.Monsters.Find(m => m.Id == spawn.Type)
                ?? throw new InvalidOperationException($"존 {Definition.MapId}: 몬스터 종류 {spawn.Type} 이 Neo:World:Combat:Monsters 에 없습니다.");
            for (var i = 0; i < spawn.Count; i++)
            {
                var (x, z) = (spawn.X, spawn.Z);
                for (var attempt = 0; attempt < 32; attempt++)
                {
                    var angle = _random.NextDouble() * Math.PI * 2;
                    var r = spawn.Radius * Math.Sqrt(_random.NextDouble());
                    var cx = Math.Clamp(spawn.X + (float)(Math.Cos(angle) * r), 0, Definition.Width - 0.01f);
                    var cz = Math.Clamp(spawn.Z + (float)(Math.Sin(angle) * r), 0, Definition.Height - 0.01f);
                    if (!_collision.IsBlocked(cx, cz))
                    {
                        (x, z) = (cx, cz);
                        break;
                    }
                }

                list.Add(new MonsterState(type, x, z));
            }
        }

        return [.. list];
    }

    private void SpawnMonster(int index)
    {
        var m = _monsters[index];
        var slot = _store.Spawn(EntityKind.Monster, m.HomeX, m.HomeZ);
        _store.MaxHp[slot] = _store.Hp[slot] = m.Definition.MaxHp;
        _store.Defense[slot] = m.Definition.Defense;
        _store.Monster[slot] = index;
        _store.SetInfo(slot, (ushort)m.Definition.Id, 0, m.Definition.Name, 0, 0);
        _store.Yaw[slot] = (byte)_random.Next(256);
        m.Slot = slot;
        m.Id = _store.Ids[slot];
        m.State = MonsterAi.Idle;
        m.Target = -1;
        m.TargetId = 0;
        m.PathLength = 0;
        m.NextAggroCheck = Tick + (uint)(index % 5); // 어그로 확인을 틱마다 나눠서
    }

    private bool IsInvulnerable(int slot) => _store.Invulnerable[slot] || _store.Monster[slot] is var index and >= 0 && _monsters[index].State == MonsterAi.Return;

    private void OnMonsterHit(int slot, int attacker, uint tick)
    {
        var m = _monsters[_store.Monster[slot]];
        if (m.State == MonsterAi.Idle || (m.State == MonsterAi.Chase && !ValidTarget(m)))
        {
            Engage(m, attacker, tick);
        }
    }

    private void Engage(MonsterState m, int player, uint tick)
    {
        m.State = MonsterAi.Chase;
        m.Target = player;
        m.TargetId = _store.Ids[player];
        m.PathLength = 0;
        m.NextAttack = Math.Max(m.NextAttack, tick + 1);
    }

    private bool ValidTarget(MonsterState m)
        => _store.Is(m.Target, m.TargetId) && _store.Kind[m.Target] == EntityKind.Player && _store.DeadUntil[m.Target] == 0;

    private void MonsterDied(int slot, int killer, uint tick)
    {
        var m = _monsters[_store.Monster[slot]];
        m.State = MonsterAi.Dead;
        m.Target = -1;
        m.TargetId = 0;
        m.CorpseUntil = tick + CorpseSeconds * (uint)Definition.TickRate;
        m.RespawnAt = m.CorpseUntil + TicksOf(m.Definition.RespawnSeconds * 1000);
        if (killer < 0 || _store.Kind[killer] != EntityKind.Player)
        {
            return;
        }

        if (_store.Ghost[killer] != 0)
        {
            // 이웃 존의 플레이어가 잡았다 — 보상은 그 존에서 (세션 · 파티를 안다)
            SendTo(_store.Ghost[killer], new BorderMessage
            {
                Kind = BorderMessageKind.Killed, Source = _store.Ids[killer], Target = m.Id, Skill = (ushort)m.Definition.Id, X = _store.X[slot] + _originX, Z = _store.Z[slot] + _originZ,
            });
            return;
        }

        RewardKill(killer, m.Definition, m.Id, _store.X[slot], _store.Z[slot]);
    }

    /// <summary>이 존의 플레이어가 (x, z) 에서 몬스터를 잡았다: 나눌 파티원을 모아 알린다.</summary>
    private void RewardKill(int killer, MonsterDefinition monster, uint monsterId, float x, float z)
    {
        if (_store.Session[killer] is not { } session)
        {
            return;
        }

        _shares.Clear();
        _shares.Add(session.Id);
        if (_store.Party[killer] is { } party)
        {
            // 같은 파티 · 살아 있음 · 잡은 몬스터에서 ShareRadius 안. 경계 너머는 같은 서버의 파티원까지 (유령의 세션 ID)
            for (var other = 0; other < _store.High; other++)
            {
                if (other == killer || !_store.Alive[other] || _store.Kind[other] != EntityKind.Player || _store.Party[other]?.Key != party.Key || _store.DeadUntil[other] != 0)
                {
                    continue;
                }

                var mate = _store.Ghost[other] != 0 ? _store.GhostSession[other] : _store.Session[other]?.Id ?? 0;
                var dx = _store.X[other] - x;
                var dz = _store.Z[other] - z;
                if (mate != 0 && dx * dx + dz * dz <= _shareRadius2)
                {
                    _shares.Add(mate);
                }
            }
        }

        MonsterKilled?.Invoke(this, session.Id, monster, monsterId, _shares);
    }

    private void UpdateMonsters(uint tick)
    {
        for (var i = 0; i < _monsters.Length; i++)
        {
            var m = _monsters[i];
            switch (m.State)
            {
                case MonsterAi.Dead:
                    if (m.Slot >= 0 && tick >= m.CorpseUntil)
                    {
                        if (_store.Cell[m.Slot] >= 0)
                        {
                            Grid.Remove(m.Slot, _store.Cell[m.Slot], tick);
                        }

                        _store.Despawn(m.Slot);
                        m.Slot = -1;
                    }

                    if (m.Slot < 0 && tick >= m.RespawnAt)
                    {
                        SpawnMonster(i);
                    }

                    break;

                case MonsterAi.Idle:
                    _store.Anim[m.Slot] = EntityAnim.Idle;
                    if (m.Definition.AggroRadius > 0 && tick >= m.NextAggroCheck)
                    {
                        m.NextAggroCheck = tick + 5;
                        var player = NearestPlayer(m.Slot, m.Definition.AggroRadius);
                        if (player >= 0)
                        {
                            Engage(m, player, tick);
                        }
                    }

                    break;

                case MonsterAi.Chase:
                    Chase(m, tick);
                    break;

                case MonsterAi.Return:
                    var slot = m.Slot;
                    if (StepTowards(m, m.HomeX, m.HomeZ, m.Definition.Speed * 1.5f, 0.25f, tick))
                    {
                        _store.Hp[slot] = _store.MaxHp[slot];
                        _store.Anim[slot] = EntityAnim.Idle;
                        m.State = MonsterAi.Idle;
                        m.NextAggroCheck = tick + (uint)Definition.TickRate; // 돌아오자마자 다시 물지 않게 1초
                    }

                    break;
            }
        }
    }

    private void Chase(MonsterState m, uint tick)
    {
        var slot = m.Slot;
        var (hx, hz) = (_store.X[slot] - m.HomeX, _store.Z[slot] - m.HomeZ);
        var leash = m.Definition.LeashRadius;
        if (!ValidTarget(m) || hx * hx + hz * hz > leash * leash)
        {
            m.State = MonsterAi.Return;
            m.Target = -1;
            m.TargetId = 0;
            m.PathLength = 0;
            return;
        }

        var target = m.Target;
        var range = m.Definition.AttackRange;
        if (Distance2(slot, target) <= range * range)
        {
            FaceTowards(slot, _store.X[target], _store.Z[target]);
            _store.Anim[slot] = EntityAnim.Idle;
            if (tick >= m.NextAttack)
            {
                m.NextAttack = tick + TicksOf(m.Definition.AttackCooldownMs);
                _store.Anim[slot] = EntityAnim.Attack;
                var (amount, critical) = RollDamage(m.Definition.DamageMin, m.Definition.DamageMax, 0, _store.Defense[target]);
                Strike(slot, target, 0, amount, critical, tick);
            }

            return;
        }

        StepTowards(m, _store.X[target], _store.Z[target], m.Definition.Speed, range * 0.8f, tick);
    }

    /// <summary>어그로: 몬스터 셀의 3×3 이웃에서 반경 안 · 살아 있는 가장 가까운 플레이어. 없으면 -1.</summary>
    private int NearestPlayer(int slot, float radius)
    {
        var (x, z) = (_store.X[slot], _store.Z[slot]);
        var best = -1;
        var bestDistance = radius * radius;
        var (x0, z0, x1, z1) = Grid.Neighborhood(Grid.CellOf(x, z));
        for (var cz = z0; cz <= z1; cz++)
        {
            for (var cx = x0; cx <= x1; cx++)
            {
                var members = Grid.Members(cz * Grid.Columns + cx);
                for (var i = 0; i < members.Count; i++)
                {
                    var other = members[i];
                    if (_store.Kind[other] != EntityKind.Player || _store.DeadUntil[other] != 0)
                    {
                        continue;
                    }

                    var d = Distance2(slot, other);
                    if (d <= bestDistance)
                    {
                        best = other;
                        bestDistance = d;
                    }
                }
            }
        }

        return best;
    }

    /// <summary>
    /// (tx, tz) 쪽으로 한 틱만큼 (거리 <paramref name="stop"/> 안이면 멈춘다). 곧게 갈 수 있으면 곧게, 아니면 A* 길을 따라 (10틱마다 다시 찾는다).
    /// 다 왔으면 true.
    /// </summary>
    private bool StepTowards(MonsterState m, float tx, float tz, float speed, float stop, uint tick)
    {
        var slot = m.Slot;
        var (x, z) = (_store.X[slot], _store.Z[slot]);
        var (dx, dz) = (tx - x, tz - z);
        if (dx * dx + dz * dz <= stop * stop)
        {
            m.PathLength = 0;
            return true;
        }

        float wx, wz;
        if (!_collision.IsPathBlocked(x, z, tx, tz))
        {
            (wx, wz) = (tx, tz);
            m.PathLength = 0;
        }
        else
        {
            // 다 따라간 길이면 바로, 아니면 10틱마다 다시 찾는다 — 길을 못 찾았으면(0) 다음 차례까지 기다린다 (막힌 몬스터가 틱마다 A* 를 돌지 않게)
            if (tick >= m.NextRepath || (m.PathLength > 0 && m.PathIndex >= m.PathLength))
            {
                m.NextRepath = tick + 10;
                m.PathIndex = 0;
                m.PathLength = _pathfinder!.Find(_collision.CellIndex(x, z), _collision.CellIndex(tx, tz), m.Path);
                if (m.PathLength == 0)
                {
                    _store.Anim[slot] = EntityAnim.Idle;
                    return false; // 길이 없다 (또는 너무 멀다) — 제자리
                }
            }

            if (m.PathIndex >= m.PathLength)
            {
                _store.Anim[slot] = EntityAnim.Idle;
                return false; // 길을 못 찾았다 — 다시 찾을 때까지 제자리
            }

            var cell = m.Path[m.PathIndex];
            (wx, wz) = _collision.Center(cell);
        }

        var (sx, sz) = (wx - x, wz - z);
        var length = MathF.Sqrt(sx * sx + sz * sz);
        var step = speed * _dt;
        if (length <= step)
        {
            (x, z) = (wx, wz);
            if (m.PathLength > 0)
            {
                m.PathIndex++;
            }
        }
        else
        {
            (x, z) = (x + sx / length * step, z + sz / length * step);
        }

        if (_collision.IsBlocked(x, z) || !CanStand(_store.X[slot], _store.Z[slot], x, z))
        {
            m.PathLength = 0;
            return false;
        }

        FaceTowards(slot, x, z);
        _store.X[slot] = x;
        _store.Z[slot] = z;
        _store.Anim[slot] = EntityAnim.Move;
        return false;
    }
}

/// <summary>
/// 충돌 격자 위 A* (8방향, 모서리를 가로지르지 않는다). 존마다 하나 — 버퍼는 격자 크기로 미리 만들고 세대 번호로 지운다 (할당 없음).
/// 한 번에 펼치는 칸 수를 <see cref="MaxExpanded"/> 로 묶어 틱이 길어지지 않게 한다.
/// </summary>
internal sealed class GridPathfinder
{
    private const float Diagonal = 1.41421356f;
    private readonly CollisionGrid _grid;
    private readonly float[] _g;
    private readonly int[] _from;
    private readonly uint[] _seen;
    private readonly uint[] _closed;
    private readonly int[] _heap;
    private readonly float[] _heapF;
    private readonly int[] _trail;
    private uint _generation;

    public GridPathfinder(CollisionGrid grid, int maxExpanded = 4096)
    {
        _grid = grid;
        var cells = grid.Columns * grid.Rows;
        _g = new float[cells];
        _from = new int[cells];
        _seen = new uint[cells];
        _closed = new uint[cells];
        _heap = new int[Math.Max(cells, maxExpanded * 8 + 1)]; // 같은 칸이 더 좋은 값으로 다시 들어갈 수 있다
        _heapF = new float[_heap.Length];
        _trail = new int[cells];
        MaxExpanded = maxExpanded;
    }

    public int MaxExpanded { get; }

    /// <summary>start → goal 길의 칸들 (start 다음 칸부터, 앞에서 <paramref name="path"/> 길이만큼). 칸 수 — 길이 없으면 0.</summary>
    public int Find(int start, int goal, int[] path)
    {
        if (start == goal || _grid.IsBlockedCell(goal))
        {
            return 0;
        }

        var generation = ++_generation;
        var cols = _grid.Columns;
        var rows = _grid.Rows;
        var (gx, gz) = (goal % cols, goal / cols);
        var count = 0;
        _g[start] = 0;
        _from[start] = -1;
        _seen[start] = generation;
        Push(ref count, start, Heuristic(start % cols, start / cols, gx, gz));

        var expanded = 0;
        while (count > 0 && expanded < MaxExpanded)
        {
            var current = Pop(ref count);
            if (_closed[current] == generation)
            {
                continue;
            }

            if (current == goal)
            {
                return Trace(start, goal, path);
            }

            _closed[current] = generation;
            expanded++;
            var (cx, cz) = (current % cols, current / cols);
            for (var dz = -1; dz <= 1; dz++)
            {
                for (var dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dz == 0)
                    {
                        continue;
                    }

                    var (nx, nz) = (cx + dx, cz + dz);
                    if (nx < 0 || nz < 0 || nx >= cols || nz >= rows)
                    {
                        continue;
                    }

                    var next = nz * cols + nx;
                    if (_grid.IsBlockedCell(next) || _closed[next] == generation)
                    {
                        continue;
                    }

                    if (dx != 0 && dz != 0 && (_grid.IsBlockedCell(cz * cols + nx) || _grid.IsBlockedCell(nz * cols + cx)))
                    {
                        continue; // 모서리 가로지르기 금지
                    }

                    var g = _g[current] + (dx != 0 && dz != 0 ? Diagonal : 1f);
                    if (_seen[next] == generation && g >= _g[next])
                    {
                        continue;
                    }

                    _seen[next] = generation;
                    _g[next] = g;
                    _from[next] = current;
                    Push(ref count, next, g + Heuristic(nx, nz, gx, gz));
                }
            }
        }

        return 0;
    }

    private int Trace(int start, int goal, int[] path)
    {
        var length = 0;
        for (var cell = goal; cell != start; cell = _from[cell])
        {
            _trail[length++] = cell;
        }

        var n = Math.Min(length, path.Length);
        for (var i = 0; i < n; i++)
        {
            path[i] = _trail[length - 1 - i];
        }

        return n;
    }

    private static float Heuristic(int x, int z, int gx, int gz)
    {
        var dx = Math.Abs(x - gx);
        var dz = Math.Abs(z - gz);
        return Math.Max(dx, dz) + (Diagonal - 1) * Math.Min(dx, dz); // 8방향 (octile)
    }

    private void Push(ref int count, int cell, float f)
    {
        if (count == _heap.Length)
        {
            return; // 가득 (일어나지 않는다 — 칸 수만큼)
        }

        var i = count++;
        while (i > 0)
        {
            var parent = (i - 1) >> 1;
            if (_heapF[parent] <= f)
            {
                break;
            }

            _heap[i] = _heap[parent];
            _heapF[i] = _heapF[parent];
            i = parent;
        }

        _heap[i] = cell;
        _heapF[i] = f;
    }

    private int Pop(ref int count)
    {
        var top = _heap[0];
        var last = _heap[--count];
        var lastF = _heapF[count];
        var i = 0;
        while (true)
        {
            var child = 2 * i + 1;
            if (child >= count)
            {
                break;
            }

            if (child + 1 < count && _heapF[child + 1] < _heapF[child])
            {
                child++;
            }

            if (_heapF[child] >= lastF)
            {
                break;
            }

            _heap[i] = _heap[child];
            _heapF[i] = _heapF[child];
            i = child;
        }

        _heap[i] = last;
        _heapF[i] = lastF;
        return top;
    }
}
