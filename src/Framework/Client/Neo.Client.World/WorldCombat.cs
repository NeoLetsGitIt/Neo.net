using System;
using System.Collections.Generic;
using System.Diagnostics;
using Neo.World.Protocol;

namespace Neo.Client.World;

/// <summary><c>CombatEvent.flags</c>.</summary>
[Flags]
public enum WorldCombatFlags : byte
{
    None = 0,
    Critical = CombatFlags.Critical,
    Killed = CombatFlags.Killed,
}

/// <summary>
/// 내 캐릭터의 전투 · 성장 · 가방 상태 (<see cref="WorldConnection.Combat"/>, 메인 스레드에서 채운다):
/// HP · 타깃 · 쿨다운(서버가 SkillResult 로 알려 준 남은 시간) · 레벨 · 능력치 · 가방 · 장비.
/// 판정은 모두 서버가 한다 — 여기 값은 화면에 그리기 위한 것.
/// </summary>
public sealed class WorldCombat
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<ushort, long> _readyAt = new();
    private readonly Dictionary<ushort, uint> _items = new();
    private readonly Dictionary<byte, ushort> _equipped = new();
    private ushort _skillSeq;
    private long _globalReadyAt;
    private long _respawnAt;

    public uint Hp { get; private set; }

    public uint MaxHp { get; private set; }

    /// <summary>죽어 있다 (<see cref="Died"/> 뒤, <c>Respawned</c> 전).</summary>
    public bool IsDead { get; private set; }

    /// <summary>지금 타깃 (0 = 없음). 서버가 TargetInfo 로 정한다.</summary>
    public uint TargetId { get; private set; }

    public byte TargetKind { get; private set; }

    public uint TargetHp { get; private set; }

    public uint TargetMaxHp { get; private set; }

    public int Level { get; private set; } = 1;

    public uint Exp { get; private set; }

    /// <summary>다음 레벨까지 필요한 양 (최고 레벨이면 0).</summary>
    public uint ExpToNext { get; private set; }

    public uint Attack { get; private set; }

    public uint Defense { get; private set; }

    /// <summary>원장 골드 + 아직 반영 안 된 골드 (Inventory 가 올 때).</summary>
    public uint Gold { get; private set; }

    /// <summary>가방: 아이템 ID → 개수.</summary>
    public IReadOnlyDictionary<ushort, uint> Items => _items;

    /// <summary>장비 칸 → 아이템 ID.</summary>
    public IReadOnlyDictionary<byte, ushort> Equipped => _equipped;

    /// <summary>부활할 수 있을 때까지 남은 시간 (죽어 있지 않으면 0).</summary>
    public TimeSpan RespawnIn => IsDead ? Remaining(_respawnAt) : TimeSpan.Zero;

    /// <summary>스킬을 다시 쓸 수 있을 때까지 남은 시간 (스킬 쿨다운 · 글로벌 쿨다운 중 긴 것).</summary>
    public TimeSpan CooldownOf(ushort skillId)
    {
        var own = _readyAt.TryGetValue(skillId, out var at) ? Remaining(at) : TimeSpan.Zero;
        var global = Remaining(_globalReadyAt);
        return own > global ? own : global;
    }

    /// <summary>글로벌 쿨다운 남은 시간.</summary>
    public TimeSpan GlobalCooldown => Remaining(_globalReadyAt);

    /// <summary>HP · 최대 HP 가 바뀌었다.</summary>
    public event Action? VitalsChanged;

    /// <summary>타깃 · 타깃 HP 가 바뀌었다.</summary>
    public event Action? TargetChanged;

    /// <summary>스킬 결과 (성공 · 거절 — 코드는 <see cref="WorldSkillResultCodes"/>).</summary>
    public event Action<SkillResult>? SkillResult;

    /// <summary>시야 안의 피해 (내가 주고받은 것 · 남들끼리).</summary>
    public event Action<CombatEvent>? CombatEvent;

    /// <summary>내가 죽었다.</summary>
    public event Action<Died>? Died;

    /// <summary>부활했다.</summary>
    public event Action<Respawned>? Respawned;

    /// <summary>레벨 · 경험치가 바뀌었다 (<c>Gained</c> &gt; 0 이면 이번에 얻은 양).</summary>
    public event Action<Progress>? ProgressChanged;

    /// <summary>레벨이 올랐다 (새 레벨).</summary>
    public event Action<int>? LeveledUp;

    /// <summary>능력치가 바뀌었다 (레벨 · 장비).</summary>
    public event Action? StatsChanged;

    /// <summary>몬스터 보상을 받았다.</summary>
    public event Action<LootReceived>? LootReceived;

    /// <summary>가방 · 골드 · 장비가 바뀌었다.</summary>
    public event Action? InventoryChanged;

    /// <summary>장비 결과 (코드는 <see cref="WorldEquipResultCodes"/>).</summary>
    public event Action<EquipResult>? EquipResult;

    /// <summary>스킬 순번 (1부터, 0 은 건너뛴다).</summary>
    internal ushort NextSkillSeq() => _skillSeq = _skillSeq == ushort.MaxValue ? (ushort)1 : (ushort)(_skillSeq + 1);

    internal void Reset()
    {
        TargetId = 0;
        TargetKind = 0;
        TargetHp = TargetMaxHp = 0;
        IsDead = false;
    }

    /// <summary>받을 메시지를 연결한다 (<see cref="WorldConnection"/> 이 만들 때).</summary>
    internal void Attach(WorldConnection connection)
    {
        connection.Route<TargetInfo>(Handle);
        connection.Route<SkillResult>(Handle);
        connection.Route<CombatEvent>(Handle);
        connection.Route<Vitals>(Handle);
        connection.Route<Died>(Handle);
        connection.Route<Respawned>(Handle);
        connection.Route<Progress>(Handle);
        connection.Route<Stats>(Handle);
        connection.Route<LootReceived>(Handle);
        connection.Route<Inventory>(Handle);
        connection.Route<EquipResult>(Handle);
    }

    internal void Handle(IWorldMessage message)
    {
        switch (message)
        {
            case Vitals vitals:
                Hp = vitals.Hp;
                MaxHp = vitals.MaxHp;
                VitalsChanged?.Invoke();
                break;
            case TargetInfo target:
                TargetId = target.TargetId;
                TargetKind = target.Kind;
                TargetHp = target.Hp;
                TargetMaxHp = target.MaxHp;
                TargetChanged?.Invoke();
                break;
            case SkillResult result:
                if (result.CooldownMs > 0)
                {
                    _readyAt[result.SkillId] = Now + result.CooldownMs;
                }

                if (result.GlobalCooldownMs > 0)
                {
                    _globalReadyAt = Now + result.GlobalCooldownMs;
                }

                SkillResult?.Invoke(result);
                break;
            case CombatEvent hit:
                CombatEvent?.Invoke(hit);
                break;
            case Died died:
                IsDead = true;
                Hp = 0;
                _respawnAt = Now + died.RespawnMs;
                VitalsChanged?.Invoke();
                Died?.Invoke(died);
                break;
            case Respawned respawned:
                IsDead = false;
                Hp = respawned.Hp;
                MaxHp = respawned.MaxHp;
                VitalsChanged?.Invoke();
                Respawned?.Invoke(respawned);
                break;
            case Progress progress:
                var leveled = progress.Level > Level && progress.Gained > 0;
                Level = progress.Level;
                Exp = progress.Exp;
                ExpToNext = progress.ExpToNext;
                ProgressChanged?.Invoke(progress);
                if (leveled)
                {
                    LeveledUp?.Invoke(Level);
                }

                break;
            case Stats stats:
                MaxHp = stats.MaxHp;
                Attack = stats.Attack;
                Defense = stats.Defense;
                StatsChanged?.Invoke();
                break;
            case LootReceived loot:
                LootReceived?.Invoke(loot);
                break;
            case Inventory inventory:
                Gold = inventory.Gold;
                _items.Clear();
                foreach (var stack in inventory.Items)
                {
                    _items[stack.ItemId] = stack.Count;
                }

                _equipped.Clear();
                foreach (var item in inventory.Equipped)
                {
                    _equipped[item.Slot] = item.ItemId;
                }

                InventoryChanged?.Invoke();
                break;
            case EquipResult equip:
                EquipResult?.Invoke(equip);
                break;
        }
    }

    private long Now => _clock.ElapsedMilliseconds;

    private TimeSpan Remaining(long at)
    {
        var left = at - Now;
        return left > 0 ? TimeSpan.FromMilliseconds(left) : TimeSpan.Zero;
    }
}

