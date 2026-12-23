using System.Diagnostics;
using System.Threading.Channels;
using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 존 하나 = 액터 (§8.1): <b>한 스레드(틱 워커)에서만</b> 돈다 — 존 안의 게임 로직에는 잠금이 없다.
/// I/O 스레드는 <see cref="TryEnqueue"/> 로 입력 큐(단일 소비자)에 넣기만 하고, 틱이 큐를 비운다.
/// 틱 순서: 입력(이동 · 스킬) → 골드 → 몬스터 AI → 회복 → 이동(NPC) · AOI 셀 갱신 → 관찰자별 송신(AOI · HP · 타깃) → 세션 flush.
/// </summary>
public sealed partial class Zone
{
    private readonly Channel<ZoneCommand> _input;
    private readonly Dictionary<long, int> _slotBySession = new();
    private readonly HashSet<long> _leaving = [];
    private readonly EntityStore _store;
    private readonly CollisionGrid _collision;
    private readonly AoiSystem _aoi;
    private readonly Random _random;
    private readonly float _dt;
    private readonly float _budgetPerTick;
    private readonly float _budgetCap;
    private readonly EnterResult _enterResult = new();
    private readonly ZoneInfo _zoneInfo = new();
    private int[] _players = new int[64];
    private int _playerCount;
    private int _droppedInputs;

    internal Zone(ZoneId id, ZoneDefinition definition, WorldOptions options, int seed = 1)
    {
        definition.Validate();
        Id = id;
        Definition = definition;
        _place = id.IsInstance ? null : options.PlaceOf(id.MapId);
        if (_place is not null)
        {
            _originX = _place.OriginX;
            _originZ = _place.OriginZ;
            _borders = [.. _place.Neighbors.Select((n, i) => new ZoneBorder(n, i))];
        }

        _combat = options.Combat;
        _shareRadius2 = options.Party.ShareRadius * options.Party.ShareRadius;
        _skills = [.. _combat.ResolvedSkills];
        _store = new EntityStore(definition.MaxPlayers + definition.Npcs + definition.GoldPickups + definition.Monsters.Sum(m => m.Count) + 16, _place?.Count ?? 1, _place?.Index ?? 0);
        _collision = new CollisionGrid(definition, _place);
        Grid = new AoiGrid(definition.Width, definition.Height, definition.ViewRadius, _borders.Length > 0 ? _place!.Depth : 0);
        _aoi = new AoiSystem(definition, options.Aoi, options.Udp, _place);
        _random = new Random(seed);
        _dt = 1f / definition.TickRate;
        _skillCooldownTicks = [.. _skills.Select(s => TicksOf(s.CooldownMs))];
        _gcdTicks = TicksOf(_combat.GlobalCooldownMs);
        _respawnTicks = TicksOf(_combat.PlayerRespawnSeconds * 1000);
        _outOfCombatTicks = TicksOf(_combat.OutOfCombatSeconds * 1000);

        // 이동 예산: 틱마다 최대 속도 × dt (+15% — 네트워크 지터), 최대 0.5초분까지 모아 둔다
        _budgetPerTick = definition.MaxSpeed * _dt * 1.15f;
        _budgetCap = definition.MaxSpeed * 0.5f;
        _input = Channel.CreateBounded<ZoneCommand>(new BoundedChannelOptions(options.ZoneInputCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait, // TryWrite 가 false → 버린 입력으로 센다
        });

        for (var i = 0; i < definition.Npcs; i++)
        {
            SpawnNpc();
        }

        _pickups = new int[definition.GoldPickups];
        for (var i = 0; i < _pickups.Length; i++)
        {
            _pickups[i] = SpawnGold();
        }

        if (definition.Monsters.Count > 0)
        {
            _monsters = CreateMonsters();
            _pathfinder = new GridPathfinder(_collision);
            for (var i = 0; i < _monsters.Length; i++)
            {
                SpawnMonster(i);
            }
        }
    }

