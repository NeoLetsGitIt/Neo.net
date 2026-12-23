using Neo.World;
using Neo.World.Protocol;
using Neo.World.Zones;
using Xunit;
using static Neo.Framework.Tests.WorldZoneTests;

namespace Neo.Framework.Tests;

/// <summary>M6 전투: 타깃 · 스킬 검증 · 쿨다운 · 피해 · 죽음 · 부활 · 몬스터 AI (어그로 · A* · 공격 · 리쉬 · 리스폰). 존 틱을 직접 돌린다.</summary>
public sealed class WorldCombatTests
{
    private static readonly MonsterDefinition Wolf = new()
    {
        Id = 1, Name = "늑대", MaxHp = 50, DamageMin = 5, DamageMax = 5, AttackRange = 2, AttackCooldownMs = 1000,
        Speed = 4, AggroRadius = 8, LeashRadius = 30, RespawnSeconds = 3,
    };

    private static MonsterDefinition Like(MonsterDefinition m, int? damage = null, float? aggro = null) => new()
    {
        Id = m.Id, Name = m.Name, MaxHp = m.MaxHp, DamageMin = damage ?? m.DamageMin, DamageMax = damage ?? m.DamageMax, AttackRange = m.AttackRange,
        AttackCooldownMs = m.AttackCooldownMs, Speed = m.Speed, AggroRadius = aggro ?? m.AggroRadius, LeashRadius = m.LeashRadius, RespawnSeconds = m.RespawnSeconds,
    };

    private static Zone NewZone(float monsterX = 100, float monsterZ = 100, int count = 1, bool wall = false, Action<WorldCombatOptions>? combat = null, MonsterDefinition? type = null)
    {
        var options = new WorldOptions();
        options.Combat.CritChance = 0;
        options.Combat.Monsters.Add(type ?? Wolf);
        combat?.Invoke(options.Combat);
        var map = new ZoneDefinition
        {
            MapId = 1, Width = 256, Height = 256, ViewRadius = 32, MaxSpeed = 7, TickRate = 20, SpawnX = 20, SpawnZ = 20,
            Monsters = count > 0 ? [new ZoneMonsterSpawn { Type = (type ?? Wolf).Id, Count = count, X = monsterX, Z = monsterZ, Radius = 0 }] : [],
            Obstacles = wall ? [new ZoneRect { X = 110, Z = 85, Width = 2, Height = 30 }] : [], // x=110~112, z=85~115 세로 벽 (위 · 아래로 돌아간다)
        };
        options.Validate();
        return new Zone(new ZoneId(1, 1), map, options, seed: 3);
    }

