using Neo.World.Protocol;

namespace Neo.World.Zones;

/// <summary>
/// 전투 (M6, §11-A ① 탭 타깃): 타깃 고르기 · 스킬(쿨다운 · 전역 쿨다운) · 피해 · 죽음 · 부활 · 전투 밖 회복.
/// 판정은 모두 존 틱에서 (서버 권위) — 클라이언트는 타깃 · 스킬 ID 만 보낸다. 메시지 객체는 존마다 하나를 다시 쓴다 (할당 없음).
/// </summary>
public sealed partial class Zone
{
    private readonly WorldCombatOptions _combat;
    private readonly SkillDefinition[] _skills;
    private readonly uint[] _skillCooldownTicks;
    private readonly uint _gcdTicks;
    private readonly uint _respawnTicks;
    private readonly uint _outOfCombatTicks;
    private readonly SkillResult _skillResult = new();
    private readonly CombatEvent _combatEvent = new();
    private readonly TargetInfo _targetInfo = new();
    private readonly Vitals _vitals = new();
    private readonly Died _died = new();
    private readonly Respawned _respawned = new();

    /// <summary>플레이어가 몬스터를 잡았다 (존 틱 스레드 — 오래 걸리는 일은 넘긴다): 존, 잡은 세션, 몬스터 종류, 몬스터 엔터티 ID.</summary>
    internal Action<Zone, long, MonsterDefinition, uint, IReadOnlyList<long>>? MonsterKilled { get; set; }

    // 몬스터를 잡았을 때 나눌 파티원 (잡은 사람 먼저, 세션 ID) — 틱마다 다시 쓴다 (할당 없음). 받는 쪽은 부른 동안만 읽는다
    private readonly List<long> _shares = new(8);
    private readonly float _shareRadius2;

    /// <summary>스킬 정의 (설정 순서).</summary>
    public IReadOnlyList<SkillDefinition> Skills => _skills;

    private uint TicksOf(double milliseconds) => milliseconds <= 0 ? 0 : (uint)Math.Ceiling(milliseconds * Definition.TickRate / 1000.0);

    private uint MillisecondsOf(uint ticks) => (uint)((ulong)ticks * 1000 / (uint)Definition.TickRate);

