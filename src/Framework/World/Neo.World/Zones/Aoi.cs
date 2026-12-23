using System.Runtime.InteropServices;
using Neo.World.Protocol;
using Neo.World.Udp;

namespace Neo.World.Zones;

/// <summary>
/// 균일 그리드 AOI (§8.3): 셀 크기 = 시야 반경, 관찰자는 자기 셀 + 주변 8칸(3×3)을 본다.
/// 셀마다 마지막으로 구성원이 바뀐 틱을 적어 두어, 3×3 안에 변화가 없는 관찰자는 보이는 집합을 다시 계산하지 않는다.
/// </summary>
internal sealed class AoiGrid
{
    private readonly List<int>[] _cells;
    private readonly uint[] _changedTick;
    private readonly float _margin;

    /// <param name="width">존 너비.</param>
    /// <param name="height">존 높이.</param>
    /// <param name="cellSize">셀 크기 (시야 반경).</param>
    /// <param name="margin">존 밖으로 더 둘 폭 (심리스 대륙의 유령이 있는 자리).</param>
    public AoiGrid(float width, float height, float cellSize, float margin = 0)
    {
        CellSize = cellSize;
        var pad = (int)MathF.Ceiling(margin / cellSize);
        _margin = pad * cellSize;
        Columns = Math.Max(1, (int)MathF.Ceiling(width / cellSize)) + 2 * pad;
        Rows = Math.Max(1, (int)MathF.Ceiling(height / cellSize)) + 2 * pad;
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
        var cx = Math.Clamp((int)((x + _margin) / CellSize), 0, Columns - 1);
        var cz = Math.Clamp((int)((z + _margin) / CellSize), 0, Rows - 1);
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

    /// <summary>마지막으로 보낸 확인이 보정이었나 (UDP 에서 다시 보낼 때).</summary>
    public bool LastAckCorrected;

    /// <summary>UDP 로만 보낸 이동 확인을 실은 순번과 틱 (0 = 없거나 클라이언트가 받았다).</summary>
    public uint AckSentSequence;
    public uint AckSentTick;

    // UDP 이동 채널 (§4.3) — null 이면 모두 TCP
    public UdpChannel? Udp;
    public bool UdpActive;

    /// <summary>존 틱 + 이 값 = 클라이언트에 보내는 틱. 존을 걸어서 넘어도 클라이언트가 보는 틱이 이어지게 (존마다 틱 번호가 다르다).</summary>
    public uint TickOffset;
    private uint _ackProgress;
    private uint _ackProgressTick;
    public uint UdpSentTick;
    public uint UdpEchoed;

    /// <summary>
    /// 다른 존으로 옮긴다: 틱으로 적어 둔 값을 새 존의 틱으로 바꾸고 (<paramref name="delta"/> = 새 존 틱 − 옛 존 틱),
    /// 보이는 집합은 처음부터 다시 계산하게 한다 (이미 보낸 것은 그대로 안다).
    /// </summary>
    public void Rebase(uint delta)
    {
        unchecked
        {
            TickOffset -= delta;
            AckSentTick += delta;
            UdpSentTick += delta;
            _ackProgressTick += delta;
            foreach (var id in Known.Keys)
            {
                ref var known = ref CollectionsMarshal.GetValueRefOrNullRef(Known, id);
                known.LastSentTick += delta;
                known.AppearTick += delta;
                known.SeenGeneration = 0;
            }
        }

        LastCell = -1;
        Pending = true;
    }

    /// <summary>새 확인이 계속 오면 UDP 를 쓴다. 한동안 없으면 TCP 로 돌아간다.</summary>
    public void TrackUdp(in UdpAcks acks, uint tick, uint timeoutTicks)
    {
        if (acks.Acked.Latest > _ackProgress)
        {
            _ackProgress = acks.Acked.Latest;
            _ackProgressTick = tick;
            UdpActive = true;
        }
        else if (UdpActive && tick - _ackProgressTick > timeoutTicks)
        {
            UdpActive = false;
        }
    }
}

/// <summary><see cref="EntityDelta"/> 의 필드 (UDP 에서 아직 확인되지 않은 것을 적는다).</summary>
[Flags]
internal enum DeltaFields : byte
{
    None = 0,
    X = 1,
    Z = 2,
    Yaw = 4,
    HpPct = 8,
    Anim = 16,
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

    /// <summary>나타남(TCP)을 보낸 틱 — 클라이언트가 이 틱까지 적용했다고 알리기 전에는 UDP 로 보내지 않는다 (모르는 엔터티의 변화가 먼저 닿지 않게).</summary>
    public uint AppearTick;

    /// <summary>UDP 로 보냈지만 아직 확인되지 않은 필드와, 그것을 마지막으로 실은 순번.</summary>
    public DeltaFields Unacked;
    public uint SentSequence;

