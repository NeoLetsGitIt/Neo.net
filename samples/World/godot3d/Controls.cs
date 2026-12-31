using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>조작: 마우스 · 키를 걷기 · 쫓기 · 치기 · 말하기로 바꿔 서버 틱에 맞춰 보낸다.</summary>
public sealed class Controls(Main main)
{
    private const double SendInterval = 0.05; // 20Hz

    private readonly List<(float X, float Z)> _route = [];
    private uint _chase;
    private WanderSkill? _queued;
    private NpcSpot? _visit;
    private bool _holding;
    private double _sinceSend;
    private double _sinceRoute;
    private double _sinceCast;

    /// <summary>지금 땅의 길 찾기 (맵이 바뀌면 Main 이 바꾼다).</summary>
    public WanderPath? Path { get; set; }

    public uint HoverId { get; private set; }

    public int RouteCount => _route.Count;

    public bool IsChasing => _chase != 0;

    private Actor? Me => main.Stage.Me;

    /// <summary>걷기 · 쫓기 · 치기를 서버 틱에 맞춰(20Hz) 보낸다.</summary>
    public void Steer(WorldConnection c, double delta)
    {
        _sinceSend += delta;
        _sinceRoute += delta;
        _sinceCast += delta;
        if (_sinceSend < SendInterval) return;
        var step = WanderSession.Speed * (float)Math.Min(_sinceSend, 0.1);
        _sinceSend = 0;
        if (c.Combat.IsDead || c.State != WorldConnectionState.Entered)
        {
            Stop();
            return;
        }

        if (!main.Hud.IsTyping && KeyDirection() is { } keys && keys != Vector2.Zero)
        {
            Stop();
            Walk(keys.X * step, keys.Y * step);
            return;
        }

        if (_holding && !Input.IsMouseButtonPressed(MouseButton.Left)) _holding = false;
        if (_holding && _sinceRoute > 0.12 && main.Camera.GroundAt(main.GetViewport().GetMousePosition()) is { } ground) RouteTo(ground.X, ground.Z);

        if (_visit is { } npc && Distance(c, npc.X, npc.Z) < 2.6f)
        {
            Stop();
            Me?.FaceTo(new Vector3(npc.X, 0, npc.Z));
            main.Hud.OpenNpc(c, npc);
        }

        if (_chase != 0) Chase(c);
        FollowRoute(c, step);
    }

    private void Chase(WorldConnection c)
    {
        if (!c.Entities.TryGet(_chase, out var e) || e.Anim == 3 || e.HpPct == 0)
        {
            (_chase, _queued) = (0, null);
            _route.Clear();
            return;
        }

        if (Distance(c, e.X, e.Z) > WanderSkills.Attack.Range - 0.8f)
        {
            if (_route.Count == 0 || _sinceRoute > 0.25) RouteTo(e.X, e.Z);
            return;
        }

        _route.Clear();
        Me?.FaceTo(new Vector3(e.X, 0, e.Z));
        // 쿨다운은 결과가 와야 알 수 있다 — 답을 기다리는 동안 겹쳐 보내지 않는다
        var skill = _queued ?? WanderSkills.Attack;
        if (_sinceCast < 0.2 || c.Combat.CooldownOf(skill.Id) > TimeSpan.Zero) return;
        c.UseSkill(skill.Id, _chase);
        _sinceCast = 0;
        _queued = null;
    }

    private void FollowRoute(WorldConnection c, float step)
    {
        while (_route.Count > 0 && Distance(c, _route[0].X, _route[0].Z) < 0.05f) _route.RemoveAt(0);
        if (_route.Count == 0) return;
        var (dx, dz) = (_route[0].X - c.Movement.X, _route[0].Z - c.Movement.Z);
        var length = MathF.Sqrt(dx * dx + dz * dz);
        var part = MathF.Min(1, step / length);
        Walk(dx * part, dz * part);
    }

    private void Walk(float dx, float dz)
    {
        main.Session!.Step(dx, dz);
        Me?.Face(Mathf.Atan2(dz, dx));
    }

    public void Stop()
    {
        _route.Clear();
        (_chase, _queued, _visit, _holding) = (0, null, null, false);
    }

    private void RouteTo(float x, float z)
    {
        var c = main.Connection!;
        _sinceRoute = 0;
        _route.Clear();
        _route.AddRange(Path!.Find(c.Movement.X, c.Movement.Z, x, z));
    }

    private static float Distance(WorldConnection c, float x, float z) => MathF.Sqrt((x - c.Movement.X) * (x - c.Movement.X) + (z - c.Movement.Z) * (z - c.Movement.Z));

