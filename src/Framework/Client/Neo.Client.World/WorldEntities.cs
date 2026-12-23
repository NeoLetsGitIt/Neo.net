using System;
using System.Collections.Generic;
using System.Diagnostics;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary>엔터티 종류 (<c>EntityState.Kind</c>).</summary>
public static class WorldEntityKinds
{
    public const byte Player = 1;
    public const byte Npc = 2;
    public const byte Gold = 3;
    public const byte Monster = 4;
}

/// <summary>보이는 엔터티 하나: 마지막으로 받은 값과 보간용 위치 기록.</summary>
public sealed class WorldEntity
{
    private const int Capacity = 16;
    private readonly uint[] _ticks = new uint[Capacity];
    private readonly float[] _xs = new float[Capacity];
    private readonly float[] _zs = new float[Capacity];
    private int _start;
    private int _count;

    // 필드마다 마지막으로 적용한 틱 — UDP 와 TCP 로 온 갱신은 순서가 바뀔 수 있다
    private uint _xTick;
    private uint _zTick;
    private uint _yawTick;
    private uint _hpTick;
    private uint _animTick;

    internal WorldEntity(uint id) => Id = id;

    /// <summary>존 서버가 바뀐 뒤 새 서버가 아직 다시 보내지 않았다.</summary>
    internal bool Stale { get; set; }

    public uint Id { get; }

    /// <summary><see cref="WorldEntityKinds"/>.</summary>
    public byte Kind { get; internal set; }

    /// <summary>서버가 마지막으로 알려 준 위치 (m).</summary>
    public float X { get; private set; }

    public float Z { get; private set; }

    /// <summary>방향 (360도 / 256).</summary>
    public byte Yaw { get; internal set; }

    public byte HpPct { get; internal set; }

    public byte Anim { get; internal set; }

    /// <summary>이름 — 플레이어의 캐릭터 이름 · 몬스터 이름 (서버가 알려 주기 전이면 빈 문자열).</summary>
    public string Name { get; private set; } = "";

    /// <summary>몬스터 종류 (서버 설정 <c>Neo:World:Combat:Monsters</c> 의 Id). 몬스터가 아니면 0.</summary>
    public ushort Type { get; private set; }

    /// <summary>플레이어 레벨 (몬스터는 0).</summary>
    public ushort Level { get; private set; }

    /// <summary>낀 무기 · 갑옷 아이템 ID (없으면 0).</summary>
    public ushort Weapon { get; private set; }

    public ushort Armor { get; private set; }

    internal void Set(in EntityInfo info)
    {
        Type = info.Type;
        Level = info.Level;
        Name = info.Name;
        Weapon = info.Weapon;
        Armor = info.Armor;
    }

    /// <summary>마지막으로 바뀐 틱.</summary>
    public uint LastTick { get; private set; }

    /// <summary>방향 (라디안).</summary>
    public float YawRadians => Yaw / 256f * MathF.PI * 2;

    /// <summary>전체 상태 (나타남 · 스냅샷).</summary>
    internal void Set(in EntityState state, uint tick, float x, float z)
    {
        Kind = state.Kind;
        Yaw = state.Yaw;
        HpPct = state.HpPct;
        Anim = state.Anim;
        _xTick = _zTick = _yawTick = _hpTick = _animTick = tick;
        Record(tick, x, z);
    }

    /// <summary>바뀐 필드 — 이미 더 새 틱의 값을 받은 필드는 그대로 둔다.</summary>
    internal void Apply(in EntityDelta delta, uint tick, float? x, float? z)
    {
        var newX = x.HasValue && tick >= _xTick;
        var newZ = z.HasValue && tick >= _zTick;
        if (newX || newZ)
        {
            _xTick = newX ? tick : _xTick;
            _zTick = newZ ? tick : _zTick;
            Record(Math.Max(tick, LastTick), newX ? x!.Value : X, newZ ? z!.Value : Z);
        }

        if (delta.Yaw is { } yaw && tick >= _yawTick)
        {
            Yaw = yaw;
            _yawTick = tick;
        }

        if (delta.HpPct is { } hp && tick >= _hpTick)
        {
            HpPct = hp;
            _hpTick = tick;
        }

        if (delta.Anim is { } anim && tick >= _animTick)
        {
            Anim = anim;
            _animTick = tick;
        }
    }

