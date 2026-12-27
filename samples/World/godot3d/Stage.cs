using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>맵 위의 인물들: 서버가 알려 준 엔터티 · NPC 를 모습(<see cref="Actor"/>)으로 세우고, 싸움을 보여 주고, 화면의 한 점에서 누구인지 집는다.</summary>
public sealed class Stage(Main main)
{
    private const float PickPixels = 34;
    private const float MonsterGap = 1.25f;

    private readonly Dictionary<uint, (Actor Actor, int Look)> _actors = new();
    private readonly List<(NpcSpot Npc, Actor Actor)> _npcs = [];

    public IEnumerable<KeyValuePair<uint, Actor>> Actors => _actors.Select(a => KeyValuePair.Create(a.Key, a.Value.Actor));

    public IReadOnlyList<(NpcSpot Npc, Actor Actor)> Npcs => _npcs;

    /// <summary>내 모습.</summary>
    public Actor? Me => main.Connection is { } c && _actors.TryGetValue(c.EntityId, out var a) ? a.Actor : null;

    public void Clear()
    {
        foreach (var (actor, _) in _actors.Values) actor.QueueFree();
        foreach (var (_, actor) in _npcs) actor.QueueFree();
        _actors.Clear();
        _npcs.Clear();
    }

    public void Sync(WorldConnection c, float dt)
    {
        // 정의로 온 NPC (맵마다 고정된 자리)
        var spots = NeoWander.Npcs.On(c).ToList();
        if (spots.Count != _npcs.Count)
        {
            foreach (var (_, actor) in _npcs) actor.QueueFree();
            _npcs.Clear();
            foreach (var npc in spots)
            {
                var actor = Actor.Npc(npc.Role, npc.Id);
                main.AddChild(actor);
                actor.Position = new Vector3(npc.X, 0, npc.Z);
                actor.Face(Mathf.Pi / 4, snap: true); // 카메라 쪽
                _npcs.Add((npc, actor));
            }
        }

        foreach (var (npc, actor) in _npcs)
        {
            if (npc.Role != NpcRole.Mail && main.Self.DistanceTo(actor.Position) < 6) actor.FaceTo(main.Self);
        }

        // 나
        var weapon = c.Combat.Equipped.GetValueOrDefault(WorldEquipSlots.Weapon);
        var armor = c.Combat.Equipped.GetValueOrDefault(WorldEquipSlots.Armor);
        var me = Ensure(c.EntityId, HashCode.Combine(weapon, armor), () => Actor.Player(weapon, armor), main.Self);
        me.MoveTo(main.Self, dt);
        me.SetDead(c.Combat.IsDead);

        // 보이는 것들
        foreach (var e in c.Entities.All.Values)
        {
            if (e.Id == c.EntityId || !c.Entities.TryGetRenderPosition(e.Id, out var x, out var z)) continue;
            var at = new Vector3(x, 0, z);
            var look = HashCode.Combine(e.Kind, e.Type, e.Weapon, e.Armor);
            var actor = Ensure(e.Id, look, () => e.Kind switch
            {
                WorldEntityKinds.Gold => Actor.Gold(),
                WorldEntityKinds.Monster => Actor.Monster(e.Type),
                WorldEntityKinds.Player => Actor.Player(e.Weapon, e.Armor),
                _ => Actor.Villager(e.Id),
            }, at);
            if (e.Kind == WorldEntityKinds.Gold)
            {
                actor.Position = at;
                continue;
            }

            // 서버의 몬스터는 내 자리까지 겹쳐 온다 — 화면에서는 한 걸음 떨어져 서게
            if (e.Kind == WorldEntityKinds.Monster && main.Self.DistanceTo(at) < MonsterGap)
            {
                var away = actor.Position - main.Self;
                away.Y = 0;
                at = main.Self + (away.LengthSquared() > 0.01f ? away.Normalized() : Vector3.Forward) * MonsterGap;
            }

            var before = actor.Position;
            actor.MoveTo(at, dt);
            if (before.DistanceTo(at) > 0.004f) actor.FaceTo(at + (at - before) * 50);
            actor.SetDead(e.Anim == 3 || (e.Kind == WorldEntityKinds.Monster && e.HpPct == 0));
        }

        foreach (var id in _actors.Keys.Where(id => id != c.EntityId && !c.Entities.TryGet(id, out _)).ToList())
        {
            _actors[id].Actor.QueueFree();
            _actors.Remove(id);
        }
    }