    private static FakeSession Join(Zone zone, float x, float z)
    {
        var session = new FakeSession();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = session });
        zone.RunTick();
        zone.Teleport(session.Id, x, z);
        zone.RunTick();
        session.Clear();
        return session;
    }

    private static int Monster(Zone zone, int index = 0)
        => Enumerable.Range(0, zone.Store.High).Where(s => zone.Store.Alive[s] && zone.Store.Kind[s] == EntityKind.Monster).ElementAt(index);

    /// <summary>몬스터 종류 · 이름은 나타날 때, 플레이어 이름 · 레벨 · 장비는 나타날 때와 바뀔 때만 한 번 알린다.</summary>
    [Fact]
    public void Appearance_is_sent_when_an_entity_appears_and_when_it_changes()
    {
        var zone = NewZone(30, 30, type: Like(Wolf, aggro: 0));
        var a = Join(zone, 25, 25);
        var b = new FakeSession();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Join, Session = b });
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Stats, Session = b, Payload = new ZonePlayerStats(100, 10, 0, new ZonePlayerAppearance("비", 3, 1001)) });
        zone.RunTick();

        var monster = Assert.Single(b.Of<EntityInfos>().SelectMany(i => i.Entities), i => i.Type == Wolf.Id);
        Assert.Equal((zone.Store.Ids[Monster(zone)], "늑대"), (monster.Id, monster.Name));
        var seen = Assert.Single(a.Of<EntityInfos>().SelectMany(i => i.Entities));
        Assert.Equal((zone.Store.Ids[Player(zone, b)], "비", (ushort)3, (ushort)1001, (ushort)0), (seen.Id, seen.Name, seen.Level, seen.Weapon, seen.Armor));

        // 같은 값이면 다시 보내지 않고, 장비가 바뀌면 보낸다
        a.Clear();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Stats, Session = b, Payload = new ZonePlayerStats(120, 10, 0, new ZonePlayerAppearance("비", 3, 1001)) });
        zone.RunTick();
        Assert.Empty(a.Of<EntityInfos>());
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Stats, Session = b, Payload = new ZonePlayerStats(130, 10, 3, new ZonePlayerAppearance("비", 3, 1001, 1002)) });
        zone.RunTick();
        Assert.Equal((ushort)1002, Assert.Single(a.Of<EntityInfos>().SelectMany(i => i.Entities)).Armor);
    }

    private static int Player(Zone zone, FakeSession s)
    {
        Assert.True(zone.TryGetPlayer(s.Id, out var slot));
        return slot;
    }

    private static void Skill(Zone zone, FakeSession s, ushort seq, ushort skill, uint target = 0)
        => zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.UseSkill, Session = s, Seq = seq, Skill = skill, Target = target });

    private static void Select(Zone zone, FakeSession s, uint target)
        => zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.SelectTarget, Session = s, Target = target });

    private static void Ticks(Zone zone, int count)
    {
        for (var i = 0; i < count; i++)
        {
            zone.RunTick();
        }
    }

    [Fact]
    public void Skill_on_monster_in_range_deals_damage_and_reports_target_hp_and_cooldowns()
    {
        var zone = NewZone(type: new MonsterDefinition { Id = 1, MaxHp = 50, AggroRadius = 0, LeashRadius = 30, Defense = 2 });
        var monster = Monster(zone);
        var id = zone.Store.Ids[monster];
        var player = Join(zone, 102, 100);

        Select(zone, player, id);
        zone.RunTick();
        var info = player.Single<TargetInfo>();
        Assert.Equal((id, (byte)EntityKind.Monster, 50u, 50u), (info.TargetId, info.Kind, info.Hp, info.MaxHp));

        player.Clear();
        Skill(zone, player, 1, 2); // 강타 20~30 − 방어 2 (공격력 0)
        zone.RunTick();
        var result = player.Single<SkillResult>();
        Assert.Equal(SkillResultCodes.Ok, result.Code);
        Assert.Equal(6000u, result.CooldownMs);
        Assert.Equal(1000u, result.GlobalCooldownMs);
        var hit = player.Single<CombatEvent>();
        Assert.Equal((zone.Store.Ids[Player(zone, player)], id, (ushort)2), (hit.SourceId, hit.TargetId, hit.SkillId));
        Assert.InRange(hit.Amount, 18u, 28u);
        Assert.Equal(50 - (int)hit.Amount, zone.Store.Hp[monster]);
        Assert.Equal((uint)zone.Store.Hp[monster], player.Single<TargetInfo>().Hp);

        // 전역 쿨다운 → 그 뒤 강타는 쿨다운, 공격은 된다
        player.Clear();
        Skill(zone, player, 2, 1);
        zone.RunTick();
        Assert.Equal(SkillResultCodes.GlobalCooldown, player.Single<SkillResult>().Code);
        Ticks(zone, 20);
        player.Clear();
        Skill(zone, player, 3, 2);
        Skill(zone, player, 4, 1);
        zone.RunTick();
        Assert.Equal([SkillResultCodes.Cooldown, SkillResultCodes.Ok], player.Of<SkillResult>().Select(r => r.Code));
        Assert.Equal(4, player.Of<SkillResult>().Last().Seq);
    }

    [Fact]
    public void Server_rejects_invalid_skill_use()
    {
        var zone = NewZone(type: new MonsterDefinition { Id = 1, MaxHp = 50, AggroRadius = 0, LeashRadius = 30 });
        var monster = zone.Store.Ids[Monster(zone)];
        var player = Join(zone, 110, 100);   // 10m — 사거리(3 + 여유 0.75) 밖, 시야 안
        var other = Join(zone, 111, 100);
        var otherId = zone.Store.Ids[Player(zone, other)];

        byte Use(ushort skill, uint target)
        {
            player.Clear();
            Skill(zone, player, 1, skill, target);
            zone.RunTick();
            Ticks(zone, 20); // 전역 쿨다운
            return player.Single<SkillResult>().Code;
        }

        Assert.Equal(SkillResultCodes.NoTarget, Use(1, 0));
        Assert.Equal(SkillResultCodes.UnknownSkill, Use(99, monster));
        Assert.Equal(SkillResultCodes.OutOfRange, Use(1, monster));
        Assert.Equal(SkillResultCodes.InvalidTarget, Use(1, otherId)); // 플레이어끼리는 싸우지 않는다
        Assert.Equal(SkillResultCodes.NoTarget, Use(1, 999_999));
        Assert.Equal(50, zone.Store.Hp[Monster(zone)]);

        zone.Teleport(player.Id, 200, 200); // 시야(32m) 밖 — 클라이언트가 볼 수 없는 몬스터
        Ticks(zone, 2);
        Assert.Equal(SkillResultCodes.NotVisible, Use(1, monster));
    }

    [Fact]
    public void Monster_aggroes_chases_and_kills_player_who_then_respawns()
    {
        var zone = NewZone(type: Like(Wolf, damage: 60));
        var monster = Monster(zone);
        var player = Join(zone, 106, 100); // 6m — 어그로 반경 8 안
        var died = false;
        for (var t = 0; t < 200 && !died; t++)
        {
            zone.RunTick();
            died = player.Of<Died>().Any();
        }

        Assert.True(died, "몬스터가 쫓아와 죽이지 않았다");
        var slot = Player(zone, player);
        Assert.Equal(0, zone.Store.Hp[slot]);
        Assert.Equal(EntityAnim.Dead, zone.Store.Anim[slot]);
        Assert.Equal(zone.Store.Ids[monster], player.Single<Died>().KillerId);
        Assert.Equal(5000u, player.Single<Died>().RespawnMs);
        Assert.Contains(player.Of<CombatEvent>(), e => (e.Flags & CombatFlags.Killed) != 0);
        Assert.Equal(0u, player.Of<Vitals>().Last().Hp);

        // 죽어 있으면: 이동은 되돌리고 스킬은 거절, 이른 부활은 무시
        player.Clear();
        var (x, z) = (zone.Store.X[slot], zone.Store.Z[slot]);
        zone.TryEnqueue(ZoneCommand.Move(player, new MoveInput { Seq = 1, X = Q16.Encode(x + 1, 0, 256), Z = Q16.Encode(z, 0, 256) }));
        Skill(zone, player, 1, 1, zone.Store.Ids[monster]);
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Respawn, Session = player });
        zone.RunTick();
        Assert.True(player.Single<MoveAck>().Corrected);
        Assert.Equal(SkillResultCodes.Dead, player.Single<SkillResult>().Code);
        Assert.Empty(player.Of<Respawned>());
        Assert.Equal((x, z), (zone.Store.X[slot], zone.Store.Z[slot]));

        // 5초 뒤 부활: 부활 지점(입장 위치 20, 20) · HP 가득
        Ticks(zone, 100);
        player.Clear();
        zone.TryEnqueue(new ZoneCommand { Kind = ZoneCommandKind.Respawn, Session = player });
        zone.RunTick();
        var respawned = player.Single<Respawned>();
        Assert.Equal((100u, 100u), (respawned.Hp, respawned.MaxHp));
        Assert.Equal((20f, 20f), (zone.Store.X[slot], zone.Store.Z[slot]));
        Assert.Equal(100u, player.Single<Vitals>().Hp);
        Assert.Equal(0u, zone.Store.DeadUntil[slot]);
    }

    [Fact]
    public void Monster_leashes_back_invulnerable_and_heals_when_target_runs_away()
    {
        var zone = NewZone(type: new MonsterDefinition { Id = 1, MaxHp = 50, AggroRadius = 0, LeashRadius = 12, Speed = 6, DamageMin = 1, DamageMax = 1 });
        var monster = Monster(zone);
        var id = zone.Store.Ids[monster];
        var player = Join(zone, 102, 100);
        Skill(zone, player, 1, 1, id); // 맞으면 쫓아온다 (어그로 반경 0)
        zone.RunTick();
        Assert.True(zone.Store.Hp[monster] < 50);

        // 플레이어가 멀리 달아난다 → 쫓다가 리쉬(12m)를 넘으면 돌아간다
        for (var t = 0; t < 40; t++)
        {
            zone.Teleport(player.Id, 102 + t * 0.5f, 100);
            zone.RunTick();
        }

        Assert.True(zone.Store.X[monster] > 105, "몬스터가 쫓아오지 않았다");
        zone.Teleport(player.Id, 140, 100);
        var returning = false;
        for (var t = 0; t < 100 && !returning; t++)
        {
            zone.RunTick();
            player.Clear();
            zone.Teleport(player.Id, zone.Store.X[monster] + 1, 100);
            zone.RunTick();
            Skill(zone, player, (ushort)(10 + t), 1, id);
            zone.RunTick();
            returning = player.Of<SkillResult>().Any(r => r.Code == SkillResultCodes.InvalidTarget);
            zone.Teleport(player.Id, 140, 100);
            Ticks(zone, 20);
        }

        Assert.True(returning, "돌아가는 몬스터가 무적이 아니었다");
        zone.Teleport(player.Id, 200, 200);
        Ticks(zone, 200);
        Assert.Equal(50, zone.Store.Hp[monster]);
        Assert.Equal(100f, zone.Store.X[monster], 0.5f);
        Assert.Equal(100f, zone.Store.Z[monster], 0.5f);
    }

    [Fact]
    public void Killed_monster_reports_kill_lies_as_corpse_then_respawns_with_new_id()
    {
        var zone = NewZone(type: new MonsterDefinition { Id = 1, MaxHp = 20, AggroRadius = 0, LeashRadius = 30, RespawnSeconds = 3 });
        var kills = new List<(long Session, int Type, uint Entity)>();
        zone.MonsterKilled = (_, session, type, entity, _) => kills.Add((session, type.Id, entity));
        var monster = Monster(zone);
        var id = zone.Store.Ids[monster];
        var player = Join(zone, 102, 100);

        for (var seq = 1; seq < 10 && zone.Store.Is(monster, id) && zone.Store.Hp[monster] > 0; seq++)
        {
            Skill(zone, player, (ushort)seq, 1, id);
            zone.RunTick();
            Ticks(zone, 20);
        }

        Assert.Equal(0, zone.Store.Hp[monster]);
        Assert.Equal([(player.Id, 1, id)], kills);
        Assert.Contains(player.Of<CombatEvent>(), e => e.TargetId == id && (e.Flags & CombatFlags.Killed) != 0);
        player.Clear();
        Skill(zone, player, 50, 1, id);
        zone.RunTick();
        Assert.Equal(SkillResultCodes.TargetDead, player.Single<SkillResult>().Code);

        Ticks(zone, 2 * 20);                          // 쓰러져 있다가 사라진다 (2초)
        Assert.False(zone.Store.Is(monster, id));
        Assert.Equal(0u, player.Of<TargetInfo>().Last().TargetId); // 타깃이 지워졌다

        Ticks(zone, 3 * 20 + 1);                      // 3초 뒤 자리에 새로 (새 ID)
        var again = Monster(zone);
        Assert.NotEqual(id, zone.Store.Ids[again]);
        Assert.Equal((20, 100f, 100f), (zone.Store.Hp[again], zone.Store.X[again], zone.Store.Z[again]));
    }

    [Fact]
    public void Monster_paths_around_a_wall_to_reach_the_player()
    {
        // 벽(x=110~112, z=85~115) 오른쪽의 몬스터가 왼쪽 플레이어에게 — 곧게는 막혔다
        var zone = NewZone(monsterX: 116, monsterZ: 100, wall: true, type: Like(Wolf, damage: 1, aggro: 12));
        var monster = Monster(zone);
        var player = Join(zone, 106, 100);
        var reached = false;
        for (var t = 0; t < 20 * 30 && !reached; t++)
        {
            zone.RunTick();
            reached = player.Of<CombatEvent>().Any();
        }

        Assert.True(reached, $"벽을 돌아오지 못했다 — 몬스터 ({zone.Store.X[monster]}, {zone.Store.Z[monster]})");
        Assert.True(zone.Store.X[monster] < 110);
    }

    [Fact]
    public void Pathfinder_avoids_walls_and_corners()
    {
        var grid = new CollisionGrid(new ZoneDefinition
        {
            Width = 10, Height = 10, CollisionCellSize = 1, Obstacles = [new ZoneRect { X = 4, Z = 0, Width = 1, Height = 8 }],
        });
        var finder = new GridPathfinder(grid);
        var path = new int[64];
        var length = finder.Find(grid.CellIndex(1.5f, 1.5f), grid.CellIndex(8.5f, 1.5f), path);
        Assert.True(length > 0);
        Assert.Equal(grid.CellIndex(8.5f, 1.5f), path[length - 1]);
        Assert.All(path.Take(length), cell => Assert.False(grid.IsBlockedCell(cell)));
        Assert.Contains(path.Take(length), cell => cell / grid.Columns >= 8); // 벽 끝(z ≥ 8)을 돌아간다

        Assert.Equal(0, finder.Find(grid.CellIndex(1.5f, 1.5f), grid.CellIndex(4.5f, 1.5f), path)); // 막힌 칸으로는 없다
        Assert.Equal(0, Allocations.OnFreshThread(() => finder.Find(grid.CellIndex(1.5f, 1.5f), grid.CellIndex(8.5f, 1.5f), path)));
    }

    [Fact]
    public void Out_of_combat_players_regenerate()
    {
        var zone = NewZone(count: 0, combat: c => { c.OutOfCombatSeconds = 1; c.RegenPercentPerSecond = 10; });
        var player = Join(zone, 50, 50);
        var slot = Player(zone, player);
        zone.Store.Hp[slot] = 40;
        zone.Store.CombatTick[slot] = zone.Tick;
        Ticks(zone, 20);
        Assert.Equal(40, zone.Store.Hp[slot]); // 아직 전투 중 (1초)
        Ticks(zone, 40);
        Assert.InRange(zone.Store.Hp[slot], 50, 60);
        Assert.Equal((uint)zone.Store.Hp[slot], player.Of<Vitals>().Last().Hp);
    }

    [Fact]
    public void Combat_options_are_validated()
    {
        var options = new WorldOptions();
        options.Zones.Add(new ZoneDefinition { MapId = 1, Monsters = [new ZoneMonsterSpawn { Type = 9 }] });
        Assert.Throws<InvalidOperationException>(options.Validate); // 없는 몬스터 종류

        options = new WorldOptions();
        options.Combat.Skills.Add(new SkillDefinition { Id = 1, Range = 3, DamageMin = 5, DamageMax = 1 });
        Assert.Throws<InvalidOperationException>(options.Validate);

        options = new WorldOptions();
        options.Combat.Monsters.Add(new MonsterDefinition { Id = 1, AggroRadius = 10, LeashRadius = 5 });
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    [Fact]
    public void Combat_tick_does_not_allocate()
    {
        var zone = NewZone(count: 30, type: new MonsterDefinition { Id = 1, MaxHp = 1_000_000, AggroRadius = 6, LeashRadius = 40, DamageMin = 0, DamageMax = 0 }, wall: true);
        var players = Enumerable.Range(0, 20).Select(i => Join(zone, 100 + i % 5, 96 + i / 5 * 2)).ToList();
        foreach (var p in players)
        {
            p.Record = false;
        }

        var monster = zone.Store.Ids[Monster(zone)];
        ushort seq = 0;
        ZoneCommand[] Inputs()
        {
            seq++;
            return [.. players.Select(p => new ZoneCommand { Kind = ZoneCommandKind.UseSkill, Session = p, Seq = seq, Skill = 1, Target = monster })];
        }

        void Tick(ZoneCommand[] inputs)
        {
            foreach (var input in inputs)
            {
                zone.TryEnqueue(input);
            }

            zone.RunTick();
        }

        for (var t = 0; t < 200; t++)
        {
            Tick(Inputs());
        }

        var ticks = Enumerable.Range(0, 100).Select(_ => Inputs()).ToArray();
        var allocated = Allocations.OnFreshThread(() =>
        {
            foreach (var inputs in ticks)
            {
                Tick(inputs);
            }
        });
        Assert.True(allocated == 0, $"전투 틱에서 {allocated}바이트를 할당했습니다.");
    }
}