    internal void Record(uint tick, float x, float z)
    {
        // 한동안 멈춰 있던 엔터티: 바로 앞 틱에 예전 위치를 넣어 둔다 (긴 구간을 천천히 미끄러지지 않게)
        if (_count > 0 && tick > LastTick + 1)
        {
            Push(tick - 1, X, Z);
        }

        Push(tick, x, z);
        X = x;
        Z = z;
        LastTick = tick;
    }

    private void Push(uint tick, float x, float z)
    {
        if (_count > 0 && _ticks[(_start + _count - 1) % Capacity] >= tick)
        {
            // 같은 틱 · 뒤바뀐 순서 — 마지막 값을 고친다
            var last = (_start + _count - 1) % Capacity;
            _xs[last] = x;
            _zs[last] = z;
            return;
        }

        var index = (_start + _count) % Capacity;
        if (_count == Capacity)
        {
            _start = (_start + 1) % Capacity;
        }
        else
        {
            _count++;
        }

        _ticks[index] = tick;
        _xs[index] = x;
        _zs[index] = z;
    }

    /// <summary>
    /// <paramref name="renderTick"/>(소수 틱) 때의 위치 — 받은 두 값 사이를 선형 보간한다. 마지막 값보다 뒤면 마지막 값(외삽하지 않는다).
    /// </summary>
    public void Sample(double renderTick, out float x, out float z)
    {
        if (_count == 0)
        {
            x = X;
            z = Z;
            return;
        }

        var first = _start;
        if (renderTick <= _ticks[first])
        {
            x = _xs[first];
            z = _zs[first];
            return;
        }

        for (var i = 1; i < _count; i++)
        {
            var b = (_start + i) % Capacity;
            if (renderTick <= _ticks[b])
            {
                var a = (_start + i - 1) % Capacity;
                var t = (float)((renderTick - _ticks[a]) / (_ticks[b] - _ticks[a]));
                x = _xs[a] + (_xs[b] - _xs[a]) * t;
                z = _zs[a] + (_zs[b] - _zs[a]) * t;
                return;
            }
        }

        x = X;
        z = Z;
    }
}

/// <summary>
/// 보이는 엔터티 표 (AOI): <c>AoiUpdate</c> · <c>EntitySnapshot</c> 을 적용하고, 서버 틱 시계를 어림해 조금 과거(<see cref="InterpolationDelayTicks"/>)를 보간해 그린다.
/// <see cref="WorldConnection"/> 이 메인 스레드(Dispatcher)에서 채운다 — 게임은 같은 스레드에서 읽는다. 엔진 무관(시간은 Stopwatch).
/// </summary>
public sealed class WorldEntities
{
    private readonly Dictionary<uint, WorldEntity> _entities = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _tickOffset = double.NaN;
    private double _staleUntil = double.NaN;

    /// <summary>얼마나 과거를 그릴지 (틱). 기본 2 = 20Hz 에서 100ms — 패킷 하나가 늦어도 끊기지 않는다.</summary>
    public double InterpolationDelayTicks { get; set; } = 2;

    /// <summary>존 크기 (m) — q16 좌표를 푼다.</summary>
    public float Width { get; private set; } = 1;

    public float Height { get; private set; } = 1;

    /// <summary>초당 틱.</summary>
    public int TickRate { get; private set; } = 20;

    /// <summary>마지막으로 받은 서버 틱.</summary>
    public uint LatestTick { get; private set; }

    public IReadOnlyDictionary<uint, WorldEntity> All => _entities;

    public int Count => _entities.Count;