    private Actor Ensure(uint id, int look, Func<Actor> make, Vector3 at)
    {
        if (_actors.TryGetValue(id, out var existing) && existing.Look == look) return existing.Actor;
        var rotation = 0f;
        if (existing.Actor is { } old)
        {
            rotation = old.GetChild<Node3D>(0).Rotation.Y;
            old.QueueFree();
        }

        var actor = make();
        main.AddChild(actor);
        actor.Position = at;
        actor.Face(Mathf.Pi / 2 - rotation, snap: true);
        _actors[id] = (actor, look);
        return actor;
    }

    public void OnCombat(CombatEvent e)
    {
        var c = main.Connection;
        if (c is null) return;
        var mine = e.SourceId == c.EntityId;
        var onMe = e.TargetId == c.EntityId;
        _actors.TryGetValue(e.TargetId, out var target);
        if (_actors.TryGetValue(e.SourceId, out var source) && target.Actor is not null) source.Actor.PlayAttack(target.Actor.Position);
        if (target.Actor is not { } hit) return;
        hit.PlayHit();
        var critical = ((WorldCombatFlags)e.Flags & WorldCombatFlags.Critical) != 0;
        var at = hit.Position + Vector3.Up * (hit.Height * 0.55f);
        main.Overlay.Float(critical ? $"{e.Amount}!" : $"{e.Amount}", hit.Position + Vector3.Up * hit.Height, onMe ? new Color("ff6a5a") : critical ? new Color("ffb43c") : mine ? new Color("fff4dc") : new Color("b8b0a0"), critical ? 34 : mine || onMe ? 25 : 18);
        Fx.Burst(main, at, onMe ? new Color("ff4a3a") : new Color("ffd9a0"), critical ? 26 : 12, critical ? 7 : 4);
        if (e.SkillId == WanderSkills.Smash.Id)
        {
            Fx.Ring(main, hit.Position, new Color("ff8a3c"), 0.3f, 2.6f, 0.4f);
            if (mine) main.Camera.Shake(0.35f);
        }

        if (onMe) main.Camera.Shake(0.18f);
    }

    public void Mark(MeshInstance3D marker, uint id)
    {
        marker.Visible = id != 0 && _actors.TryGetValue(id, out var a) && !a.Actor.IsDead;
        if (marker.Visible) marker.Position = _actors[id].Actor.Position + Vector3.Up * 0.07f;
    }

    /// <summary>화면의 한 점 아래에 있는 몬스터 · 플레이어 (발에서 머리까지의 선분과의 거리로).</summary>
    public uint PickEntity(Vector2 screen)
    {
        var c = main.Connection;
        if (c is null) return 0;
        var (best, distance) = (0u, PickPixels);
        foreach (var (id, (actor, _)) in _actors)
        {
            if (id == c.EntityId || actor.IsDead || !c.Entities.TryGet(id, out var e) || e.Kind is not (WorldEntityKinds.Monster or WorldEntityKinds.Player)) continue;
            var d = ScreenDistance(actor, screen);
            if (d < distance) (best, distance) = (id, d);
        }

        return best;
    }

    public NpcSpot? PickNpc(Vector2 screen)
        => _npcs.Select(n => (n.Npc, D: ScreenDistance(n.Actor, screen))).Where(n => n.D < PickPixels).OrderBy(n => n.D).Select(n => (NpcSpot?)n.Npc).FirstOrDefault();

    private float ScreenDistance(Actor actor, Vector2 screen)
    {
        if (main.Camera.IsPositionBehind(actor.Position)) return float.MaxValue;
        var foot = main.Camera.UnprojectPosition(actor.Position);
        var head = main.Camera.UnprojectPosition(actor.Position + Vector3.Up * actor.Height);
        return screen.DistanceTo(Geometry2D.GetClosestPointToSegment(screen, foot, head));
    }
}
