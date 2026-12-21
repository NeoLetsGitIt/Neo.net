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

    /// <summary>최고 레벨.</summary>
    public int MaxLevel { get; set; } = 50;

    /// <summary>레벨 1 → 2 에 필요한 경험치. 다음 레벨은 <see cref="ExpGrowth"/> 배씩.</summary>
    public long ExpBase { get; set; } = 100;

    public double ExpGrowth { get; set; } = 1.2;

    /// <summary>레벨마다 더하는 최대 HP · 공격력 · 방어력 (레벨 1 은 기본값 그대로).</summary>
    public int HpPerLevel { get; set; } = 10;

    public int AttackPerLevel { get; set; } = 2;

    public int DefensePerLevel { get; set; } = 1;

    /// <summary>가방 칸 수 — 한 캐릭터가 가질 수 있는 아이템 종류 수 (0 = 제한 없음). 거래 · 퀘스트 보상이 넘기지 않는다 (몬스터 드롭은 막지 않는다).</summary>
    public int BagSlots { get; set; }

    /// <summary>아이템 정의 (장비 · 드롭). 원장 코드는 <see cref="ItemDefinition.Code"/> (기본 <c>item.{Id}</c>).</summary>
    public List<ItemDefinition> Items { get; set; } = [];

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

    /// <summary>이 레벨에서 다음 레벨까지 필요한 경험치 (최고 레벨이면 0).</summary>
    public long ExpToNext(int level)
        => level >= MaxLevel ? 0 : Math.Max(1, (long)Math.Round(ExpBase * Math.Pow(ExpGrowth, Math.Max(0, level - 1))));

    public ItemDefinition? FindItem(ushort id) => Items.Find(i => i.Id == id);

    public ItemDefinition? FindItem(string code) => Items.Find(i => string.Equals(i.ResolvedCode, code, StringComparison.Ordinal));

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

        if (MaxLevel < 1 || ExpBase < 1 || ExpGrowth < 1 || HpPerLevel < 0 || AttackPerLevel < 0 || DefensePerLevel < 0)
        {
            throw new InvalidOperationException("Neo:World:Combat: MaxLevel · ExpBase 는 1 이상, ExpGrowth 는 1 이상, 레벨당 능력치는 0 이상이어야 합니다.");
        }

        var items = new HashSet<ushort>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Items)
        {
            if (item.Id == 0 || !items.Add(item.Id) || !codes.Add(item.ResolvedCode) || item.Slot > EquipSlots.Accessory || item.Bind > ItemBinds.Character
                || item.ResolvedCode.Length > 64 || item.ResolvedCode.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-')))
            {
                throw new InvalidOperationException($"Neo:World:Combat:Items: 아이템 {item.Id} — Id 는 1 이상 · 겹치지 않게, Code 는 겹치지 않는 1~64자 [A-Za-z0-9._:-], Slot 은 0~3, Bind 는 0~2.");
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

            if (monster.Exp < 0 || monster.GoldMin < 0 || monster.GoldMax < monster.GoldMin
                || monster.Drops.Exists(d => !items.Contains(d.Item) || d.Chance is < 0 or > 1 || d.Min < 1 || d.Max < d.Min))
            {
                throw new InvalidOperationException($"Neo:World:Combat:Monsters: 몬스터 {monster.Id} — Exp · Gold 는 0 이상 (GoldMin ≤ GoldMax), Drops 의 Item 은 Items 에 있고 Chance 0~1, 1 ≤ Min ≤ Max.");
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

    /// <summary>잡은 플레이어가 얻는 경험치.</summary>
    public int Exp { get; set; } = 10;

    /// <summary>골드 보상 범위 (원장에 모아 반영 — 사유 world.loot).</summary>
    public int GoldMin { get; set; }

    public int GoldMax { get; set; }

    /// <summary>아이템 드롭 (원장에 바로 반영 — 사유 world.loot, 잡을 때마다 참조 ID 하나).</summary>
    public List<MonsterDrop> Drops { get; set; } = [];
}

/// <summary>드롭 하나: 확률 · 개수 범위.</summary>
public sealed class MonsterDrop
{
    public ushort Item { get; set; }

    /// <summary>0~1.</summary>
    public double Chance { get; set; } = 1;

    public int Min { get; set; } = 1;

    public int Max { get; set; } = 1;
}

/// <summary>아이템 하나 (거래 가능 — 원장 자산 종류 item, §11-E ①).</summary>
public sealed class ItemDefinition
{
    public ushort Id { get; set; }

    /// <summary>원장 아이템 코드. 비우면 <c>item.{Id}</c>.</summary>
    public string? Code { get; set; }

    public string Name { get; set; } = "";

    /// <summary>낄 칸 (<see cref="EquipSlots"/>, 0 = 끼지 않는 아이템).</summary>
    public byte Slot { get; set; }

    public int Attack { get; set; }

    public int Defense { get; set; }

    public int MaxHp { get; set; }

    /// <summary>다른 플레이어와 거래할 수 있다 (퀘스트 아이템 등은 false). 귀속(<see cref="Bind"/>)된 아이템은 이 값과 상관없이 거래할 수 없다.</summary>
    public bool Tradable { get; set; } = true;

    /// <summary>
    /// 귀속 (<see cref="ItemBinds"/>, M9): 0 없음 · 1 계정(같은 계정의 캐릭터끼리 계정 창고로 옮길 수 있다, 거래 불가) · 2 캐릭터(창고에도 넣을 수 없다, 거래 불가).
    /// </summary>
    public byte Bind { get; set; }

    /// <summary>다른 플레이어에게 넘길 수 있다 (거래).</summary>
    public bool CanTrade => Tradable && Bind == ItemBinds.None;

    /// <summary>계정 창고에 넣을 수 있다.</summary>
    public bool CanStore => Bind != ItemBinds.Character;

    public string ResolvedCode => string.IsNullOrWhiteSpace(Code) ? $"item.{Id}" : Code;
}

/// <summary>아이템 귀속 (<see cref="ItemDefinition.Bind"/>).</summary>
public static class ItemBinds
{
    public const byte None = 0;
    public const byte Account = 1;
    public const byte Character = 2;
}

/// <summary>장비 칸 (<c>EquippedItem.slot</c>) — 캐릭터 진행 <c>Equipped</c> 의 키는 <see cref="Name"/>.</summary>
public static class EquipSlots
{
    public const byte None = 0;
    public const byte Weapon = 1;
    public const byte Armor = 2;
    public const byte Accessory = 3;

    public static string? Name(byte slot) => slot switch
    {
        Weapon => "weapon",
        Armor => "armor",
        Accessory => "accessory",
        _ => null,
    };

    public static byte Of(string name) => name switch
    {
        "weapon" => Weapon,
        "armor" => Armor,
        "accessory" => Accessory,
        _ => None,
    };
}

/// <summary><c>EquipResult.code</c>.</summary>
public static class EquipResultCodes
{
    public const byte Ok = 0;
    public const byte UnknownItem = 1;
    public const byte NotEquippable = 2;
    public const byte NotOwned = 3;
    public const byte Loading = 4;
    public const byte EmptySlot = 5;
    public const byte UnknownSlot = 6;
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