    private readonly int[] _pickups;
    private readonly GoldPickup _goldPickup = new();

    /// <summary>플레이어가 골드를 주웠다 (존 틱 스레드에서 — 오래 걸리는 일은 하지 않는다): 존, 세션 ID, 양.</summary>
    internal Action<Zone, long, int>? GoldPicked { get; set; }

    /// <summary>들어온 세션의 UDP 이동 채널을 연다 (없으면 TCP 만).</summary>
    internal Func<IWorldSession, Neo.World.Udp.UdpChannel?>? OpenUdp { get; set; }

    public ZoneId Id { get; }

    /// <summary>닫힌 인스턴스 (<see cref="WorldZones.TryClose"/>) — 더는 틱이 돌지 않는다.</summary>
    internal bool IsClosed { get => Volatile.Read(ref _closed); set => Volatile.Write(ref _closed, value); }

    private bool _closed;

    /// <summary>이 존을 돌리는 틱 워커.</summary>
    internal TickWorker? Worker { get; set; }

    public ZoneDefinition Definition { get; }

    /// <summary>지금까지 돈 틱 수.</summary>
    public uint Tick { get; private set; }

    /// <summary>엔터티 수 (지표용 — 다른 스레드에서 읽으면 근삿값).</summary>
    public int EntityCount => Volatile.Read(ref _entityCount);

    public int PlayerCount => Volatile.Read(ref _playerCountSnapshot);

    /// <summary>입력 큐가 가득 차 버린 입력 수.</summary>
    public int DroppedInputs => Volatile.Read(ref _droppedInputs);

    /// <summary>마지막 틱에 보낸 바이트.</summary>
    public long LastTickBytes { get; private set; }

    internal AoiGrid Grid { get; }

    internal EntityStore Store => _store;

    internal WorldMetrics? Metrics { get; set; }

    /// <summary>마지막 틱에 걸린 시간 (ms) — 틱 워커가 적는다. 서버 여유(디렉터리 배치)에 쓴다.</summary>
    public double LastTickMilliseconds
    {
        get => Volatile.Read(ref _lastTickMilliseconds);
        internal set => Volatile.Write(ref _lastTickMilliseconds, value);
    }

    private double _lastTickMilliseconds;

    /// <summary>
    /// 플레이어가 출구에 들어갔다 (존 스레드에서 불린다 — 오래 걸리는 일은 하지 말고 넘긴다). 그 뒤 이 플레이어의 이동 입력은 무시한다.
    /// </summary>
    internal Action<Zone, long, ZoneExit>? ExitReached { get; set; }

    private int _entityCount;
    private int _playerCountSnapshot;

    /// <summary>I/O 스레드에서: 입력을 큐에 넣는다 (할당 없음). 가득 차면 버리고 false.</summary>
    internal bool TryEnqueue(in ZoneCommand command)
    {
        if (_input.Writer.TryWrite(command))
        {
            return true;
        }

        Interlocked.Increment(ref _droppedInputs);
        return false;
    }

