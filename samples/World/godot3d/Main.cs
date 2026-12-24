using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// Neo Wander 3D — 쿼터뷰(디아블로 식) 클라이언트. 서버 · SDK · 규칙은 2D 클라이언트(<c>samples/World/godot</c>)와 같고 보여 주는 것과 조작만 다르다.
/// <list type="bullet">
/// <item>왼쪽 클릭: 바닥이면 걸어간다(누르고 있으면 따라간다 · 장애물은 돌아간다), 몬스터면 다가가 친다, NPC 면 다가가 말한다. WASD 는 화면 방향으로 걷기, 휠은 거리</item>
/// <item>1 공격 · 2 강타 · Tab 가까운 몬스터 · R 부활 · Enter 채팅 · Esc 닫기 / 타깃 풀기</item>
/// <item>I 가방 · Q 퀘스트/거래 · P 파티 · G 길드/창고 · T 말하기 · B 창고 · M 우편 · N 경매</item>
/// </list>
/// 실행 인자: <c>-- --server=http://localhost:5090</c> · <c>--profile=이름</c> · <c>--websocket</c> · <c>--tls-pin=지문</c> · <c>--scenario</c> (헤드리스 검증 후 종료).
/// </summary>
public partial class Main : Node3D
{
    private const double SendInterval = 0.05; // 20Hz
    private const float PickPixels = 34;
    private const float MonsterGap = 1.25f;

    private readonly QueueDispatcher _queue = NeoGodot.MainThread;
    private readonly Dictionary<uint, (Actor Actor, int Look)> _actors = new();
    private readonly List<(NpcSpot Npc, Actor Actor)> _npcs = [];
    private readonly List<(float X, float Z)> _route = [];
    private WanderSession? _session;
    private WanderPath? _path;
    private Landscape? _scene;
    private ZoneInfo? _zone;
    private Hud _hud = null!;
    private Overlay _overlay = null!;
    private MeshInstance3D _targetMarker = null!;
    private MeshInstance3D _hoverMarker = null!;
    private Vector3 _self;
    private uint _chase;
    private WanderSkill? _queued;
    private NpcSpot? _visit;
    private bool _holding;
    private double _sinceSend;
    private double _sinceRoute;
    private double _sinceCast;

    public CameraRig Camera { get; } = new();

    public WorldConnection? Connection => _session?.Connection;

    public WanderMap? Map { get; private set; }

    public string SelfName => _session?.Character?.Name ?? "";

    public uint HoverId { get; private set; }

    public IEnumerable<KeyValuePair<uint, Actor>> Actors => _actors.Select(a => KeyValuePair.Create(a.Key, a.Value.Actor));

    public IReadOnlyList<(NpcSpot Npc, Actor Actor)> NpcActors => _npcs;

    // 검증(Scenario3D)이 들여다보는 것
    internal Hud Hud => _hud;

    internal Overlay Overlay => _overlay;

    internal Landscape? Scene => _scene;

    internal int RouteCount => _route.Count;

    internal bool IsChasing => _chase != 0;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs().ToDictionary(a => a.Split('=')[0], a => a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "");
        var server = new Uri(args.TryGetValue("--server", out var url) && url.Length > 0 ? url : "http://localhost:5090/");
        var webSocket = args.ContainsKey("--websocket");
        var tlsPin = args.TryGetValue("--tls-pin", out var pin) && pin.Length > 0 ? pin : null;
        var profile = args.TryGetValue("--profile", out var name) && name.Length > 0 ? name : "player";
        var scenario = args.ContainsKey("--scenario");
        if (scenario) profile = "scenario3d-" + Guid.NewGuid().ToString("N")[..6];

        Camera.Current = true;
        AddChild(Camera);
        AddChild(_targetMarker = Fx.Marker(new Color("ff5a3c")));
        AddChild(_hoverMarker = Fx.Marker(new Color("ffe9b0")));
        var layer = new CanvasLayer();
        AddChild(layer);
        layer.AddChild(_overlay = new Overlay(this) { Theme = WanderTheme.Create() });
        layer.AddChild(_hud = new Hud(this));
        ShowMap(WanderMaps.Meadow); // 로비 뒤의 풍경
        Camera.Distance = 26;
        Camera.Snap(new Vector3(96, 0, 94));

        _session = new WanderSession(server, _queue, profile, webSocket: webSocket, tlsPin: tlsPin);
        if (scenario)
        {
            var code = await new Scenario3D(this, server, _queue, webSocket, tlsPin).RunAsync(args.TryGetValue("--shots", out var shots) ? shots : null);
            GetTree().Quit(code);
            return;
        }