    /// <summary>보낸 겉모습의 판 (<see cref="EntityStore.InfoVersion"/>).</summary>
    public ushort InfoVersion;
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
    private readonly AoiUpdate _udpUpdate = new();
    private readonly EntityInfos _infos = new();
    private readonly MoveAck _ack = new();
    private readonly WorldAoiOptions _options;
    private readonly float _near2;
    private readonly float _radius2;
    private readonly float _width;
    private readonly float _height;
    private readonly float _originX;
    private readonly float _originZ;
    private AoiCandidate[] _appear = new AoiCandidate[256];
    private AoiCandidate[] _updates = new AoiCandidate[256];
    private uint _generation;

    private readonly uint _udpResendTicks;
    private readonly uint _udpKeepAliveTicks;
    private readonly uint _udpTimeoutTicks;

    /// <summary>빈 갱신 하나의 크기: 프레임 머리 + tick + 목록 개수 셋 (바뀐 것 개수는 2바이트까지).</summary>
    private const int UpdateOverhead = WorldFrame.HeaderSize + 4 + 4;

    private static readonly int s_datagramRoom = WorldDatagram.MaxSize - WorldDatagram.Overhead;

    public AoiSystem(ZoneDefinition definition, WorldAoiOptions options, WorldUdpOptions? udp = null, ContinentPlace? place = null)
    {
        udp ??= new WorldUdpOptions();
        uint Ticks(TimeSpan time) => (uint)Math.Max(1, Math.Ceiling(time.TotalSeconds * definition.TickRate));
        _udpResendTicks = Ticks(udp.ResendInterval);
        _udpKeepAliveTicks = Ticks(udp.KeepAlive);
        _udpTimeoutTicks = Ticks(udp.Timeout);
        _options = options;
        _radius2 = definition.ViewRadius * definition.ViewRadius;
        var near = definition.ViewRadius * options.NearFraction;
        _near2 = near * near;
        _width = place?.Width ?? definition.Width;
        _height = place?.Height ?? definition.Height;
        _originX = place?.OriginX ?? 0;
        _originZ = place?.OriginZ ?? 0;
    }

    /// <summary>존 좌표 → 보내는 값 (대륙이면 대륙 좌표).</summary>
    public ushort QX(float x) => Q16.Encode(x + _originX, 0, _width);

    public ushort QZ(float z) => Q16.Encode(z + _originZ, 0, _height);

    /// <summary>받은 값 → 존 좌표.</summary>
    public float X(ushort x) => Q16.Decode(x, 0, _width) - _originX;

    public float Z(ushort z) => Q16.Decode(z, 0, _height) - _originZ;

    /// <summary>양자화 한 칸 (m).</summary>
    public float Quantum => MathF.Max(_width, _height) / ushort.MaxValue;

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
        var udp = observer.Udp;
        var acks = default(UdpAcks);
        if (udp is not null)
        {
            acks = udp.Poll();
            observer.TrackUdp(acks, tick, _udpTimeoutTicks);
        }

        var active = udp is not null && observer.UdpActive;
        var udpRoom = s_datagramRoom - UpdateOverhead;
        var udpPending = false; // 닫지 않은 데이터그램에 이동 확인이 있다
        if (observer.AckSentSequence != 0)
        {
            // 클라이언트는 UDP 가 끊겼다고 먼저 판단해 마지막 입력을 TCP 로 보냈을 수 있다 — 그러면 다시 묻지 않으므로 잃은 확인은 서버가 다시 보낸다
            if (acks.Acked.Contains(observer.AckSentSequence))
            {
                observer.AckSentSequence = 0;
            }
            else if (!observer.AckPending && (!active || tick - observer.AckSentTick >= _udpResendTicks))
            {
                observer.AckPending = true;
                observer.AckCorrected = observer.LastAckCorrected;
            }
        }

        if (observer.AckPending)
        {
            _ack.Seq = observer.AckSeq;
            _ack.X = QX(ox);
            _ack.Z = QZ(oz);
            _ack.Corrected = observer.AckCorrected;
            observer.LastAckCorrected = observer.AckCorrected;
            observer.AckPending = false;
            observer.AckCorrected = false;
            observer.AckSentSequence = 0;
            var size = WorldFrame.HeaderSize + _ack.GetSize();
            if (active)
            {
                udpPending = udp!.TryWrite(_ack);
                udpRoom -= size;
                if (!_ack.Corrected)
                {
                    observer.AckSentSequence = udp.NextSequence;
                    observer.AckSentTick = tick;
                }
            }

            // 보정은 꼭 닿아야 한다 — UDP 로 먼저, TCP 로도 (클라이언트는 같은 순번을 한 번만 적용한다)
            if (!active || _ack.Corrected)
            {
                session.Send(_ack);
                sent += size;
            }
        }

        _update.Tick = unchecked(tick + observer.TickOffset);
        _update.Appear.Clear();
        _update.Disappear.Clear();
        _update.Updates.Clear();
        _infos.Entities.Clear();
        _udpUpdate.Tick = _update.Tick;
        _udpUpdate.Updates.Clear();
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
                            known.Slot = slot; // 유령이 다시 생기면 슬롯이 다를 수 있다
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
                var infoVersion = store.InfoVersion[slot];
                var size = state.GetSize() + (infoVersion != 0 ? store.Info[slot].GetSize() : 0);
                if (size > budget)
                {
                    observer.Pending = true;
                    continue;
                }