    /// <summary>틱 하나 (존 스레드 — 틱 워커 또는 테스트).</summary>
    internal void RunTick()
    {
        var tick = ++Tick;

        // 0) 이웃 존에서 온 것 (심리스 대륙): 넘어온 플레이어 · 피해 → 유령
        if (_borders.Length > 0)
        {
            ReadBorders(tick);
        }

        // 1) 입력
        for (var i = 0; i < _playerCount; i++)
        {
            var slot = _players[i];
            if (_store.MoveBudget[slot] < _budgetCap) // 다른 서버에서 넘어온 사람은 넘어오는 동안의 몫만큼 더 갖고 있을 수 있다
            {
                _store.MoveBudget[slot] = MathF.Min(_budgetCap, _store.MoveBudget[slot] + _budgetPerTick);
            }

            if (_store.Anim[slot] == EntityAnim.Attack && tick - _store.CombatTick[slot] > (uint)Definition.TickRate)
            {
                _store.Anim[slot] = EntityAnim.Idle; // 공격 동작은 1초
            }
        }

        while (_input.Reader.TryRead(out var command))
        {
            if (_borders.Length > 0 && command.Kind != ZoneCommandKind.Join && !_slotBySession.ContainsKey(command.Session.Id) && !Arrived(command, tick))
            {
                continue; // 이웃 존으로 넘어간 플레이어의 것 — 그 존으로 보냈다
            }

            switch (command.Kind)
            {
                case ZoneCommandKind.Join:
                    Join(command.Session, command.Payload as ZoneJoinRequest, tick);
                    break;
                case ZoneCommandKind.Leave:
                    var left = PositionOf(command.Session.Id);
                    Leave(command.Session.Id, tick);
                    (command.Payload as TaskCompletionSource<ZonePosition?>)?.TrySetResult(left);
                    break;
                case ZoneCommandKind.Position:
                    ((TaskCompletionSource<ZonePosition?>)command.Payload!).TrySetResult(PositionOf(command.Session.Id));
                    break;
                case ZoneCommandKind.Reattach:
                    var reattach = (ZoneReattachRequest)command.Payload!;
                    reattach.Done.TrySetResult(Reattach(reattach.OldSessionId, command.Session, tick));
                    break;
                case ZoneCommandKind.Move:
                    Move(command, tick);
                    break;
                case ZoneCommandKind.Chat:
                    Chat(command.Session.Id, (ZoneChat)command.Payload!);
                    break;
                case ZoneCommandKind.SelectTarget:
                    SelectTarget(command);
                    break;
                case ZoneCommandKind.UseSkill:
                    UseSkill(command, tick);
                    break;
                case ZoneCommandKind.Respawn:
                    Respawn(command, tick);
                    break;
                case ZoneCommandKind.Stats:
                    SetStats(command.Session.Id, (ZonePlayerStats)command.Payload!);
                    break;
                case ZoneCommandKind.Party:
                    if (_slotBySession.TryGetValue(command.Session.Id, out var member))
                    {
                        _store.Party[member] = command.Payload as PartyLink;
                    }

                    break;
                case ZoneCommandKind.Adopt:
                    Adopt((PlayerHandoff)command.Payload!, tick);
                    break;
                case ZoneCommandKind.BorderReady:
                    if (_crossing.TryGetValue(command.Session.Id, out var crossing) && _borders[crossing.Mark - 1].Neighbor.MapId == command.Target)
                    {
                        _crossing[command.Session.Id] = (crossing.Mark, true);
                    }

                    break;
                case ZoneCommandKind.Deliver:
                    if (_slotBySession.TryGetValue(command.Session.Id, out var to))
                    {
                        _store.Session[to]!.Send((IWorldMessage)command.Payload!);
                    }

                    break;
            }
        }

        // 1.5) 골드 줍기 (움직인 뒤 위치로)
        if (_pickups.Length > 0)
        {
            CollectGold(tick);
        }

        // 1.6) 몬스터 AI · 회복
        if (_monsters.Length > 0)
        {
            UpdateMonsters(tick);
        }

        Regenerate(tick);

        // 2) 시뮬레이션 (NPC 배회) + 3) AOI 셀 갱신
        for (var slot = 0; slot < _store.High; slot++)
        {
            if (!_store.Alive[slot])
            {
                continue;
            }

            if (_store.Kind[slot] == EntityKind.Npc && _store.Ghost[slot] == 0)
            {
                MoveNpc(slot);
            }

            var cell = Grid.CellOf(_store.X[slot], _store.Z[slot]);
            if (cell != _store.Cell[slot])
            {
                if (_store.Cell[slot] >= 0)
                {
                    Grid.Remove(slot, _store.Cell[slot], tick);
                }

                Grid.Add(slot, cell, tick);
                _store.Cell[slot] = cell;
            }
        }

        // 4) 관찰자별 송신 + 5) flush (세션마다 틱당 한 번)
        long bytes = 0;
        for (var i = 0; i < _playerCount; i++)
        {
            var slot = _players[i];
            bytes += _aoi.Update(slot, _store, Grid, tick);
            _store.Party[slot]?.Write(_store.Ids[slot], _store.X[slot] + _originX, _store.Z[slot] + _originZ, _store.HpPct(slot), _store.DeadUntil[slot] != 0);
            SendCombatState(slot);
            _store.Session[slot]!.Flush();
        }

        // 6) 경계를 넘은 플레이어를 이웃 존으로 + 경계 근처의 엔터티를 이웃에 알린다
        if (_borders.Length > 0)
        {
            CrossBorders(tick);
            PublishBorders(tick);
        }

        LastTickBytes = bytes;
        Metrics?.ZoneSent(this, bytes);
        Volatile.Write(ref _entityCount, _store.Count);
        Volatile.Write(ref _playerCountSnapshot, _playerCount);
    }