        await SignInAsync();
    }

    internal async Task<bool> SignInAsync()
    {
        var signIn = await _session!.SignInAsync();
        if (signIn.IsFailure)
        {
            _hud.LobbyStatus("로그인 실패: " + signIn.Error!.Message);
            return false;
        }

        _hud.LobbyStatus($"게스트 {_session.User!.DisplayName ?? _session.User.Id} — 캐릭터를 고르거나 만드세요");
        _hud.ShowCharacters(await _session.CharactersAsync());
        return true;
    }

    public async void CreateCharacter(string name) => await CreateCharacterAsync(name);

    internal async Task CreateCharacterAsync(string name)
    {
        var created = await _session!.CreateAsync(name);
        _hud.LobbyStatus(created.IsSuccess ? $"{created.Value.Name} 을(를) 만들었습니다" : "만들지 못함: " + created.Error!.Message);
        if (created.IsSuccess) _hud.ShowCharacters(await _session.CharactersAsync());
    }

    public async void EnterCharacter(string id) => await EnterCharacterAsync(id);

    internal async Task EnterCharacterAsync(string id)
    {
        var character = (await _session!.CharactersAsync()).FirstOrDefault(c => id.Length == 0 || c.Id == id);
        if (character is null)
        {
            _hud.ShowLobby("캐릭터를 찾지 못했습니다");
            return;
        }

        _hud.LobbyStatus("들어가는 중…");
        var entered = await _session.EnterAsync(character);
        if (entered.IsFailure)
        {
            _hud.ShowLobby("들어가지 못함: " + entered.Error!.Message);
            return;
        }

        var c = _session.Connection!;
        _hud.Attach(c);
        _zone = null;
        c.ChatReceived += m =>
        {
            _hud.Log(WanderText.ChatLine(m));
            if (m.Channel == WorldChatChannels.Say) _overlay.Bubble(m.From, m.Text);
        };
        c.GoldPicked += g => _overlay.Float($"+{g.Amount} 골드", _self + Vector3.Up * 2.4f, new Color("ffd94a"), 18);
        c.Reconnecting += () => _hud.Notice("연결이 끊겨 다시 들어가는 중…");
        c.Kicked += reason => _hud.Log($"(다른 곳에서 접속해 끊겼습니다: {reason})");
        c.Disconnected += d =>
        {
            if (!d.WillReconnect) _hud.ShowLobby($"연결이 끝났습니다 ({d}) — 다시 들어가세요");
        };
        c.Combat.CombatEvent += OnCombat;
        c.Combat.LeveledUp += level =>
        {
            _hud.Log($"(레벨 {level}!)");
            _overlay.Float($"레벨 {level}!", _self + Vector3.Up * 3, new Color("ffe27a"), 34);
            Fx.Ring(this, _self, new Color("ffd75a"), 0.4f, 4, 0.9f);
            Fx.Burst(this, _self + Vector3.Up, new Color("ffe27a"), 40, 7, 0.3f);
        };
        c.Combat.LootReceived += loot =>
        {
            _hud.Log($"(얻음: 골드 {loot.Gold}{string.Concat(loot.Items.Select(i => $", {WanderItems.Name(i.ItemId)} ×{i.Count}"))})");
            var line = 0;
            foreach (var item in loot.Items) _overlay.Float($"{WanderItems.Name(item.ItemId)} ×{item.Count}", _self + Vector3.Up * (2.9f + 0.45f * line++), new Color("9fe0ff"), 17);
        };
        c.Combat.EquipResult += r => { if (r.Code != WorldEquipResultCodes.Ok) _hud.Notice($"낄 수 없습니다 (코드 {r.Code})"); };
        c.Combat.SkillResult += r =>
        {
            if (r.Code is not (WorldSkillResultCodes.Ok or WorldSkillResultCodes.GlobalCooldown or WorldSkillResultCodes.Cooldown)) _hud.Notice(WanderText.SkillReason(r.Code));
        };
    }

    // ── 프레임 ──────────────────────────────────────────────────────

    public override void _Process(double delta)
    {
        var c = Connection;
        if (c?.Zone is null || !_hud.IsGameVisible)
        {
            _targetMarker.Visible = _hoverMarker.Visible = false;
            return;
        }

        if (!ReferenceEquals(_zone, c.Zone)) EnterZone(c);
        Steer(c, delta);

        // 예측 위치는 20Hz 로 뛴다 — 화면에서는 부드럽게 따라간다
        var at = new Vector3(c.Movement.X, 0, c.Movement.Z);
        _self = _self.DistanceTo(at) > 4 ? at : _self.Lerp(at, 1 - Mathf.Exp(-18 * (float)delta));
        SyncActors(c, (float)delta);
        Camera.Follow(_self, (float)delta);
        UpdateHover(c);
        Mark(_targetMarker, c.Combat.TargetId);
        Mark(_hoverMarker, HoverId == c.Combat.TargetId ? 0 : HoverId);
        _hud.Update(c, delta);
    }

    private void EnterZone(WorldConnection c)
    {
        var firstZone = _zone is null;
        var seamless = _zone is { Continent: not 0 } before && before.Continent == c.Zone!.Continent;
        _zone = c.Zone;
        if (seamless)
        {
            // 걸어서 이어진 대륙 안 — 모습 · 카메라 · 가던 길을 그대로 두고 빛과 이름만
            ShowMap(WanderMaps.Of(c.Zone!.MapId, c.Zone.ZoneWidth, c.Zone.ZoneHeight));
            _hud.ShowMap(Map!);
            _hud.Log($"({Map!.Name} 에 들어왔습니다)");
            return;
        }

        ClearActors();
        StopMoving();
        ShowMap(WanderMaps.Of(c.Zone!.MapId, c.Zone.ZoneWidth, c.Zone.ZoneHeight));
        _path = new WanderPath(WanderMaps.LandOf(Map!));
        _hud.ShowMap(Map!);
        _hud.Log($"({Map!.Name} 에 들어왔습니다)");
        _self = new Vector3(c.Movement.X, 0, c.Movement.Z);
        if (firstZone) Camera.Distance = 21; // 로비의 먼 화면에서 다가온다
        Camera.Snap(_self);
    }

    private void ShowMap(WanderMap map)
    {
        if (Map == map && _scene is not null) return;
        var sameLand = _scene is not null && Map is not null && WanderMaps.LandOf(Map) == WanderMaps.LandOf(map);
        Map = map;
        if (sameLand)
        {
            _scene!.SetMood(map.Theme, instant: false);
            return;
        }

        _scene?.QueueFree();
        AddChild(_scene = new Landscape(map));
    }

    private void ClearActors()
    {
        foreach (var (actor, _) in _actors.Values) actor.QueueFree();
        foreach (var (_, actor) in _npcs) actor.QueueFree();
        _actors.Clear();
        _npcs.Clear();
    }

    private void SyncActors(WorldConnection c, float dt)
    {
        // 정의로 온 NPC (맵마다 고정된 자리)
        var spots = Npcs.On(c).ToList();
        if (spots.Count != _npcs.Count)
        {
            foreach (var (_, actor) in _npcs) actor.QueueFree();
            _npcs.Clear();
            foreach (var npc in spots)
            {
                var actor = Actor.Npc(npc.Role, npc.Id);
                AddChild(actor);
                actor.Position = new Vector3(npc.X, 0, npc.Z);
                actor.Face(Mathf.Pi / 4, snap: true); // 카메라 쪽
                _npcs.Add((npc, actor));
            }
        }

        foreach (var (npc, actor) in _npcs)
        {
            if (npc.Role != NpcRole.Mail && _self.DistanceTo(actor.Position) < 6) actor.FaceTo(_self);
        }

        // 나
        var weapon = c.Combat.Equipped.GetValueOrDefault(WorldEquipSlots.Weapon);
        var armor = c.Combat.Equipped.GetValueOrDefault(WorldEquipSlots.Armor);
        var me = Ensure(c.EntityId, HashCode.Combine(weapon, armor), () => Actor.Player(weapon, armor), _self);
        me.MoveTo(_self, dt);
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
            if (e.Kind == WorldEntityKinds.Monster && _self.DistanceTo(at) < MonsterGap)
            {
                var away = actor.Position - _self;
                away.Y = 0;
                at = _self + (away.LengthSquared() > 0.01f ? away.Normalized() : Vector3.Forward) * MonsterGap;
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
        AddChild(actor);
        actor.Position = at;
        actor.Face(Mathf.Pi / 2 - rotation, snap: true);
        _actors[id] = (actor, look);
        return actor;
    }

    private void OnCombat(CombatEvent e)
    {
        var c = Connection;
        if (c is null) return;
        var mine = e.SourceId == c.EntityId;
        var onMe = e.TargetId == c.EntityId;
        _actors.TryGetValue(e.TargetId, out var target);
        if (_actors.TryGetValue(e.SourceId, out var source) && target.Actor is not null) source.Actor.PlayAttack(target.Actor.Position);
        if (target.Actor is not { } hit) return;
        hit.PlayHit();
        var critical = ((WorldCombatFlags)e.Flags & WorldCombatFlags.Critical) != 0;
        var at = hit.Position + Vector3.Up * (hit.Height * 0.55f);
        _overlay.Float(critical ? $"{e.Amount}!" : $"{e.Amount}", hit.Position + Vector3.Up * hit.Height, onMe ? new Color("ff6a5a") : critical ? new Color("ffb43c") : mine ? new Color("fff4dc") : new Color("b8b0a0"), critical ? 34 : mine || onMe ? 25 : 18);
        Fx.Burst(this, at, onMe ? new Color("ff4a3a") : new Color("ffd9a0"), critical ? 26 : 12, critical ? 7 : 4);
        if (e.SkillId == WanderSkills.Smash.Id)
        {
            Fx.Ring(this, hit.Position, new Color("ff8a3c"), 0.3f, 2.6f, 0.4f);
            if (mine) Camera.Shake(0.35f);
        }

        if (onMe) Camera.Shake(0.18f);
    }

    private void Mark(MeshInstance3D marker, uint id)
    {
        marker.Visible = id != 0 && _actors.TryGetValue(id, out var a) && !a.Actor.IsDead;
        if (marker.Visible) marker.Position = _actors[id].Actor.Position + Vector3.Up * 0.07f;
    }

    // ── 조작 ────────────────────────────────────────────────────────

    /// <summary>걷기 · 쫓기 · 치기를 서버 틱에 맞춰(20Hz) 보낸다.</summary>
    private void Steer(WorldConnection c, double delta)
    {
        _sinceSend += delta;
        _sinceRoute += delta;
        _sinceCast += delta;
        if (_sinceSend < SendInterval) return;
        var step = WanderSession.Speed * (float)Math.Min(_sinceSend, 0.1);
        _sinceSend = 0;
        if (c.Combat.IsDead || c.State != WorldConnectionState.Entered)
        {
            StopMoving();
            return;
        }

        if (!_hud.IsTyping && KeyDirection() is { } keys && keys != Vector2.Zero)
        {
            StopMoving();
            Walk(keys.X * step, keys.Y * step);
            return;
        }

        if (_holding && !Input.IsMouseButtonPressed(MouseButton.Left)) _holding = false;
        if (_holding && _sinceRoute > 0.12 && Camera.GroundAt(GetViewport().GetMousePosition()) is { } ground) RouteTo(ground.X, ground.Z);

        if (_visit is { } npc && Distance(c, npc.X, npc.Z) < 2.6f)
        {
            StopMoving();
            Me?.FaceTo(new Vector3(npc.X, 0, npc.Z));
            _hud.OpenNpc(c, npc);
        }

        if (_chase != 0) Chase(c);
        FollowRoute(c, step);
    }

    private Actor? Me => Connection is { } c && _actors.TryGetValue(c.EntityId, out var a) ? a.Actor : null;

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
        _session!.Step(dx, dz);
        Me?.Face(Mathf.Atan2(dz, dx));
    }

    private void StopMoving()
    {
        _route.Clear();
        (_chase, _queued, _visit, _holding) = (0, null, null, false);
    }

    private void RouteTo(float x, float z)
    {
        var c = Connection!;
        _sinceRoute = 0;
        _route.Clear();
        _route.AddRange(_path!.Find(c.Movement.X, c.Movement.Z, x, z));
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
        if (Connection is null || _path is null) return;
        StopMoving();
        RouteTo(x, z);
    }

    /// <summary>몬스터를 골라 쫓아가 쓰러질 때까지 친다.</summary>
    public void Attack(uint id)
    {
        if (Connection is not { } c) return;
        StopMoving();
        _chase = id;
        if (c.Combat.TargetId != id) c.SelectTarget(id);
    }

    /// <summary>NPC 에게 다가가 용건을 연다.</summary>
    public void Visit(NpcSpot npc)
    {
        if (Connection is null) return;
        StopMoving();
        RouteTo(npc.X, npc.Z);
        _visit = npc;
    }

    /// <summary>스킬 단추: 타깃(없으면 가까운 몬스터)에게 다가가 쓴다.</summary>
    public void Cast(WanderSkill skill)
    {
        if (Connection is not { } c || c.Combat.IsDead) return;
        var id = c.Combat.TargetId;
        if (id == 0 || !c.Entities.TryGet(id, out var e) || e.Kind != WorldEntityKinds.Monster || e.Anim == 3) id = WanderSession.NearestMonster(c)?.Id ?? 0;
        if (id == 0)
        {
            _hud.Notice("가까운 몬스터가 없습니다");
            return;
        }

        if (_chase != id) Attack(id);
        _queued = skill;
    }

    public void ToggleEquip(int itemId)
    {
        if (Connection is not { } c) return;
        var slot = c.Combat.Equipped.FirstOrDefault(e => e.Value == itemId);
        if (slot.Key != 0) c.Unequip(slot.Key);
        else if (BagSlot.IsGear(itemId)) c.Equip((ushort)itemId);
    }

    /// <summary>화면의 한 점 아래에 있는 몬스터 · 플레이어 (발에서 머리까지의 선분과의 거리로).</summary>
    internal uint PickEntity(Vector2 screen)
    {
        var c = Connection;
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

    internal NpcSpot? PickNpc(Vector2 screen)
        => _npcs.Select(n => (n.Npc, D: ScreenDistance(n.Actor, screen))).Where(n => n.D < PickPixels).OrderBy(n => n.D).Select(n => (NpcSpot?)n.Npc).FirstOrDefault();

    private float ScreenDistance(Actor actor, Vector2 screen)
    {
        if (Camera.IsPositionBehind(actor.Position)) return float.MaxValue;
        var foot = Camera.UnprojectPosition(actor.Position);
        var head = Camera.UnprojectPosition(actor.Position + Vector3.Up * actor.Height);
        return screen.DistanceTo(Geometry2D.GetClosestPointToSegment(screen, foot, head));
    }

    private void UpdateHover(WorldConnection c)
    {
        var mouse = GetViewport().GetMousePosition();
        var overUi = GetViewport().GuiGetHoveredControl() is not null;
        HoverId = overUi ? 0 : PickEntity(mouse);
        var npc = !overUi && HoverId == 0 && PickNpc(mouse) is not null;
        Input.SetDefaultCursorShape(HoverId != 0 && c.Entities.TryGet(HoverId, out var e) && e.Kind == WorldEntityKinds.Monster ? Input.CursorShape.Cross : npc ? Input.CursorShape.PointingHand : Input.CursorShape.Arrow);
    }

    /// <summary>왼쪽 클릭 한 번 (UI 가 받지 않은 것).</summary>
    internal void Click(Vector2 screen)
    {
        if (Connection is not { } c || c.Combat.IsDead) return;
        if (PickEntity(screen) is var id and not 0)
        {
            if (c.Entities.TryGet(id, out var e) && e.Kind == WorldEntityKinds.Monster) Attack(id);
            else c.SelectTarget(id);
        }
        else if (PickNpc(screen) is { } npc)
        {
            Visit(npc);
        }
        else if (Camera.GroundAt(screen) is { } ground)
        {
            MoveTo(ground.X, ground.Z);
            _holding = true;
            if (_route.Count > 0) Fx.Ring(this, new Vector3(_route[^1].X, 0, _route[^1].Z), new Color("ffe0a0"), 0.75f, 0.2f, 0.45f);
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        var c = Connection;
        if (c?.Zone is null || !_hud.IsGameVisible) return;
        switch (@event)
        {
            case InputEventMouseButton { Pressed: true } mouse:
                if (mouse.ButtonIndex == MouseButton.WheelUp) Camera.Zoom(-1);
                else if (mouse.ButtonIndex == MouseButton.WheelDown) Camera.Zoom(1);
                else if (mouse.ButtonIndex == MouseButton.Left)
                {
                    GetViewport().GuiReleaseFocus();
                    Click(mouse.Position);
                }

                break;
            case InputEventKey { Pressed: true, Echo: false } key when !_hud.IsTyping:
                if (HandleKey(c, key.Keycode)) GetViewport().SetInputAsHandled();
                break;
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
                if (_hud.CloseWindows()) break;
                StopMoving();
                c.SelectTarget(0);
                break;
            case Key.R:
                if (c.Combat.IsDead) c.Respawn();
                break;
            case Key.Enter or Key.KpEnter:
                _hud.FocusChat();
                break;
            case Key.I:
                _hud.ToggleBag();
                break;
            case Key.Q:
                _hud.ToggleQuest();
                break;
            case Key.P:
                _hud.ToggleParty();
                break;
            case Key.G:
                _hud.ToggleGuild();
                break;
            case Key.M:
                _hud.ToggleMail();
                break;
            case Key.N:
                _hud.ToggleAuction();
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
        var near = _npcs.Where(n => n.Npc.Role == role).OrderBy(n => n.Actor.Position.DistanceTo(_self)).Select(n => (NpcSpot?)n.Npc).FirstOrDefault();
        if (near is { } npc) Visit(npc);
        else _hud.Notice("이 맵에는 없습니다");
    }

    public override void _ExitTree() => _session?.Dispose();
}
