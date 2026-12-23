using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoWander;

/// <summary>
/// 화면의 캐릭터 · 몬스터 · 물건 하나. 게임 상태를 갖지 않는다 — <see cref="Main"/> 이 프레임마다 위치를 주고, 애니메이션은 실제로 움직인 속도로 고른다
/// (서버의 anim 값은 공격 · 이동의 힌트일 뿐이라 멈춘 플레이어도 "이동" 으로 남을 수 있다).
/// </summary>
public partial class Actor : Node3D
{
    private readonly Node3D _model;
    private readonly AnimationPlayer? _player;
    private readonly string _idle;
    private readonly string _run;
    private readonly string _hit;
    private readonly string _death;
    private readonly string[] _attacks;
    private readonly bool _slime;
    private float _yaw;
    private float _wantedYaw;
    private float _speed;
    private double _busy;
    private double _time;
    private double _squash;
    private int _attackIndex;
    private bool _dead;

    private Actor(Node3D model, float height, string idle = "", string run = "", string hit = "", string death = "", string[]? attacks = null, bool slime = false)
    {
        _model = model;
        Height = height;
        (_idle, _run, _hit, _death, _attacks, _slime) = (idle, run, hit, death, attacks ?? [], slime);
        AddChild(model);
        _player = model.FindChildren("*", nameof(AnimationPlayer), owned: false).Cast<AnimationPlayer>().FirstOrDefault();
        if (_player is not null)
        {
            foreach (var name in new[] { idle, run }.Where(n => _player.HasAnimation(n))) _player.GetAnimation(name).LoopMode = Godot.Animation.LoopModeEnum.Linear;
            Play(idle, 0);
        }
    }

    /// <summary>이름표 · 피해 숫자를 띄울 높이 (m).</summary>
    public float Height { get; }

    public bool IsDead => _dead;

    /// <summary>지금 도는 애니메이션 (검증용).</summary>
    public string Animation => _player?.CurrentAnimation ?? "";

    // ── 만들기 ──────────────────────────────────────────────────────

    /// <summary>플레이어: 갑옷을 입으면 기사, 아니면 가벼운 차림. 무기를 끼면 손에 든다.</summary>
    public static Actor Player(ushort weapon, ushort armor)
    {
        var armored = armor != 0;
        var show = new List<string> { armored ? "Knight_Helmet" : "", armored ? "Knight_Cape" : "Rogue_Cape" };
        if (weapon != 0) show.Add(armored ? "1H_Sword" : "Knife");
        if (weapon != 0 && armored) show.Add("Round_Shield");
        string[] attacks = weapon != 0 ? ["1H_Melee_Attack_Slice_Diagonal", "1H_Melee_Attack_Chop"] : ["Unarmed_Melee_Attack_Punch_A", "Unarmed_Melee_Attack_Kick"];
        return Human(armored ? "knight" : "rogue", attacks, show);
    }

    /// <summary>역할이 있는 NPC.</summary>
    public static Actor Npc(NpcRole role, int id) => role switch
    {
        NpcRole.Mail => MailBox(),
        NpcRole.Storage => Human("barbarian", [], ["Barbarian_Hat", "Mug"]),
        NpcRole.Auction => Human("mage", [], ["Mage_Hat", "Spellbook_open"]),
        _ => id % 2 == 1 ? Human("mage", [], ["2H_Staff", "Mage_Hat"]) : Human("rogue_hooded", [], ["2H_Crossbow", "Rogue_Cape"]),
    };

    /// <summary>돌아다니는 마을 사람 (번호로 정한 모습).</summary>
    public static Actor Villager(uint id) => (id % 3) switch
    {
        0 => Human("barbarian", [], []),
        1 => Human("rogue", [], []),
        _ => Human("mage", [], []),
    };

    public static Actor Monster(ushort type) => type == 2 ? Wolf() : Slime();