    private void Join(IWorldSession session, ZoneJoinRequest? request, uint tick)
    {
        if (_slotBySession.ContainsKey(session.Id))
        {
            return;
        }

        if (_playerCount >= Definition.MaxPlayers)
        {
            _enterResult.Ok = false;
            _enterResult.Code = EnterResultCodes.ZoneFull;
            session.Send(_enterResult);
            session.Flush();
            return;
        }

        var (sx, sz) = SpawnPoint();
        if (request is { X: { } rx, Z: { } rz } && rx >= 0 && rz >= 0 && rx < Definition.Width && rz < Definition.Height && !_collision.IsBlocked(rx, rz))
        {
            (sx, sz) = (rx, rz);
        }

        var slot = _store.Spawn(EntityKind.Player, sx, sz);
        // 서 있던 플레이어처럼 예산을 채워 두고 시작한다. 0 에서 시작하면 입장 직후 틱 하나가 밀려
        // 입력 두 개(0.6m)가 한 틱에 들어올 때 정상 속도인데도 보정된다 (존 이동 직후 걷기에서 드물게 보정 1).
        _store.MoveBudget[slot] = _budgetCap;
        InitPlayerCombat(slot);
        _store.Session[slot] = session;
        _store.Observer[slot] = new AoiObserver();
        _slotBySession[session.Id] = slot;
        AddPlayer(slot);
        SendWelcome(session, slot, tick);
    }

    private void AddPlayer(int slot)
    {
        if (_playerCount == _players.Length)
        {
            Array.Resize(ref _players, _players.Length * 2);
        }

        _players[_playerCount++] = slot;
    }

    private void RemovePlayer(int slot)
    {
        var index = Array.IndexOf(_players, slot, 0, _playerCount);
        _players[index] = _players[--_playerCount];
    }

    /// <summary>캐릭터는 그대로 두고 세션만 바꾼다. 새 세션에는 입장처럼 EnterResult · ZoneInfo 를 보내고 시야를 처음부터 다시 보낸다.</summary>
    private bool Reattach(long oldSessionId, IWorldSession session, uint tick)
    {
        if (!_slotBySession.Remove(oldSessionId, out var slot))
        {
            return false;
        }

        _leaving.Remove(oldSessionId);
        _crossing.Remove(oldSessionId); // 새 세션이 경계 가까이 있으면 다시 준비한다
        _slotBySession[session.Id] = slot;
        _store.Session[slot] = session;
        _store.Observer[slot] = new AoiObserver();
        _store.LastSeq[slot] = 0;
        _store.SentHp[slot] = -1;          // 새 세션에 HP · 타깃을 다시
        _store.SentTargetHp[slot] = -1;
        SendWelcome(session, slot, tick);
        return true;
    }