/// <summary>타깃 · 스킬 · 부활 · 장비 요청 — <c>connection.UseSkill(...)</c> 처럼 부른다. 답은 <see cref="WorldConnection.Combat"/> 의 이벤트로 온다.</summary>
public static class WorldCombatRequests
{
    /// <summary>타깃을 고른다 (0 = 풀기). 서버가 확인하면 <see cref="WorldCombat.TargetChanged"/>.</summary>
    public static bool SelectTarget(this WorldConnection connection, uint entityId) => connection.Send(new TargetSelect { TargetId = entityId });

    /// <summary>
    /// 스킬을 쓴다 (targetId 0 = 지금 타깃). 결과는 <see cref="WorldCombat.SkillResult"/> (같은 순번), 피해는 <see cref="WorldCombat.CombatEvent"/>.
    /// 돌려주는 값은 순번 — 연결이 없으면 0.
    /// </summary>
    public static ushort UseSkill(this WorldConnection connection, ushort skillId, uint targetId = 0)
    {
        var seq = connection.Combat.NextSkillSeq();
        return connection.Send(new UseSkill { Seq = seq, SkillId = skillId, TargetId = targetId }) ? seq : (ushort)0;
    }

    /// <summary>죽은 뒤 부활한다 (<see cref="WorldCombat.RespawnIn"/> 이 0 이 된 뒤).</summary>
    public static bool Respawn(this WorldConnection connection) => connection.Send(new Respawn { Point = 0 });

    /// <summary>가방의 아이템을 낀다. 결과는 <see cref="WorldCombat.EquipResult"/>.</summary>
    public static bool Equip(this WorldConnection connection, ushort itemId) => connection.Send(new Equip { ItemId = itemId });

    /// <summary>장비 칸(<see cref="WorldEquipSlots"/>)을 비운다.</summary>
    public static bool Unequip(this WorldConnection connection, byte slot) => connection.Send(new Unequip { Slot = slot });
}