    public static Actor Gold()
    {
        var root = new Node3D();
        var coins = GD.Load<PackedScene>("res://assets/dungeon/coin_stack_small.glb").Instantiate<Node3D>();
        coins.Scale = Vector3.One * 0.9f;
        root.AddChild(coins);
        var fade = new Gradient();
        fade.SetColor(0, new Color(1f, 0.85f, 0.3f));
        fade.SetColor(1, new Color(1f, 0.7f, 0.1f, 0));
        root.AddChild(new CpuParticles3D
        {
            Amount = 5, Lifetime = 1.4f, Mesh = Fx.Spark(0.16f), Position = Vector3.Up * 0.25f, EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere, EmissionSphereRadius = 0.4f,
            Direction = Vector3.Up, Spread = 10, Gravity = Vector3.Zero, InitialVelocityMin = 0.2f, InitialVelocityMax = 0.6f, ColorRamp = fade,
        });
        return new Actor(root, 0.6f);
    }

    private static Actor Human(string model, string[] attacks, List<string> show)
    {
        var scene = GD.Load<PackedScene>($"res://assets/characters/{model}.glb").Instantiate<Node3D>();
        // 모델에는 모든 무기 · 장신구가 함께 붙어 있다 — 손 · 머리 · 가슴의 것만 고른다
        foreach (var node in scene.FindChildren("*", nameof(MeshInstance3D), owned: false).Cast<MeshInstance3D>())
        {
            if (node.GetParent() is BoneAttachment3D) node.Visible = show.Contains(node.Name.ToString());
        }

        scene.Scale = Vector3.One * 0.8f;
        return new Actor(scene, 2.15f, "Idle", "Running_A", "Hit_A", "Death_A", attacks);
    }

    private static Actor Wolf()
    {
        var scene = GD.Load<PackedScene>("res://assets/characters/wolf.glb").Instantiate<Node3D>();
        scene.Scale = Vector3.One * 0.42f;
        return new Actor(scene, 1.35f, "Idle", "Gallop", "Idle_HitReact_Left", "Death", ["Attack"]);
    }