    private void SendWelcome(IWorldSession session, int slot, uint tick)
    {
        var sx = _store.X[slot];
        var sz = _store.Z[slot];
        _enterResult.Ok = true;
        _enterResult.Code = EnterResultCodes.Ok;
        _enterResult.EntityId = _store.Ids[slot];
        _enterResult.Zone = Id.MapId;
        _enterResult.Channel = Id.Channel;
        _enterResult.Tick = unchecked(tick + _store.Observer[slot]!.TickOffset);
        _enterResult.Spawn = new EntityState { Id = _store.Ids[slot], X = _aoi.QX(sx), Z = _aoi.QZ(sz), HpPct = _store.HpPct(slot), Anim = _store.Anim[slot], Kind = (byte)EntityKind.Player };
        session.Send(_enterResult);

        _zoneInfo.MapId = Id.MapId;
        _zoneInfo.Channel = Id.Channel;
        _zoneInfo.Instance = Id.Instance;
        _zoneInfo.Width = (ushort)(_place?.Width ?? Definition.Width);
        _zoneInfo.Height = (ushort)(_place?.Height ?? Definition.Height);
        _zoneInfo.Continent = _place?.Continent.Id ?? 0;
        _zoneInfo.OriginX = (ushort)_originX;
        _zoneInfo.OriginZ = (ushort)_originZ;
        _zoneInfo.ZoneWidth = (ushort)Definition.Width;
        _zoneInfo.ZoneHeight = (ushort)Definition.Height;
        _zoneInfo.ViewRadius = (ushort)Definition.ViewRadius;
        _zoneInfo.TickRate = (byte)Definition.TickRate;
        _zoneInfo.MaxSpeed = (ushort)Math.Min(ushort.MaxValue, Definition.MaxSpeed * 100);
        session.Send(_zoneInfo);
        _store.Observer[slot]!.Udp = OpenUdp?.Invoke(session);
    }

    private ZonePosition? PositionOf(long sessionId)
    {
        if (!_slotBySession.TryGetValue(sessionId, out var slot))
        {
            return null;
        }

        var (x, z) = (_store.X[slot], _store.Z[slot]);

        // 이웃 땅에 조금 들어가 있을 수 있다 — 저장하는 위치는 이 맵 안으로
        return new ZonePosition(Id, Math.Clamp(x, 0, Definition.Width - 0.01f), Math.Clamp(z, 0, Definition.Height - 0.01f))
        {
            Continent = _place?.Continent.Id ?? 0, WorldX = x + _originX, WorldZ = z + _originZ,
        };
    }

    private void Leave(long sessionId, uint tick)
    {
        _leaving.Remove(sessionId);
        _crossing.Remove(sessionId);
        if (!_slotBySession.Remove(sessionId, out var slot))
        {
            return;
        }

        if (_store.Cell[slot] >= 0)
        {
            Grid.Remove(slot, _store.Cell[slot], tick);
        }

        _store.Despawn(slot);
        RemovePlayer(slot);
    }