    /// <summary>시야에 들어왔다 (새 엔터티).</summary>
    public event Action<WorldEntity>? Appeared;

    /// <summary>시야에서 나갔다 · 사라졌다.</summary>
    public event Action<WorldEntity>? Disappeared;

    /// <summary>겉모습(이름 · 종류 · 레벨 · 장비)을 받았다 · 바뀌었다. <see cref="Appeared"/> 바로 뒤에 온다.</summary>
    public event Action<WorldEntity>? InfoChanged;

    public bool TryGet(uint id, out WorldEntity entity) => _entities.TryGetValue(id, out entity!);

    /// <summary>q16 → m.</summary>
    public float DecodeX(ushort q) => Q16.Decode(q, 0, Width);

    public float DecodeZ(ushort q) => Q16.Decode(q, 0, Height);

    /// <summary>지금 그릴 서버 틱 (소수) = 어림한 서버 틱 − <see cref="InterpolationDelayTicks"/>.</summary>
    public double RenderTick => double.IsNaN(_tickOffset) ? LatestTick : Now * TickRate + _tickOffset - InterpolationDelayTicks;

    /// <summary>지금 그릴 위치 (보간).</summary>
    public bool TryGetRenderPosition(uint id, out float x, out float z)
    {
        if (!_entities.TryGetValue(id, out var entity))
        {
            x = z = 0;
            return false;
        }

        entity.Sample(RenderTick, out x, out z);
        return true;
    }

    /// <summary>
    /// 걸어서 다른 서버의 이웃 존으로 넘어갔다 (심리스): 표는 그대로 두고, 새 서버가 1초 안에 다시 보내지 않은 것만 지운다 — 화면이 깜빡이지 않는다.
    /// </summary>
    internal void Continue()
    {
        foreach (var entity in _entities.Values)
        {
            entity.Stale = true;
        }

        _staleUntil = Now + 1;
    }

    private void RemoveStale()
    {
        if (double.IsNaN(_staleUntil) || Now < _staleUntil)
        {
            return;
        }

        _staleUntil = double.NaN;
        var gone = new List<WorldEntity>();
        foreach (var entity in _entities.Values)
        {
            if (entity.Stale)
            {
                gone.Add(entity);
            }
        }

        foreach (var entity in gone)
        {
            _entities.Remove(entity.Id);
            Disappeared?.Invoke(entity);
        }
    }

    /// <summary>새 존 — 표를 비운다 (모두 Disappeared).</summary>
    public void Reset(ZoneInfo zone)
    {
        Clear();
        Width = Math.Max(1, (int)zone.Width);
        Height = Math.Max(1, (int)zone.Height);
        TickRate = Math.Max(1, (int)zone.TickRate);
        _tickOffset = double.NaN;
    }

    public void Clear()
    {
        _staleUntil = double.NaN;
        if (_entities.Count == 0)
        {
            return;
        }

        var gone = new List<WorldEntity>(_entities.Values);
        _entities.Clear();
        foreach (var entity in gone)
        {
            Disappeared?.Invoke(entity);
        }
    }

    public void Apply(AoiUpdate update)
    {
        Observe(update.Tick);
        foreach (var id in update.Disappear)
        {
            if (_entities.TryGetValue(id, out var entity))
            {
                _entities.Remove(id);
                Disappeared?.Invoke(entity);
            }
        }

        foreach (var state in update.Appear)
        {
            Upsert(state, update.Tick);
        }

        RemoveStale();

        foreach (var delta in update.Updates)
        {
            if (!_entities.TryGetValue(delta.Id, out var entity))
            {
                continue;
            }

            entity.Apply(delta, update.Tick, delta.X is { } qx ? DecodeX(qx) : (float?)null, delta.Z is { } qz ? DecodeZ(qz) : (float?)null);
        }
    }

    public void Apply(EntityInfos infos)
    {
        foreach (var info in infos.Entities)
        {
            if (_entities.TryGetValue(info.Id, out var entity))
            {
                entity.Set(info);
                InfoChanged?.Invoke(entity);
            }
        }
    }

