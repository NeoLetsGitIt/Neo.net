using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>
/// 빙글 비행기 (3D). 비행기 위치는 서버가 준 식(A0 + Speed × 시간)으로 프레임마다 계산하고, 판정은 누른 시각을 받은 서버가 한다.
/// 내 자리가 언제나 카메라 앞(90도)에 오게 돌려 그린다.
/// </summary>
public partial class PlaneSpinView : GameView
{
    private const float R = 3f;
    private const float Top = 1.05f; // 기둥 꼭대기

    private readonly Node3D _world = new();
    private readonly Node3D _plane = new();
    private readonly List<Node3D> _paddles = new();
    private readonly List<List<Node3D>> _coins = new();
    private readonly List<Sprite3D> _faces = new();
    private MeshInstance3D _arm = null!;
    private MeshInstance3D _shadow = null!;
    private Node3D _propeller = null!;
    private Label _hint = null!;
    private Button _tap = null!;
    private PlaneSpinState? _state;
    private Room? _room;
    private double _localTap;
    private double _nextAuto;
    private bool _alive;

    public override void _Ready()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill;
        var sky = this.Add(new PanelContainer { SizeFlagsVertical = SizeFlags.ExpandFill });
        sky.AddThemeStyleboxOverride("panel", Ui.Box(new Color("d9f3ff"), 28, 0));
        var frame = sky.Add(new SubViewportContainer { Stretch = true, SizeFlagsVertical = SizeFlags.ExpandFill });
        frame.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Tap();
        };
        var viewport = frame.Add(new SubViewport { OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X });
        viewport.AddChild(_world);
        var camera = _world.Add(new Camera3D { Fov = 52, KeepAspect = Camera3D.KeepAspectEnum.Width });
        camera.LookAtFromPosition(new Vector3(0, 7.6f, 6.2f), new Vector3(0, 0, 0.25f), Vector3.Up);
        _world.Add(new DirectionalLight3D { RotationDegrees = new Vector3(-55, 35, 0), LightEnergy = 0.9f });
        _world.Add(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = Colors.White,
                AmbientLightEnergy = 0.55f,
            },
        });

        Disc(4.1f, -0.3f, 0.3f, "8fdcff");
        Disc(3.35f, 0f, 0.02f, "dff6ff");
        Disc(2.65f, 0f, 0.05f, "8edb72");
        Disc(0.75f, 0f, 0.14f, "b4ec92");
        Disc(0.2f, 0f, Top, "fff3dc", 0.28f);
        Disc(0.02f, Top, 0.35f, "ff7a6b", 0.42f);
        _arm = Mesh(_world, new BoxMesh { Size = new Vector3(0.05f, 0.05f, 1) }, "ffffff");
        _shadow = Mesh(_world, new CylinderMesh { TopRadius = 0.36f, BottomRadius = 0.36f, Height = 0.01f }, "00000055");

        _world.AddChild(_plane);
        Mesh(_plane, new CapsuleMesh { Radius = 0.16f, Height = 0.95f }, "f2495c").RotationDegrees = new Vector3(90, 0, 0);
        Mesh(_plane, new BoxMesh { Size = new Vector3(1.15f, 0.05f, 0.27f) }, "ffc933").Position = new Vector3(0, 0.03f, -0.08f);
        Mesh(_plane, new BoxMesh { Size = new Vector3(0.48f, 0.04f, 0.17f) }, "ffc933").Position = new Vector3(0, 0.05f, 0.4f);
        Mesh(_plane, new BoxMesh { Size = new Vector3(0.04f, 0.26f, 0.18f) }, "ffc933").Position = new Vector3(0, 0.18f, 0.4f);
        foreach (var side in new[] { -1, 1 })
        {
            Mesh(_plane, new SphereMesh { Radius = 0.1f, Height = 0.2f }, "ffffff").Position = new Vector3(side * 0.09f, 0.14f, -0.25f);
            Mesh(_plane, new SphereMesh { Radius = 0.055f, Height = 0.11f }, "4a3350").Position = new Vector3(side * 0.09f, 0.21f, -0.29f);
        }
        _propeller = _plane.Add(new Node3D { Position = new Vector3(0, 0, -0.5f) });
        Mesh(_propeller, new BoxMesh { Size = new Vector3(0.6f, 0.07f, 0.03f) }, "ffffff");

        _hint = this.Add(Ui.Text(Texts.Get("plane_spin.hint_tap"), 26, Ui.Soft, center: true));
        _hint.CustomMinimumSize = new Vector2(0, 72);
        _tap = this.Add(new Button { Text = Texts.Get("plane_spin.tap"), CustomMinimumSize = new Vector2(0, 180), FocusMode = FocusModeEnum.None });
        _tap.AddThemeFontSizeOverride("font_size", 52);
        _tap.ButtonDown += Tap;
        Ui.Paint(_tap, Ui.Accent, Colors.White);
    }

    public override void Show(Room room, Play play)
    {
        var next = BoardSession.View(play, BoardJsonContext.Default.PlaneSpinState);
        if (_paddles.Count == 0) Seat(room, next);
        var before = _state;
        _state = next;
        _room = room;
        _alive = play.Result is null && next.Coins[room.You] > 0;
        _tap.Disabled = !_alive;
        _tap.Text = _alive ? Texts.Get("plane_spin.tap") : play.Result is not null ? Texts.Get("plane_spin.end") : Texts.Get("plane_spin.out");

        for (var seat = 0; seat < _coins.Count; seat++)
        {
            while (_coins[seat].Count > next.Coins[seat]) Drop(seat);
        }

        if (before is null || next.Events == before.Events) return;
        if (next.LastHit >= 0 && next.AirFrom != before.AirFrom) Sfx.Hit(next.LastHit == room.You);
        if (next.Coins.Sum() < before.Coins.Sum()) Sfx.Loss(next.Coins[room.You] < before.Coins[room.You]);
        var texts = new List<string>();
        if (next.LastHit >= 0) texts.Add(Texts.Get("plane_spin.accuracy", room.Players[next.LastHit].Name, next.LastQuality));
        if (next.LastLoss >= 0) texts.Add(Texts.Get("plane_spin.last_loss", room.Players[next.LastLoss].Name));
        _hint.Text = string.Join(" · ", texts);
    }

    public override void _Process(double delta)
    {
        if (_state is not { } s || _room is not { } room) return;
        var now = Session.Now;
        var angle = Angle(now);
        var flying = now >= s.AirFrom && now < s.AirTo;
        var progress = flying ? (now - s.AirFrom) / (s.AirTo - s.AirFrom) : 0;
        var height = (float)(4 * progress * (1 - progress));

        var at = Point(angle, R - height * 0.35f, 0.32f + height * 1.5f);
        var ahead = Point(angle + Math.Sign(s.Speed), R, at.Y + (flying ? (float)(1 - 2 * progress) * 0.03f : 0));
        _plane.LookAtFromPosition(at, new Vector3(ahead.X, ahead.Y, ahead.Z), Vector3.Up);
        _plane.RotateObjectLocal(Vector3.Forward, -0.25f * Math.Sign(s.Speed));
        _propeller.RotateZ((float)delta * 30);
        var pole = new Vector3(0, Top + 0.05f, 0);
        _arm.LookAtFromPosition((pole + at) / 2, at, Vector3.Up);
        _arm.Scale = new Vector3(1, 1, pole.DistanceTo(at));
        _shadow.Position = Point(angle, R, 0.03f);
        _shadow.Scale = Vector3.One * (1 - height * 0.4f);

        for (var seat = 0; seat < _paddles.Count; seat++)
        {
            var tapped = seat == room.You ? Math.Max(_localTap, s.TapAt[seat]) : s.TapAt[seat];
            var up = now - tapped < 170 ? 1f : 0f;
            var paddle = _paddles[seat];
            paddle.Position = paddle.Position.Lerp(new Vector3(0, up * 0.4f, 0), Math.Min(1, (float)delta * 28));
            _faces[seat].Texture = Ui.Animal(seat, s.Coins[seat] <= 0 ? "sleep" : now - tapped < 500 ? "happy" : "idle");
            paddle.Scale = Vector3.One * (1 - paddle.Position.Y * 0.32f);
        }

        if (_alive) _tap.Modulate = new Color(1, 1, 1, now < Math.Max(_localTap, s.TapAt[room.You]) + s.Cooldown ? 0.6f : 1);
    }

    public override void _UnhandledKeyInput(InputEvent e)
    {
        if (e is InputEventKey { Pressed: true, Echo: false, Keycode: Key.Space }) Tap();
    }

    public override void AutoPlay()
    {
        if (_state is not { } s || !_alive || Session.Now < _nextAuto || (Session.Now >= s.AirFrom && Session.Now < s.AirTo)) return;
        var off = Mathf.PosMod(Angle(Session.Now) - 90 + 180, 360) - 180;
        if (Math.Abs(off) > 4) return;
        _nextAuto = Session.Now + 600;
        _tap.EmitSignal(BaseButton.SignalName.ButtonDown);
    }

    private void Tap()
    {
        if (!_alive) return;
        _localTap = Session.Now;
        Ui.Run(() => Session.ActAsync("tap", ("at", (long)Math.Round(_localTap))));
    }

    private double Turn => 90 - 360.0 * _room!.You / _room.Players.Count;

    /// <summary>화면에서의 비행기 각도 (내 자리 = 90도).</summary>
    private double Angle(double now) => (_state!.A0 + _state.Speed * (now - _state.T0) + Turn) % 360;

    private static Vector3 Point(double degrees, float radius, float y)
    {
        var a = degrees * Math.PI / 180;
        return new Vector3((float)Math.Cos(a) * radius, y, (float)Math.Sin(a) * radius);
    }

    /// <summary>자리마다 채 · 이름 · 코인.</summary>
    private void Seat(Room room, PlaneSpinState state)
    {
        _room = room;
        for (var seat = 0; seat < room.Players.Count; seat++)
        {
            var center = 360.0 * seat / room.Players.Count + Turn;
            var paddle = _world.Add(new Node3D());
            const int parts = 9;
            for (var i = 0; i < parts; i++)
            {
                var offset = (i - (parts - 1) / 2.0) * 2 * state.Reach / parts;
                var part = Mesh(paddle, new BoxMesh { Size = new Vector3((float)(2 * state.Reach / parts * Math.PI / 180 * (R + 0.45)) + 0.02f, 0.12f, 0.24f) },
                    i == parts / 2 ? "ffffff" : Ui.Seat(seat).ToHtml());
                part.Position = Point(center + offset, R + 0.45f, 0.08f);
                part.RotationDegrees = new Vector3(0, 90 - (float)(center + offset), 0);
            }

            _paddles.Add(paddle);

            var name = _world.Add(new Label3D
            {
                Text = seat == room.You ? Texts.Get("common.me") : room.Players[seat].Name,
                Font = Ui.Font,
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true,
                FontSize = 52,
                OutlineSize = 16,
                PixelSize = 0.0075f,
                Modulate = Colors.White,
                OutlineModulate = Ui.Seat(seat).Darkened(0.35f),
            });
            name.Position = Point(center, 1.75f, 0.12f) + new Vector3(0, 0, 0.42f);
            var face = _world.Add(new Sprite3D { Texture = Ui.Animal(seat), Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, PixelSize = 0.0042f, NoDepthTest = true, TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps });
            face.Position = Point(center, 1.75f, 0.45f) - new Vector3(0, 0, 0.2f);
            _faces.Add(face);

            _coins.Add(Enumerable.Range(0, state.Coins[seat]).Select(k =>
            {
                var coin = Mesh(_world, new CylinderMesh { TopRadius = 0.18f, BottomRadius = 0.18f, Height = 0.09f }, "ffc02e");
                coin.Position = Point(center + state.CoinOffset + k * 7.5, R + 0.62f, 0.06f);
                return (Node3D)coin;
            }).ToList());
        }
    }

    /// <summary>코인 하나가 튀어 떨어진다.</summary>
    private void Drop(int seat)
    {
        var coin = _coins[seat][^1];
        _coins[seat].RemoveAt(_coins[seat].Count - 1);
        var tween = coin.CreateTween().SetParallel();
        tween.TweenProperty(coin, "position", coin.Position * new Vector3(1.35f, 1, 1.35f) + new Vector3(0, 1.4f, 0), 0.45).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Quad);
        tween.TweenProperty(coin, "rotation", new Vector3(9, 4, 0), 0.9);
        tween.Chain().TweenProperty(coin, "scale", Vector3.One * 0.01f, 0.25);
        tween.Chain().TweenCallback(Callable.From(coin.QueueFree));
    }

    private void Disc(float radius, float bottom, float height, string color, float? bottomRadius = null) =>
        Mesh(_world, new CylinderMesh { TopRadius = radius, BottomRadius = bottomRadius ?? radius, Height = height, RadialSegments = 96 }, color)
            .Position = new Vector3(0, bottom + height / 2, 0);

    private static MeshInstance3D Mesh(Node parent, Mesh mesh, string color)
    {
        var albedo = new Color(color);
        return parent.Add(new MeshInstance3D
        {
            Mesh = mesh,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = albedo,
                Roughness = 0.75f,
                Transparency = albedo.A < 1 ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
            },
        });
    }
}