    /// <summary>
    /// 서버 권위 이동 (§8.2): 클라이언트가 보낸 위치를 그대로 믿지 않는다.
    /// 오래된 입력 번호 · 이동 예산(최대 속도) 초과 · 막힌 길이면 거절하고, 틱 끝에 서버 위치로 MoveAck(corrected) 를 보낸다.
    /// </summary>
    private void Move(in ZoneCommand command, uint tick)
    {
        if (!_slotBySession.TryGetValue(command.Session.Id, out var slot) || _leaving.Contains(command.Session.Id))
        {
            return;
        }

        var observer = _store.Observer[slot]!;
        if ((short)(command.Seq - _store.LastSeq[slot]) <= 0 && _store.LastSeq[slot] != 0)
        {
            // UDP: 확인을 잃은 클라이언트가 마지막 입력을 다시 보낸 것 — 같은 확인을 다시 보낸다
            if (observer.Udp is not null && command.Seq == _store.LastSeq[slot] && !observer.AckPending)
            {
                observer.AckPending = true;
                observer.AckSeq = command.Seq;
                observer.AckCorrected = observer.LastAckCorrected;
            }

            return; // 오래된 · 중복 입력
        }

        _store.LastSeq[slot] = command.Seq;
        observer.AckPending = true;
        observer.AckSeq = command.Seq;
        if (_store.DeadUntil[slot] != 0)
        {
            observer.AckCorrected = true; // 죽어 있으면 움직이지 않는다
            return;
        }

        var x0 = _store.X[slot];
        var z0 = _store.Z[slot];
        var x1 = _aoi.X(command.X);
        var z1 = _aoi.Z(command.Z);
        var dx = x1 - x0;
        var dz = z1 - z0;
        var distance = MathF.Sqrt(dx * dx + dz * dz);

        // 양자화 오차(반 칸)는 봐준다
        var slack = _aoi.Quantum;
        if (distance > _store.MoveBudget[slot] + slack || _collision.IsPathBlocked(x0, z0, x1, z1) || !CanStand(x0, z0, x1, z1))
        {
            observer.AckCorrected = true;
            return;
        }

        _store.MoveBudget[slot] = MathF.Max(0, _store.MoveBudget[slot] - distance);
        _store.X[slot] = x1;
        _store.Z[slot] = z1;
        _store.Yaw[slot] = command.Yaw;
        _store.Anim[slot] = distance > 0.01f ? EntityAnim.Move : EntityAnim.Idle;

        var exits = Definition.Exits;
        for (var i = 0; i < exits.Count; i++)
        {
            if (exits[i].Contains(x1, z1) && ExitReached is { } reached)
            {
                _leaving.Add(command.Session.Id);
                reached(this, command.Session.Id, exits[i]);
                break;
            }
        }
    }

    /// <summary>플레이어 × 골드 거리 확인 (골드는 수십 개 — 플레이어 1,000 명이어도 틱당 수만 번의 곱셈).</summary>
    private void CollectGold(uint tick)
    {
        var r2 = Definition.PickupRadius * Definition.PickupRadius;
        for (var i = 0; i < _playerCount; i++)
        {
            var player = _players[i];
            var px = _store.X[player];
            var pz = _store.Z[player];
            for (var g = 0; g < _pickups.Length; g++)
            {
                var gold = _pickups[g];
                var dx = _store.X[gold] - px;
                var dz = _store.Z[gold] - pz;
                if (dx * dx + dz * dz > r2)
                {
                    continue;
                }

                var session = _store.Session[player]!;
                _goldPickup.EntityId = _store.Ids[gold];
                _goldPickup.Amount = (uint)Definition.GoldPerPickup;
                session.Send(_goldPickup);
                GoldPicked?.Invoke(this, session.Id, Definition.GoldPerPickup);

                if (_store.Cell[gold] >= 0)
                {
                    Grid.Remove(gold, _store.Cell[gold], tick);
                }

                _store.Despawn(gold);
                _pickups[g] = SpawnGold(); // 다른 곳에 새로 (새 ID — 관찰자에게는 사라짐 + 나타남)
            }
        }
    }

    private int SpawnGold()
    {
        float x, z;
        do
        {
            x = (float)_random.NextDouble() * Definition.Width;
            z = (float)_random.NextDouble() * Definition.Height;
        }
        while (_collision.IsBlocked(x, z));

        return _store.Spawn(EntityKind.Gold, x, z);
    }

    private void SpawnNpc()
    {
        float x, z;
        do
        {
            x = (float)_random.NextDouble() * Definition.Width;
            z = (float)_random.NextDouble() * Definition.Height;
        }
        while (_collision.IsBlocked(x, z));

        var slot = _store.Spawn(EntityKind.Npc, x, z);
        PickDirection(slot);
    }

