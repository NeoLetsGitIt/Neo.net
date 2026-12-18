namespace Neo.World.Zones;

/// <summary>
/// 전투 규칙 (<c>Neo:World:Combat</c>, §11-A ① 탭 타깃): 스킬 · 몬스터 종류는 데이터, 판정은 존 서버(서버 권위).
/// 스킬 · 몬스터를 비워 두면 <see cref="Skills"/> 는 기본 두 개(공격 · 강타), 몬스터는 없다.
/// </summary>
public sealed class WorldCombatOptions
{
    /// <summary>전역 쿨다운 (ms) — <see cref="SkillDefinition.TriggersGlobalCooldown"/> 인 스킬을 쓴 뒤 아무 스킬도 못 쓰는 시간.</summary>
    public int GlobalCooldownMs { get; set; } = 1000;

    /// <summary>플레이어 최대 HP (장비 · 레벨 보정 전).</summary>
    public int PlayerMaxHp { get; set; } = 100;

    /// <summary>플레이어 기본 공격력 — 피해 × (100 + 공격력) / 100.</summary>
    public int PlayerAttack { get; set; }

    /// <summary>플레이어 기본 방어력 — 받는 피해에서 뺀다 (최소 1).</summary>
    public int PlayerDefense { get; set; }

    /// <summary>죽은 뒤 부활(<c>Respawn</c>)할 수 있을 때까지 (초).</summary>
    public double PlayerRespawnSeconds { get; set; } = 5;

    /// <summary>전투가 이만큼 없으면 (초) HP 가 찬다.</summary>
    public double OutOfCombatSeconds { get; set; } = 6;

    /// <summary>전투 밖에서 초당 회복 (최대 HP 의 %).</summary>
    public double RegenPercentPerSecond { get; set; } = 5;

    /// <summary>치명타 확률 (0~1) · 배율.</summary>
    public double CritChance { get; set; } = 0.1;

    public double CritMultiplier { get; set; } = 1.5;

    /// <summary>사거리 여유 (m) — 이동 지연으로 조금 벗어난 것은 봐준다.</summary>
    public float RangeSlack { get; set; } = 0.75f;

    /// <summary>스킬 정의. 비우면 <see cref="DefaultSkills"/>.</summary>
    public List<SkillDefinition> Skills { get; set; } = [];

    /// <summary>몬스터 종류. 존의 <see cref="ZoneDefinition.Monsters"/> 가 <see cref="MonsterDefinition.Id"/> 로 고른다.</summary>
    public List<MonsterDefinition> Monsters { get; set; } = [];

    /// <summary>스킬을 비웠을 때: 1 공격 (근접, 쿨다운 없음) · 2 강타 (근접, 6초).</summary>
    public static IReadOnlyList<SkillDefinition> DefaultSkills { get; } =
    [
        new() { Id = 1, Name = "공격", Range = 3, DamageMin = 8, DamageMax = 12 },
        new() { Id = 2, Name = "강타", Range = 3, DamageMin = 20, DamageMax = 30, CooldownMs = 6000 },
    ];

    internal IReadOnlyList<SkillDefinition> ResolvedSkills => Skills.Count > 0 ? Skills : DefaultSkills;

    internal void Validate()
    {
        if (GlobalCooldownMs < 0 || PlayerMaxHp < 1 || PlayerRespawnSeconds < 0 || OutOfCombatSeconds < 0 || RegenPercentPerSecond < 0
            || CritChance is < 0 or > 1 || CritMultiplier < 1 || RangeSlack < 0)
        {
            throw new InvalidOperationException("Neo:World:Combat 의 값을 확인하세요 (GlobalCooldownMs · PlayerMaxHp · 시간은 0 이상, CritChance 0~1, CritMultiplier 1 이상).");
        }

        var ids = new HashSet<ushort>();
        foreach (var skill in ResolvedSkills)
        {
            if (skill.Id == 0 || !ids.Add(skill.Id) || skill.Range <= 0 || skill.DamageMin < 0 || skill.DamageMax < skill.DamageMin || skill.CooldownMs < 0)
            {
                throw new InvalidOperationException($"Neo:World:Combat:Skills: 스킬 {skill.Id} — Id 는 1 이상 · 겹치지 않게, Range > 0, 0 ≤ DamageMin ≤ DamageMax, CooldownMs ≥ 0.");
            }
        }

        var monsters = new HashSet<int>();
        foreach (var monster in Monsters)
        {
            if (!monsters.Add(monster.Id) || monster.MaxHp < 1 || monster.DamageMax < monster.DamageMin || monster.DamageMin < 0
                || monster.AttackRange <= 0 || monster.AttackCooldownMs < 1 || monster.Speed <= 0 || monster.AggroRadius < 0
                || monster.LeashRadius <= monster.AggroRadius || monster.RespawnSeconds < 0)
            {
                throw new InvalidOperationException($"Neo:World:Combat:Monsters: 몬스터 {monster.Id} — Id 는 겹치지 않게, MaxHp ≥ 1, 0 ≤ DamageMin ≤ DamageMax, AttackRange · Speed > 0, AttackCooldownMs ≥ 1, LeashRadius > AggroRadius ≥ 0.");
            }
        }
    }
}