    private int SkillIndex(ushort id)
    {
        for (var i = 0; i < _skills.Length; i++)
        {
            if (_skills[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private void InitPlayerCombat(int slot)
    {
        _store.MaxHp[slot] = _store.Hp[slot] = _combat.PlayerMaxHp;
        _store.Attack[slot] = _combat.PlayerAttack;
        _store.Defense[slot] = _combat.PlayerDefense;
        _store.SkillReady[slot] = new uint[_skills.Length];
    }

    /// <summary>타깃 고르기: 시야 안(관찰자가 알고 있는) · 살아 있는 플레이어 · 몬스터, 또는 자기 자신. 아니면 지우고 TargetInfo(0).</summary>
    private void SelectTarget(in ZoneCommand command)
    {
        if (!_slotBySession.TryGetValue(command.Session.Id, out var slot))
        {
            return;
        }

        _store.TargetSlot[slot] = -1;
        _store.TargetId[slot] = 0;
        _store.SentTargetHp[slot] = -1;
        if (command.Target != 0 && _store.TryGetSlot(command.Target, out var target) && CanSelect(slot, target))
        {
            _store.TargetSlot[slot] = target;
            _store.TargetId[slot] = command.Target;
            return; // TargetInfo 는 틱 끝에 (SendCombatState)
        }

        SendNoTarget(slot);
    }

    private bool CanSelect(int slot, int target)
        => _store.Kind[target] is EntityKind.Player or EntityKind.Monster
            && (target == slot || _store.Observer[slot]!.Known.ContainsKey(_store.Ids[target]));

    private void SendNoTarget(int slot)
    {
        _targetInfo.TargetId = 0;
        _targetInfo.Kind = 0;
        _targetInfo.Hp = 0;
        _targetInfo.MaxHp = 0;
        _store.Session[slot]!.Send(_targetInfo);
    }

    private void UseSkill(in ZoneCommand command, uint tick)
    {
        if (!_slotBySession.TryGetValue(command.Session.Id, out var slot) || _leaving.Contains(command.Session.Id))
        {
            return;
        }

        var index = SkillIndex(command.Skill);
        var code = CheckSkill(slot, index, command.Target, tick, out var target);
        if (code == SkillResultCodes.Ok)
        {
            var skill = _skills[index];
            _store.SkillReady[slot]![index] = tick + _skillCooldownTicks[index];
            if (skill.TriggersGlobalCooldown)
            {
                _store.GcdTick[slot] = tick + _gcdTicks;
            }

            _store.TargetSlot[slot] = target;
            if (_store.TargetId[slot] != _store.Ids[target])
            {
                _store.TargetId[slot] = _store.Ids[target];
                _store.SentTargetHp[slot] = -1;
            }

            _store.Anim[slot] = EntityAnim.Attack;
            FaceTowards(slot, _store.X[target], _store.Z[target]);
            var (amount, critical) = RollDamage(skill.DamageMin, skill.DamageMax, _store.Attack[slot], _store.Defense[target]);
            Strike(slot, target, skill.Id, amount, critical, tick);
        }

        _skillResult.Seq = command.Seq;
        _skillResult.SkillId = command.Skill;
        _skillResult.Code = code;
        _skillResult.CooldownMs = index >= 0 ? Remaining(_store.SkillReady[slot]![index], tick) : 0;
        _skillResult.GlobalCooldownMs = Remaining(_store.GcdTick[slot], tick);
        command.Session.Send(_skillResult);
    }

    private uint Remaining(uint readyTick, uint tick) => readyTick > tick ? MillisecondsOf(readyTick - tick) : 0;

    private byte CheckSkill(int slot, int index, uint targetId, uint tick, out int target)
    {
        target = -1;
        if (_store.DeadUntil[slot] != 0)
        {
            return SkillResultCodes.Dead;
        }

        if (index < 0)
        {
            return SkillResultCodes.UnknownSkill;
        }

        var skill = _skills[index];
        if (skill.TriggersGlobalCooldown && tick < _store.GcdTick[slot])
        {
            return SkillResultCodes.GlobalCooldown;
        }

        if (tick < _store.SkillReady[slot]![index])
        {
            return SkillResultCodes.Cooldown;
        }

        if (targetId == 0)
        {
            targetId = _store.TargetId[slot];
        }

        if (targetId == 0 || !_store.TryGetSlot(targetId, out target))
        {
            return SkillResultCodes.NoTarget;
        }

        if (_store.Kind[target] != EntityKind.Monster || IsInvulnerable(target))
        {
            return SkillResultCodes.InvalidTarget; // 플레이어끼리는 (아직) 싸우지 않는다
        }

        if (_store.Hp[target] <= 0)
        {
            return SkillResultCodes.TargetDead;
        }

        if (!_store.Observer[slot]!.Known.ContainsKey(targetId))
        {
            return SkillResultCodes.NotVisible;
        }

        var range = skill.Range + _combat.RangeSlack;
        return Distance2(slot, target) > range * range ? SkillResultCodes.OutOfRange : SkillResultCodes.Ok;
    }

    private float Distance2(int a, int b)
    {
        var dx = _store.X[a] - _store.X[b];
        var dz = _store.Z[a] - _store.Z[b];
        return dx * dx + dz * dz;
    }

    private void FaceTowards(int slot, float x, float z)
    {
        var angle = MathF.Atan2(z - _store.Z[slot], x - _store.X[slot]);
        if (angle < 0)
        {
            angle += MathF.PI * 2;
        }

        _store.Yaw[slot] = (byte)(angle / (MathF.PI * 2) * 256);
    }

    /// <summary>피해: [최소, 최대] × (100 + 공격력) / 100 → 치명타 → − 방어력, 최소 1.</summary>
    private (int Amount, bool Critical) RollDamage(int min, int max, int attack, int defense)
    {
        var roll = min + _random.Next(max - min + 1);
        var amount = (double)roll * (100 + attack) / 100;
        var critical = _combat.CritChance > 0 && _random.NextDouble() < _combat.CritChance;
        if (critical)
        {
            amount *= _combat.CritMultiplier;
        }

        return (Math.Max(1, (int)Math.Round(amount) - defense), critical);
    }

    /// <summary>때린다: 상대가 이웃 존의 엔터티(유령)면 주인 존에 피해를 보낸다 — HP · 어그로 · 죽음은 거기서 정한다.</summary>
    private void Strike(int source, int target, ushort skillId, int amount, bool critical, uint tick)
    {
        _store.CombatTick[source] = tick;
        if (_store.Ghost[target] != 0)
        {
            SendTo(_store.Ghost[target], new BorderMessage
            {
                Kind = BorderMessageKind.Damage, Source = _store.Ids[source], Target = _store.Ids[target], Skill = skillId, Amount = amount,
                Flags = critical ? CombatFlags.Critical : (byte)0,
            });
            return;
        }

        ApplyDamage(source, _store.Ids[source], target, skillId, amount, critical, tick);
    }

    /// <param name="source">때린 엔터티의 슬롯 (이웃 존의 것이면 유령). 이 존이 모르면 -1.</param>
    /// <param name="sourceId">때린 엔터티의 ID.</param>
    private void ApplyDamage(int source, uint sourceId, int target, ushort skillId, int amount, bool critical, uint tick)
    {
        var hp = Math.Max(0, _store.Hp[target] - amount);
        _store.Hp[target] = hp;
        _store.CombatTick[target] = tick;

        _combatEvent.SourceId = sourceId;
        _combatEvent.TargetId = _store.Ids[target];
        _combatEvent.SkillId = skillId;
        _combatEvent.Amount = (uint)amount;
        _combatEvent.Flags = (byte)((critical ? CombatFlags.Critical : 0) | (hp == 0 ? CombatFlags.Killed : 0));
        _combatEvent.TargetHpPct = _store.HpPct(target);
        SendNear(_store.X[target], _store.Z[target], _combatEvent);
        RelayNear(new BorderMessage
        {
            Kind = BorderMessageKind.CombatEvent, Source = sourceId, Target = _combatEvent.TargetId, Skill = skillId, Amount = amount, Flags = _combatEvent.Flags, HpPct = _combatEvent.TargetHpPct,
        }, _store.X[target], _store.Z[target]);

        if (_store.Kind[target] == EntityKind.Monster && source >= 0)
        {
            OnMonsterHit(target, source, tick);
        }

        if (hp == 0)
        {
            Kill(target, source, sourceId, tick);
        }
    }

    private void Kill(int target, int killer, uint killerId, uint tick)
    {
        _store.Anim[target] = EntityAnim.Dead;
        if (_store.Kind[target] == EntityKind.Player)
        {
            var wait = Math.Max(1u, _respawnTicks);
            _store.DeadUntil[target] = tick + wait;
            _died.KillerId = killerId;
            _died.RespawnMs = MillisecondsOf(wait);
            _store.Session[target]!.Send(_died);
            return;
        }

        MonsterDied(target, killer, tick);
    }

    /// <summary>레벨 · 장비 능력치. 최대 HP 가 오르면 오른 만큼 HP 도 (죽어 있으면 그대로), 내리면 넘친 HP 를 자른다.</summary>
    private void SetStats(long sessionId, ZonePlayerStats stats)
    {
        if (!_slotBySession.TryGetValue(sessionId, out var slot))
        {
            return;
        }

        var grow = Math.Max(0, stats.MaxHp - _store.MaxHp[slot]);
        _store.MaxHp[slot] = Math.Max(1, stats.MaxHp);
        _store.Attack[slot] = stats.Attack;
        _store.Defense[slot] = stats.Defense;
        if (stats.Appearance is { } look)
        {
            _store.SetInfo(slot, 0, look.Level, look.Name, look.Weapon, look.Armor);
        }

        if (_store.DeadUntil[slot] == 0)
        {
            _store.Hp[slot] = Math.Clamp(_store.Hp[slot] + grow, 1, _store.MaxHp[slot]);
        }

        _store.SentHp[slot] = -1; // 최대 HP 가 바뀌었을 수 있다 — Vitals 를 다시
    }

    /// <summary>부활: 기다릴 시간이 지났으면 부활 지점에서 HP 가 찬 채로.</summary>
    private void Respawn(in ZoneCommand command, uint tick)
    {
        if (!_slotBySession.TryGetValue(command.Session.Id, out var slot) || _store.DeadUntil[slot] == 0 || tick < _store.DeadUntil[slot])
        {
            return;
        }

        var (x, z) = RespawnPoint();
        _store.DeadUntil[slot] = 0;
        _store.Hp[slot] = _store.MaxHp[slot];
        _store.Anim[slot] = EntityAnim.Idle;
        _store.CombatTick[slot] = 0;
        _store.MoveBudget[slot] = _budgetCap; // 입장과 같이 — 부활 직후 틱이 밀려도 정상 걸음은 보정되지 않는다
        _store.X[slot] = x;
        _store.Z[slot] = z;

        _respawned.X = _aoi.QX(x);
        _respawned.Z = _aoi.QZ(z);
        _respawned.Hp = (uint)_store.Hp[slot];
        _respawned.MaxHp = (uint)_store.MaxHp[slot];
        command.Session.Send(_respawned);
    }

    private (float X, float Z) RespawnPoint()
    {
        if (Definition.RespawnX is { } rx && Definition.RespawnZ is { } rz && !_collision.IsBlocked(rx, rz))
        {
            return (rx, rz);
        }

        return SpawnPoint();
    }

    /// <summary>초마다: 전투 밖(<see cref="WorldCombatOptions.OutOfCombatSeconds"/>)인 살아 있는 플레이어 · 쉬는 몬스터의 HP 를 채운다.</summary>
    private void Regenerate(uint tick)
    {
        if (tick % (uint)Definition.TickRate != 0 || _combat.RegenPercentPerSecond <= 0)
        {
            return;
        }

        for (var slot = 0; slot < _store.High; slot++)
        {
            if (!_store.Alive[slot] || _store.Ghost[slot] != 0 || _store.Hp[slot] <= 0 || _store.Hp[slot] >= _store.MaxHp[slot]
                || _store.Kind[slot] is not (EntityKind.Player or EntityKind.Monster)
                || tick - _store.CombatTick[slot] < _outOfCombatTicks)
            {
                continue;
            }

            var heal = Math.Max(1, (int)(_store.MaxHp[slot] * _combat.RegenPercentPerSecond / 100));
            _store.Hp[slot] = Math.Min(_store.MaxHp[slot], _store.Hp[slot] + heal);
        }
    }

    /// <summary>틱 끝 · 플레이어마다: 내 HP(Vitals)와 타깃 HP(TargetInfo)가 바뀌었으면 보낸다. 타깃이 사라지거나 시야 밖이면 지운다.</summary>
    private void SendCombatState(int slot)
    {
        var session = _store.Session[slot]!;
        if (_store.Hp[slot] != _store.SentHp[slot])
        {
            _store.SentHp[slot] = _store.Hp[slot];
            _vitals.Hp = (uint)_store.Hp[slot];
            _vitals.MaxHp = (uint)_store.MaxHp[slot];
            session.Send(_vitals);
        }

        var id = _store.TargetId[slot];
        if (id == 0)
        {
            return;
        }

        var target = _store.TargetSlot[slot];
        if (!_store.Is(target, id) || !CanSelect(slot, target))
        {
            _store.TargetSlot[slot] = -1;
            _store.TargetId[slot] = 0;
            _store.SentTargetHp[slot] = -1;
            SendNoTarget(slot);
            return;
        }

        if (_store.Hp[target] != _store.SentTargetHp[slot])
        {
            _store.SentTargetHp[slot] = _store.Hp[target];
            _targetInfo.TargetId = id;
            _targetInfo.Kind = (byte)_store.Kind[target];
            _targetInfo.Hp = (uint)_store.Hp[target];
            _targetInfo.MaxHp = (uint)_store.MaxHp[target];
            session.Send(_targetInfo);
        }
    }

    /// <summary>(x, z) 의 시야 반경 안 플레이어에게 (AOI 격자 3×3 — 채팅 주변과 같다).</summary>
    private void SendNear(float x, float z, IWorldMessage message)
    {
        var radius = Definition.ViewRadius * Definition.ViewRadius;
        var (x0, z0, x1, z1) = Grid.Neighborhood(Grid.CellOf(x, z));
        for (var cz = z0; cz <= z1; cz++)
        {
            for (var cx = x0; cx <= x1; cx++)
            {
                var members = Grid.Members(cz * Grid.Columns + cx);
                for (var i = 0; i < members.Count; i++)
                {
                    var slot = members[i];
                    if (_store.Kind[slot] != EntityKind.Player)
                    {
                        continue;
                    }

                    var (dx, dz) = (_store.X[slot] - x, _store.Z[slot] - z);
                    if (dx * dx + dz * dz <= radius)
                    {
                        _store.Session[slot]?.Send(message);
                    }
                }
            }
        }
    }
}