    private static Actor Slime()
    {
        var root = new Node3D();
        var body = new StandardMaterial3D
        {
            AlbedoColor = new Color(0.25f, 0.72f, 0.35f, 0.82f), Transparency = BaseMaterial3D.TransparencyEnum.Alpha, Roughness = 0.12f,
            RimEnabled = true, Rim = 0.7f, RimTint = 0.4f, EmissionEnabled = true, Emission = new Color(0.05f, 0.25f, 0.08f),
        };
        root.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.62f, Height = 1.0f, IsHemisphere = false }, MaterialOverride = body, Position = Vector3.Up * 0.42f });
        root.AddChild(new MeshInstance3D
        {
            Mesh = new SphereMesh { Radius = 0.26f, Height = 0.4f }, Position = Vector3.Up * 0.36f,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.1f, 0.42f, 0.18f), Roughness = 0.4f },
        });
        foreach (var side in new[] { -0.2f, 0.2f })
        {
            root.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.11f, Height = 0.24f }, MaterialOverride = new StandardMaterial3D { AlbedoColor = Colors.White, Roughness = 0.2f }, Position = new Vector3(side, 0.58f, 0.5f) });
            root.AddChild(new MeshInstance3D { Mesh = new SphereMesh { Radius = 0.055f, Height = 0.12f }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("101418"), Roughness = 0.2f }, Position = new Vector3(side, 0.57f, 0.595f) });
        }

        return new Actor(root, 1.15f, slime: true);
    }

    private static Actor MailBox()
    {
        var root = new Node3D();
        var wood = new StandardMaterial3D { AlbedoColor = new Color("5a4030"), Roughness = 0.9f };
        var blue = new StandardMaterial3D { AlbedoColor = new Color("2f6fa8"), Roughness = 0.5f, Metallic = 0.3f };
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.16f, 1.1f, 0.16f) }, MaterialOverride = wood, Position = Vector3.Up * 0.55f });
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.6f, 0.4f, 0.85f) }, MaterialOverride = blue, Position = Vector3.Up * 1.25f });
        root.AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.3f, BottomRadius = 0.3f, Height = 0.85f }, MaterialOverride = blue, Position = Vector3.Up * 1.45f, RotationDegrees = new Vector3(90, 0, 0) });
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.36f, 0.06f, 0.03f) }, MaterialOverride = wood, Position = new Vector3(0, 1.4f, 0.43f) });
        root.AddChild(new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.05f, 0.45f, 0.2f) }, MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("c0392b") }, Position = new Vector3(0.34f, 1.7f, 0) });
        return new Actor(root, 1.95f);
    }

    // ── 움직임 ──────────────────────────────────────────────────────

    /// <summary>서버 방향(라디안, x 축에서 z 축 쪽으로) → 모델은 +z 를 본다.</summary>
    public void Face(float radians, bool snap = false)
    {
        _wantedYaw = Mathf.Pi / 2 - radians;
        if (snap) _yaw = _wantedYaw;
    }

    public void FaceTo(Vector3 at)
    {
        var d = at - Position;
        if (d.X * d.X + d.Z * d.Z > 0.01f) Face(Mathf.Atan2(d.Z, d.X));
    }

    /// <summary>이번 프레임의 자리. 멀리 튀면(부활 · 되돌림) 속도로 치지 않는다.</summary>
    public void MoveTo(Vector3 at, float dt)
    {
        var moved = at.DistanceTo(Position);
        var speed = moved > 3 || dt <= 0 ? 0 : moved / dt;
        _speed = Mathf.Lerp(_speed, speed, 1 - Mathf.Exp(-14 * dt));
        Position = at;
    }

    public void PlayAttack(Vector3 target)
    {
        if (_dead) return;
        FaceTo(target);
        _squash = 0.35;
        if (_attacks.Length > 0) PlayOnce(_attacks[_attackIndex++ % _attacks.Length], 1.5f);
    }

    public void PlayHit()
    {
        if (_dead) return;
        _squash = -0.25;
        if (_busy <= 0 && _speed < 1) PlayOnce(_hit, 1.4f);
    }

    public void PlayEmote(string animation) => PlayOnce(animation, 1);

    public void SetDead(bool dead)
    {
        if (_dead == dead) return;
        _dead = dead;
        _busy = 0;
        if (dead) Play(_death, 0.1);
        else
        {
            _model.Scale = _slime ? Vector3.One : _model.Scale;
            Play(_idle, 0.1);
        }
    }

    public override void _Process(double delta)
    {
        _time += delta;
        _yaw = Mathf.LerpAngle(_yaw, _wantedYaw, 1 - Mathf.Exp(-14 * (float)delta));
        _model.Rotation = new Vector3(0, _yaw, 0);
        if (_slime)
        {
            AnimateSlime((float)delta);
            return;
        }

        if (_player is null || _dead) return;
        _busy -= delta;
        var running = _speed > 0.6f;
        if (_busy > 0 && !(running && _busy < 0.25)) return;
        Play(running ? _run : _idle, 0.15, running ? Mathf.Clamp(_speed / 5.5f, 0.6f, 1.4f) : 1);
    }

    private void AnimateSlime(float dt)
    {
        _squash = Mathf.MoveToward((float)_squash, 0, dt * 1.4f);
        if (_dead)
        {
            _model.Scale = _model.Scale.Lerp(new Vector3(1.25f, 0.1f, 1.25f), 1 - Mathf.Exp(-9 * dt));
            return;
        }

        var moving = _speed > 0.3f;
        var wave = Mathf.Sin((float)_time * (moving ? 11 : 3)) * (moving ? 0.16f : 0.05f) + (float)_squash;
        _model.Scale = new Vector3(1 - wave * 0.6f, 1 + wave, 1 - wave * 0.6f);
        _model.Position = Vector3.Up * (moving ? Mathf.Max(0, Mathf.Sin((float)_time * 11)) * 0.22f : 0);
    }

    private void PlayOnce(string animation, float speed)
    {
        if (_player is null || !_player.HasAnimation(animation)) return;
        _player.Stop(true);
        _player.Play(animation, 0.08, speed);
        _busy = _player.GetAnimation(animation).Length / speed;
    }

    private void Play(string animation, double blend, float speed = 1)
    {
        if (_player is null || !_player.HasAnimation(animation)) return;
        if (_player.CurrentAnimation != animation) _player.Play(animation, blend);
        _player.SpeedScale = speed;
    }
}

public enum NpcRole
{
    Quest,
    Storage,
    Mail,
    Auction,
}