                budget -= size;
                _update.Appear.Add(state);
                if (infoVersion != 0)
                {
                    _infos.Entities.Add(store.Info[slot]);
                }

                observer.Known[state.Id] = new KnownEntity
                {
                    Slot = slot, SeenGeneration = generation, LastSentTick = tick, AppearTick = tick, X = state.X, Z = state.Z, Yaw = state.Yaw, HpPct = state.HpPct, Anim = state.Anim,
                    InfoVersion = infoVersion,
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
            if (store.Ids[slot] != id)
            {
                continue; // 사라졌는데 예산 때문에 아직 알리지 못했다
            }

            if (known.InfoVersion != store.InfoVersion[slot] && store.Info[slot].GetSize() is var infoSize && infoSize <= budget)
            {
                budget -= infoSize;
                _infos.Entities.Add(store.Info[slot]);
                CollectionsMarshal.GetValueRefOrNullRef(observer.Known, id).InfoVersion = store.InfoVersion[slot];
            }

            var unacked = known.Unacked;
            if (unacked != DeltaFields.None && acks.Acked.Contains(known.SentSequence))
            {
                CollectionsMarshal.GetValueRefOrNullRef(observer.Known, id).Unacked = unacked = DeltaFields.None;
            }

            var dx = store.X[slot] - ox;
            var dz = store.Z[slot] - oz;
            var d2 = dx * dx + dz * dz;
            var interval = d2 <= _near2 || IsPartyMember(party, store, slot) ? 1u : d2 <= _radius2 ? (uint)_options.MidInterval : (uint)_options.FarInterval;
            if (tick - known.LastSentTick < interval)
            {
                continue;
            }

            if (QX(store.X[slot]) == known.X && QZ(store.Z[slot]) == known.Z && store.Yaw[slot] == known.Yaw
                && store.HpPct(slot) == known.HpPct && store.Anim[slot] == known.Anim
                && (unacked == DeltaFields.None || (active && tick - known.LastSentTick < _udpResendTicks)))
            {
                continue; // 바뀌지 않았고, 잃어버린 것으로 볼 만큼 오래된 미확인 값도 없다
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

            // 바뀐 필드 + 아직 확인되지 않은 필드 (앞 데이터그램을 잃었어도 이것 하나로 맞는다)
            var fields = known.Unacked
                | (x != known.X ? DeltaFields.X : 0) | (z != known.Z ? DeltaFields.Z : 0) | (yaw != known.Yaw ? DeltaFields.Yaw : 0)
                | (hp != known.HpPct ? DeltaFields.HpPct : 0) | (anim != known.Anim ? DeltaFields.Anim : 0);
            var delta = new EntityDelta
            {
                Id = _updates[i].Id,
                X = (fields & DeltaFields.X) != 0 ? x : null,
                Z = (fields & DeltaFields.Z) != 0 ? z : null,
                Yaw = (fields & DeltaFields.Yaw) != 0 ? yaw : null,
                HpPct = (fields & DeltaFields.HpPct) != 0 ? hp : null,
                Anim = (fields & DeltaFields.Anim) != 0 ? anim : null,
            };
            var size = delta.GetSize();
            if (size > budget)
            {
                continue; // 다음 틱에 (보낸 값이 그대로라 다시 후보가 된다)
            }

            budget -= size;
            if (active && acks.ReliableTick >= unchecked(known.AppearTick + observer.TickOffset))
            {
                if (size > udpRoom)
                {
                    sent += CommitUdp(udp!, observer, tick, acks);
                    udpPending = false;
                    udpRoom = s_datagramRoom - UpdateOverhead;
                }

                udpRoom -= size;
                _udpUpdate.Updates.Add(delta);
                known.Unacked = fields;
                known.SentSequence = udp!.NextSequence;
            }
            else
            {
                _update.Updates.Add(delta);
                known.Unacked = DeltaFields.None;
            }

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

        if (_infos.Entities.Count > 0)
        {
            session.Send(_infos); // 나타남 바로 뒤 — 클라이언트는 이미 그 엔터티를 안다
            sent += WorldFrame.HeaderSize + _infos.GetSize();
        }

        if (udp is not null && udp.Remote is not null
            && (udpPending || _udpUpdate.Updates.Count > 0
                || (observer.UdpSentTick != tick && (tick - observer.UdpSentTick >= _udpKeepAliveTicks || (!active && acks.Received != observer.UdpEchoed)))))
        {
            sent += CommitUdp(udp, observer, tick, acks);
        }

        return sent;
    }

    private int CommitUdp(UdpChannel udp, AoiObserver observer, uint tick, in UdpAcks acks)
    {
        if (_udpUpdate.Updates.Count > 0)
        {
            udp.TryWrite(_udpUpdate);
            _udpUpdate.Updates.Clear();
        }

        observer.UdpSentTick = tick;
        observer.UdpEchoed = acks.Received;
        return udp.Commit();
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