    /// <summary>WASD · 방향키 → 맵 방향 (화면 위쪽이 -x · -z).</summary>
    private static Vector2? KeyDirection()
    {
        var screen = Vector2.Zero;
        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) screen.X -= 1;
        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) screen.X += 1;
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) screen.Y -= 1;
        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) screen.Y += 1;
        return screen == Vector2.Zero ? null : new Vector2(screen.X + screen.Y, screen.Y - screen.X).Normalized();
    }

    /// <summary>바닥으로 걸어간다.</summary>
    public void MoveTo(float x, float z)
    {
        if (main.Connection is null || Path is null) return;
        Stop();
        RouteTo(x, z);
    }

    /// <summary>몬스터를 골라 쫓아가 쓰러질 때까지 친다.</summary>
    public void Attack(uint id)
    {
        if (main.Connection is not { } c) return;
        Stop();
        _chase = id;
        if (c.Combat.TargetId != id) c.SelectTarget(id);
    }

    /// <summary>NPC 에게 다가가 용건을 연다.</summary>
    public void Visit(NpcSpot npc)
    {
        if (main.Connection is null) return;
        Stop();
        RouteTo(npc.X, npc.Z);
        _visit = npc;
    }

    /// <summary>스킬 단추: 타깃(없으면 가까운 몬스터)에게 다가가 쓴다.</summary>
    public void Cast(WanderSkill skill)
    {
        if (main.Connection is not { } c || c.Combat.IsDead) return;
        var id = c.Combat.TargetId;
        if (id == 0 || !c.Entities.TryGet(id, out var e) || e.Kind != WorldEntityKinds.Monster || e.Anim == 3) id = WanderSession.NearestMonster(c)?.Id ?? 0;
        if (id == 0)
        {
            main.Hud.Notice(Texts.Get("hud.no_monster"));
            return;
        }

        if (_chase != id) Attack(id);
        _queued = skill;
    }

    public void ToggleEquip(int itemId)
    {
        if (main.Connection is not { } c) return;
        var slot = c.Combat.Equipped.FirstOrDefault(e => e.Value == itemId);
        if (slot.Key != 0) c.Unequip(slot.Key);
        else if (BagSlot.IsGear(itemId)) c.Equip((ushort)itemId);
    }

    public void UpdateHover(WorldConnection c)
    {
        var mouse = main.GetViewport().GetMousePosition();
        var overUi = main.GetViewport().GuiGetHoveredControl() is not null;
        HoverId = overUi ? 0 : main.Stage.PickEntity(mouse);
        var npc = !overUi && HoverId == 0 && main.Stage.PickNpc(mouse) is not null;
        Input.SetDefaultCursorShape(HoverId != 0 && c.Entities.TryGet(HoverId, out var e) && e.Kind == WorldEntityKinds.Monster ? Input.CursorShape.Cross : npc ? Input.CursorShape.PointingHand : Input.CursorShape.Arrow);
    }

    /// <summary>왼쪽 클릭 한 번 (UI 가 받지 않은 것).</summary>
    public void Click(Vector2 screen)
    {
        if (main.Connection is not { } c || c.Combat.IsDead) return;
        if (main.Stage.PickEntity(screen) is var id and not 0)
        {
            if (c.Entities.TryGet(id, out var e) && e.Kind == WorldEntityKinds.Monster) Attack(id);
            else c.SelectTarget(id);
        }
        else if (main.Stage.PickNpc(screen) is { } npc)
        {
            Visit(npc);
        }
        else if (main.Camera.GroundAt(screen) is { } ground)
        {
            MoveTo(ground.X, ground.Z);
            _holding = true;
            if (_route.Count > 0) Fx.Ring(main, new Vector3(_route[^1].X, 0, _route[^1].Z), new Color("ffe0a0"), 0.75f, 0.2f, 0.45f);
        }
    }

    private bool HandleKey(WorldConnection c, Key key)
    {
        switch (key)
        {
            case Key.Key1:
                Cast(WanderSkills.Attack);
                break;
            case Key.Key2:
                Cast(WanderSkills.Smash);
                break;
            case Key.Tab:
                if (WanderSession.NearestMonster(c) is { } monster) c.SelectTarget(monster.Id);
                break;
            case Key.Escape:
                if (main.Hud.CloseWindows()) break;
                Stop();
                c.SelectTarget(0);
                break;
            case Key.R:
                if (c.Combat.IsDead) c.Respawn();
                break;
            case Key.Enter or Key.KpEnter:
                main.Hud.FocusChat();
                break;
            case Key.I:
                main.Hud.ToggleBag();
                break;
            case Key.Q:
                main.Hud.ToggleQuest();
                break;
            case Key.P:
                main.Hud.ToggleParty();
                break;
            case Key.G:
                main.Hud.ToggleGuild();
                break;
            case Key.M:
                main.Hud.ToggleMail();
                break;
            case Key.N:
                main.Hud.ToggleAuction();
                break;
            case Key.T:
                VisitNearest(NpcRole.Quest);
                break;
            case Key.B:
                VisitNearest(NpcRole.Storage);
                break;
            default:
                return false;
        }

        return true;
    }

    private void VisitNearest(NpcRole role)
    {
        var near = main.Stage.Npcs.Where(n => n.Npc.Role == role).OrderBy(n => n.Actor.Position.DistanceTo(main.Self)).Select(n => (NpcSpot?)n.Npc).FirstOrDefault();
        if (near is { } npc) Visit(npc);
        else main.Hud.Notice(Texts.Get("hud.not_on_map"));
    }

    public void Handle(InputEvent @event)
    {
        var c = main.Connection;
        if (c?.Zone is null || !main.Hud.IsGameVisible) return;
        switch (@event)
        {
            case InputEventMouseButton { Pressed: true } mouse:
                if (mouse.ButtonIndex == MouseButton.WheelUp) main.Camera.Zoom(-1);
                else if (mouse.ButtonIndex == MouseButton.WheelDown) main.Camera.Zoom(1);
                else if (mouse.ButtonIndex == MouseButton.Left)
                {
                    main.GetViewport().GuiReleaseFocus();
                    Click(mouse.Position);
                }

                break;
            case InputEventKey { Pressed: true, Echo: false } key when !main.Hud.IsTyping:
                if (HandleKey(c, key.Keycode)) main.GetViewport().SetInputAsHandled();
                break;
        }
    }
}
