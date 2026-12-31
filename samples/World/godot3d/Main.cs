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
    private readonly QueueDispatcher _queue = NeoGodot.MainThread;
    private Landscape? _scene;
    private ZoneInfo? _zone;
    private Hud _hud = null!;
    private Overlay _overlay = null!;
    private MeshInstance3D _targetMarker = null!;
    private MeshInstance3D _hoverMarker = null!;

    public CameraRig Camera { get; } = new();

    public WorldConnection? Connection => Session?.Connection;

    public WanderMap? Map { get; private set; }

    public string SelfName => Session?.Character?.Name ?? "";

    /// <summary>화면에서 내가 선 곳 (예측 위치를 부드럽게 따라간다).</summary>
    public Vector3 Self { get; private set; }

    public Stage Stage { get; }

    public Controls Controls { get; }

    internal WanderSession? Session { get; private set; }

    // 검증(Scenario3D)이 들여다보는 것
    internal Hud Hud => _hud;

    internal Overlay Overlay => _overlay;

    internal Landscape? Scene => _scene;

    public Main() => (Stage, Controls) = (new Stage(this), new Controls(this));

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

        Session = new WanderSession(server, _queue, profile, webSocket: webSocket, tlsPin: tlsPin);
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
        var signIn = await Session!.SignInAsync();
        if (signIn.IsFailure)
        {
            _hud.LobbyStatus(Texts.Get("game.login_failed", signIn.Error!.Message));
            return false;
        }

        _hud.LobbyStatus(Texts.Get("game.welcome", Session.User!.DisplayName ?? Session.User.Id));
        _hud.ShowCharacters(await Session.CharactersAsync());
        return true;
    }

    public async void CreateCharacter(string name) => await CreateCharacterAsync(name);

    internal async Task CreateCharacterAsync(string name)
    {
        var created = await Session!.CreateAsync(name);
        _hud.LobbyStatus(created.IsSuccess ? Texts.Get("game.created", created.Value.Name) : Texts.Get("game.create_failed", created.Error!.Message));
        if (created.IsSuccess) _hud.ShowCharacters(await Session.CharactersAsync());
    }

    public async void EnterCharacter(string id) => await EnterCharacterAsync(id);

    internal async Task EnterCharacterAsync(string id)
    {
        var character = (await Session!.CharactersAsync()).FirstOrDefault(c => id.Length == 0 || c.Id == id);
        if (character is null)
        {
            _hud.ShowLobby(Texts.Get("game.no_character"));
            return;
        }

        _hud.LobbyStatus(Texts.Get("game.entering"));
        var entered = await Session.EnterAsync(character);
        if (entered.IsFailure)
        {
            _hud.ShowLobby(Texts.Get("game.enter_failed", entered.Error!.Message));
            return;
        }

        var c = Session.Connection!;
        _hud.Attach(c);
        _zone = null;
        c.ChatReceived += m =>
        {
            _hud.Log(WanderText.ChatLine(m));
            if (m.Channel == WorldChatChannels.Say) _overlay.Bubble(m.From, m.Text);
        };
        c.GoldPicked += g => _overlay.Float(Texts.Get("game.gold_up", g.Amount), Self + Vector3.Up * 2.4f, new Color("ffd94a"), 18);
        c.Reconnecting += () => _hud.Notice(Texts.Get("game.rejoining"));
        c.Kicked += reason => _hud.Log(Texts.Get("game.kicked_line", reason));
        c.Disconnected += d =>
        {
            if (!d.WillReconnect) _hud.ShowLobby(Texts.Get("game.connection_ended_retry", d));
        };
        c.Combat.CombatEvent += Stage.OnCombat;
        c.Combat.LeveledUp += level =>
        {
            _hud.Log(Texts.Get("game.level_up_line", level));
            _overlay.Float(Texts.Get("game.level_up", level), Self + Vector3.Up * 3, new Color("ffe27a"), 34);
            Fx.Ring(this, Self, new Color("ffd75a"), 0.4f, 4, 0.9f);
            Fx.Burst(this, Self + Vector3.Up, new Color("ffe27a"), 40, 7, 0.3f);
        };
        c.Combat.LootReceived += loot =>
        {
            _hud.Log(Texts.Get("game.loot_line", loot.Gold, string.Concat(loot.Items.Select(i => $", {WanderItems.Name(i.ItemId)} ×{i.Count}"))));
            var line = 0;
            foreach (var item in loot.Items) _overlay.Float($"{WanderItems.Name(item.ItemId)} ×{item.Count}", Self + Vector3.Up * (2.9f + 0.45f * line++), new Color("9fe0ff"), 17);
        };
        c.Combat.EquipResult += r => { if (r.Code != WorldEquipResultCodes.Ok) _hud.Notice(Texts.Get("game.cannot_wear", r.Code)); };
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
        Controls.Steer(c, delta);

        // 예측 위치는 20Hz 로 뛴다 — 화면에서는 부드럽게 따라간다
        var at = new Vector3(c.Movement.X, 0, c.Movement.Z);
        Self = Self.DistanceTo(at) > 4 ? at : Self.Lerp(at, 1 - Mathf.Exp(-18 * (float)delta));
        Stage.Sync(c, (float)delta);
        Camera.Follow(Self, (float)delta);
        Controls.UpdateHover(c);
        Stage.Mark(_targetMarker, c.Combat.TargetId);
        Stage.Mark(_hoverMarker, Controls.HoverId == c.Combat.TargetId ? 0 : Controls.HoverId);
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
            _hud.Log(Texts.Get("game.entered_map", Map!.Name));
            return;
        }

        Stage.Clear();
        Controls.Stop();
        ShowMap(WanderMaps.Of(c.Zone!.MapId, c.Zone.ZoneWidth, c.Zone.ZoneHeight));
        Controls.Path = new WanderPath(WanderMaps.LandOf(Map!));
        _hud.ShowMap(Map!);
        _hud.Log(Texts.Get("game.entered_map", Map!.Name));
        Self = new Vector3(c.Movement.X, 0, c.Movement.Z);
        if (firstZone) Camera.Distance = 21; // 로비의 먼 화면에서 다가온다
        Camera.Snap(Self);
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

    public override void _UnhandledInput(InputEvent @event) => Controls.Handle(@event);

    public override void _ExitTree() => Session?.Dispose();
}