    public void Apply(EntitySnapshot snapshot)
    {
        Observe(snapshot.Tick);
        foreach (var state in snapshot.Entities)
        {
            Upsert(state, snapshot.Tick);
        }
    }

    private void Upsert(EntityState state, uint tick)
    {
        var isNew = !_entities.TryGetValue(state.Id, out var entity);
        if (isNew)
        {
            entity = new WorldEntity(state.Id);
            _entities[state.Id] = entity;
        }

        entity!.Stale = false;
        entity.Set(state, tick, DecodeX(state.X), DecodeZ(state.Z));
        if (isNew)
        {
            Appeared?.Invoke(entity);
        }
    }

    /// <summary>서버 틱 시계: 새 틱이 어림보다 앞이면 바로 맞추고, 뒤면(늦게 온 패킷) 천천히 따라간다.</summary>
    private void Observe(uint tick)
    {
        if (tick > LatestTick)
        {
            LatestTick = tick;
        }

        var offset = tick - Now * TickRate;
        _tickOffset = double.IsNaN(_tickOffset) || offset > _tickOffset ? offset : _tickOffset + (offset - _tickOffset) * 0.05;
    }

    private double Now => _clock.Elapsed.TotalSeconds;
}

/// <summary>
/// 내 캐릭터의 이동 예측 · 보정: 입력을 바로 반영해(<see cref="X"/>, <see cref="Z"/>) 보내고, 서버의 <c>MoveAck</c> 로 확인한다.
/// 서버가 고쳤으면(corrected — 너무 빠름 · 벽) 서버 위치로 돌아가고 아직 확인 안 된 입력은 버린다 (보낸 좌표가 절대 위치라 서버도 차례로 고친다).
/// </summary>
public sealed class MovementPredictor
{
    private readonly Queue<ushort> _pending = new();
    private ushort _seq;
    private ushort? _lastAck;

    /// <summary>예측한 내 위치 (m) — 그릴 때 쓴다.</summary>
    public float X { get; private set; }

    public float Z { get; private set; }

    /// <summary>서버가 확인한 마지막 위치.</summary>
    public float ConfirmedX { get; private set; }

    public float ConfirmedZ { get; private set; }

    /// <summary>서버가 고친 횟수.</summary>
    public int Corrections { get; private set; }

    /// <summary>확인을 기다리는 입력 수.</summary>
    public int Pending => _pending.Count;

    /// <summary>입장 · 존 이동 때 서버 위치로.</summary>
    public void Reset(float x, float z)
    {
        X = ConfirmedX = x;
        Z = ConfirmedZ = z;
        _pending.Clear();
        _lastAck = null;
    }

    /// <summary>새 입력: 위치를 바로 반영하고 순번을 돌려준다 (보낼 MoveInput 의 Seq).</summary>
    public ushort Predict(float x, float z)
    {
        X = x;
        Z = z;
        _seq = unchecked((ushort)(_seq + 1));
        _pending.Enqueue(_seq);
        while (_pending.Count > 256)
        {
            _pending.Dequeue();
        }

        return _seq;
    }

    /// <summary>서버 확인. 이미 본 순번 · 더 오래된 순번은 무시한다 (UDP 는 같은 확인이 두 번, 순서가 바뀌어 올 수 있다).</summary>
    public void Acknowledge(ushort seq, float x, float z, bool corrected)
    {
        if (_lastAck is { } last && unchecked((short)(seq - last)) <= 0)
        {
            return;
        }

        _lastAck = seq;
        while (_pending.Count > 0 && (short)(_pending.Peek() - seq) <= 0)
        {
            _pending.Dequeue();
        }

        ConfirmedX = x;
        ConfirmedZ = z;
        if (corrected)
        {
            Corrections++;
            _pending.Clear();
            X = x;
            Z = z;
        }
    }
}