    private void MoveNpc(int slot)
    {
        if (_random.Next(60) == 0)
        {
            PickDirection(slot); // 평균 3초마다 방향을 바꾼다
        }

        var x = _store.X[slot] + _store.VX[slot] * _dt;
        var z = _store.Z[slot] + _store.VZ[slot] * _dt;
        if (x < 0 || z < 0 || x >= Definition.Width || z >= Definition.Height || _collision.IsBlocked(x, z))
        {
            _store.VX[slot] = -_store.VX[slot];
            _store.VZ[slot] = -_store.VZ[slot];
            return;
        }

        _store.X[slot] = x;
        _store.Z[slot] = z;
    }

    private void PickDirection(int slot)
    {
        var angle = (float)(_random.NextDouble() * Math.PI * 2);
        var speed = 2f + (float)_random.NextDouble() * 2f;
        _store.VX[slot] = MathF.Cos(angle) * speed;
        _store.VZ[slot] = MathF.Sin(angle) * speed;
        _store.Yaw[slot] = (byte)(angle / (Math.PI * 2) * 256);
        _store.Anim[slot] = 1;
    }

    private (float X, float Z) SpawnPoint()
    {
        var x = Definition.SpawnX ?? Definition.Width / 2;
        var z = Definition.SpawnZ ?? Definition.Height / 2;

        // 막혀 있으면 나선형으로 가까운 빈칸
        for (var r = 0f; r < MathF.Max(Definition.Width, Definition.Height) && _collision.IsBlocked(x, z); r += Definition.CollisionCellSize)
        {
            for (var a = 0; a < 16 && _collision.IsBlocked(x, z); a++)
            {
                x = Math.Clamp((Definition.SpawnX ?? Definition.Width / 2) + r * MathF.Cos(a * MathF.PI / 8), 0, Definition.Width - 0.01f);
                z = Math.Clamp((Definition.SpawnZ ?? Definition.Height / 2) + r * MathF.Sin(a * MathF.PI / 8), 0, Definition.Height - 0.01f);
            }
        }

        return (x, z);
    }

    /// <summary>테스트 · 도구: 플레이어 위치를 서버에서 바로 정한다.</summary>
    internal void Teleport(long sessionId, float x, float z)
    {
        var slot = _slotBySession[sessionId];
        _store.X[slot] = x;
        _store.Z[slot] = z;
    }

    internal bool TryGetPlayer(long sessionId, out int slot) => _slotBySession.TryGetValue(sessionId, out slot);

    /// <summary>
    /// 주변 채팅은 말한 사람 셀의 3×3 이웃(AOI 격자) 안에서 시야 반경 안의 플레이어에게, 존 채팅은 존의 모든 플레이어에게.
    /// 보낸 사람도 받는다 (서버가 받아들였다는 확인). 본문은 틱 끝 flush 로 함께 나간다.
    /// </summary>
    private void Chat(long sessionId, ZoneChat chat)
    {
        if (!_slotBySession.TryGetValue(sessionId, out var speaker))
        {
            return;
        }

        var speakerId = _store.Ids[speaker];
        var message = new ChatMessage { Channel = chat.Channel, SpeakerId = speakerId, From = chat.Speaker, To = "", Text = chat.Text };
        if (chat.Channel == Neo.World.Chat.ChatChannels.Zone)
        {
            for (var i = 0; i < _playerCount; i++)
            {
                _store.Session[_players[i]]?.Send(message);
            }

            return;
        }

        var (x, z) = (_store.X[speaker], _store.Z[speaker]);
        SendNear(x, z, message);
        RelayNear(new BorderMessage { Kind = BorderMessageKind.Say, Source = speakerId, Flags = chat.Channel, From = chat.Speaker, Text = chat.Text }, x, z);
    }

    internal static long Now() => Stopwatch.GetTimestamp();
}