/// <summary>스킬 하나 (타깃 하나에 즉시 피해 — 시전 시간 · 범위 공격은 다음 단계).</summary>
public sealed class SkillDefinition
{
    public ushort Id { get; set; }

    public string Name { get; set; } = "";

    /// <summary>사거리 (m, 중심 사이 거리).</summary>
    public float Range { get; set; } = 3;

    public int DamageMin { get; set; } = 1;

    public int DamageMax { get; set; } = 1;

    /// <summary>이 스킬의 쿨다운 (ms). 0 이면 전역 쿨다운만.</summary>
    public int CooldownMs { get; set; }

    /// <summary>쓰면 전역 쿨다운이 돈다 (그리고 전역 쿨다운 중에는 못 쓴다).</summary>
    public bool TriggersGlobalCooldown { get; set; } = true;
}

/// <summary>몬스터 종류.</summary>
public sealed class MonsterDefinition
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public int MaxHp { get; set; } = 50;

    public int DamageMin { get; set; } = 3;

    public int DamageMax { get; set; } = 6;

    public int Defense { get; set; }

    /// <summary>공격 사거리 (m).</summary>
    public float AttackRange { get; set; } = 2;

    public int AttackCooldownMs { get; set; } = 2000;

    /// <summary>이동 속도 (m/s).</summary>
    public float Speed { get; set; } = 4;

    /// <summary>이 거리 안의 플레이어를 먼저 공격한다 (m). 0 이면 맞기 전에는 공격하지 않는다.</summary>
    public float AggroRadius { get; set; } = 8;

    /// <summary>자기 자리에서 이만큼 멀어지면 (m) 쫓기를 그만두고 돌아간다 (돌아가는 동안 무적, 도착하면 HP 가 찬다).</summary>
    public float LeashRadius { get; set; } = 30;

    /// <summary>죽은 뒤 다시 생길 때까지 (초).</summary>
    public double RespawnSeconds { get; set; } = 15;
}

/// <summary>존에 몬스터를 놓는 자리: 종류 · 수 · 중심 · 반경 (반경 안의 막히지 않은 곳에 흩어 놓는다).</summary>
public sealed class ZoneMonsterSpawn
{
    public int Type { get; set; }

    public int Count { get; set; } = 1;

    public float X { get; set; }

    public float Z { get; set; }

    public float Radius { get; set; } = 10;
}

/// <summary><c>SkillResult.code</c>.</summary>
public static class SkillResultCodes
{
    public const byte Ok = 0;
    public const byte UnknownSkill = 1;
    public const byte NoTarget = 2;
    public const byte TargetDead = 3;
    public const byte OutOfRange = 4;
    public const byte Cooldown = 5;
    public const byte GlobalCooldown = 6;
    public const byte Dead = 7;
    public const byte NotVisible = 8;
    public const byte InvalidTarget = 9;
}

/// <summary><c>CombatEvent.flags</c>.</summary>
public static class CombatFlags
{
    public const byte Critical = 1;
    public const byte Killed = 2;
}

/// <summary><c>EntityState.anim</c>.</summary>
public static class EntityAnim
{
    public const byte Idle = 0;
    public const byte Move = 1;
    public const byte Attack = 2;
    public const byte Dead = 3;
}
