using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoWander;

/// <summary>화면에 띄운 땅: 걸어서 이어진 맵의 풍경 전부와, 내가 있는 맵의 빛 · 안개.</summary>
public partial class Landscape : Node3D
{
    private readonly DirectionalLight3D _sun = new()
    {
        RotationDegrees = new Vector3(-52, 62, 0), ShadowEnabled = true,
        DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits, DirectionalShadowMaxDistance = 75, ShadowBlur = 1.2f,
    };

    private readonly Godot.Environment _air = new()
    {
        BackgroundMode = Godot.Environment.BGMode.Color,
        AmbientLightSource = Godot.Environment.AmbientSource.Color,
        TonemapMode = Godot.Environment.ToneMapper.Aces, TonemapExposure = 1.05f,
        FogEnabled = true, FogSkyAffect = 0,
        GlowEnabled = true, GlowIntensity = 0.5f, GlowBloom = 0.04f, GlowHdrThreshold = 1f,
        SsaoEnabled = true, SsaoRadius = 1.2f, SsaoIntensity = 1.6f,
        AdjustmentEnabled = true, AdjustmentContrast = 1.06f, AdjustmentSaturation = 0.95f,
    };

    private Tween? _tween;

    public Landscape(WanderMap map)
    {
        Name = "Landscape";
        AddChild(_sun);
        AddChild(new WorldEnvironment { Environment = _air });
        foreach (var part in WanderMaps.PartsOf(map)) AddChild(new WorldScene(part));
        SetMood(map.Theme, instant: true);
    }

    /// <summary>맵의 빛 · 안개로 (걸어서 넘어가면 3초에 걸쳐 천천히).</summary>
    public void SetMood(MapTheme theme, bool instant)
    {
        var (sun, sunEnergy, ambient, ambientEnergy, fog, fogDensity) = theme switch
        {
            MapTheme.Cave => (new Color(0.55f, 0.62f, 0.85f), 0.35f, new Color(0.42f, 0.44f, 0.56f), 0.75f, new Color(0.012f, 0.012f, 0.02f), 0.006f),
            MapTheme.Grove => (new Color(0.78f, 0.86f, 1f), 1.15f, new Color(0.5f, 0.6f, 0.7f), 0.95f, new Color(0.05f, 0.08f, 0.09f), 0.012f),
            _ => (new Color(1f, 0.92f, 0.78f), 1.05f, new Color(0.55f, 0.6f, 0.68f), 0.65f, new Color(0.3f, 0.37f, 0.33f), 0.004f),
        };
        _tween?.Kill();
        _tween = null;
        if (!instant) (_tween = CreateTween()).SetParallel();
        Set(_sun, "light_color", sun);
        Set(_sun, "light_energy", sunEnergy);
        Set(_air, "background_color", fog);
        Set(_air, "ambient_light_color", ambient);
        Set(_air, "ambient_light_energy", ambientEnergy);
        Set(_air, "fog_light_color", fog);
        Set(_air, "fog_density", fogDensity);

        void Set(GodotObject target, string property, Variant value)
        {
            if (_tween is null) target.Set(property, value);
            else _tween.TweenProperty(target, property, value, 3);
        }
    }
}

/// <summary>
/// 맵 하나의 풍경 (자기 자리는 대륙 안의 위치 — 안쪽은 모두 맵 좌표): 바닥 · 길 · 장애물 · 장식. 게임 데이터(<see cref="WanderMap"/>)로 코드에서 만든다 — 서버 좌표 (x, z) 가 그대로 Godot 의 (x, 0, z).
/// 장식 위치는 맵 번호로 정한 난수라 언제나 같다. 같은 모델은 <c>MultiMesh</c> 로 묶어 그린다.
/// 걸을 수 있는 곳에는 막혀 보이는 것(큰 나무 · 바위)을 두지 않는다 — 서버의 막힌 칸은 <see cref="WanderMap.Obstacles"/> 뿐이다.
/// </summary>
public partial class WorldScene : Node3D
{
    private const float ChunkSize = 48;

    private readonly Dictionary<string, Mesh> _meshes = new();
    private readonly Dictionary<(string Model, int Chunk, bool Shadow), List<Transform3D>> _instances = new();
    private readonly WanderMap _map;
    private readonly Random _random;

    // 걸어서 이어진 이웃 (이 샘플의 대륙은 동서로만 잇는다)
    private readonly bool _east;
    private readonly bool _west;
    private readonly MapTheme _neighbor;

    public WorldScene(WanderMap map)
    {
        _map = map;
        _random = new Random(map.Id * 7919);
        Name = "World" + map.Id;
        Position = new Vector3(map.OriginX, 0, map.OriginZ);
        foreach (var other in WanderMaps.PartsOf(map))
        {
            if (other == map) continue;
            if (other.OriginX == map.OriginX + map.Width) (_east, _neighbor) = (true, other.Theme);
            else if (other.OriginX + other.Width == map.OriginX) (_west, _neighbor) = (true, other.Theme);
        }

        switch (map.Theme)
        {
            case MapTheme.Cave:
                BuildCave();
                break;
            default:
                BuildOutdoor(map.Theme == MapTheme.Grove);
                break;
        }

        foreach (var exit in map.Exits) AddChild(Portal(exit));
        Flush();
    }

    // ── 바깥 (초원 · 숲) ─────────────────────────────────────────────

    private void BuildOutdoor(bool grove)
    {
        Vector4[] roads = grove
            ? [new(0, 96, 40, 97), new(40, 97, 96, 96), new(14, 94, 13, 78), new(13, 78, 11, 62), new(96, 96, 140, 92)]
            : [new(96, 96, 140, 94), new(140, 94, 192, 96), new(96, 96, 96, 101), new(92, 91, 96, 96), new(96, 96, 102, 96)];
        Ground(grove, roads);

        string[] trees = grove
            ? ["tree_pineRoundA", "tree_pineRoundC", "tree_pineTallA_detailed", "tree_pineTallC_detailed", "tree_pineDefaultB", "tree_cone_dark"]
            : ["tree_default", "tree_oak", "tree_detailed", "tree_fat"];

        // 장애물: 나무 덤불과 바위로 꽉 채운다 (칸 가장자리에서 조금 안쪽)
        foreach (var o in _map.Obstacles)
        {
            for (var x = o.X + 1.2f; x < o.X + o.Width - 0.6f; x += 2.6f)
            {
                for (var z = o.Z + 1.2f; z < o.Z + o.Height - 0.6f; z += 2.6f)
                {
                    var edge = x < o.X + 2 || z < o.Z + 2 || x > o.X + o.Width - 2.5f || z > o.Z + o.Height - 2.5f;
                    if (edge && Chance(0.45f)) Place(Pick("nature/rock_largeA", "nature/rock_largeC", "nature/rock_largeE", "nature/rock_tallB"), x, z, Range(2f, 2.6f), shadow: true);
                    else Place("nature/" + Pick(trees), x + Range(-0.4f, 0.4f), z + Range(-0.4f, 0.4f), Range(3.4f, 4.6f), shadow: true);
                    if (Chance(0.6f)) Place("nature/plant_bushDetailed", x + Range(-1, 1), z + Range(-1, 1), Range(2.2f, 3f), shadow: true);
                }
            }
        }

        // 맵 둘레의 숲. 카메라 쪽(+x · +z)은 바로 앞을 가리지 않게 나무를 조금 물리고 덤불 · 바위로 경계를 보인다
        Border(trees, grove);

        // 걸어 다닐 수 있는 장식 (풀 · 꽃 · 버섯 · 낮은 돌)
        var area = _map.Width * _map.Height;
        Scatter((int)(area * (grove ? 0.1f : 0.13f)), roads, 1.7f, () => (Pick("nature/grass", "nature/grass_large", "nature/grass_leafs", "nature/grass_large"), Range(1.6f, 2.8f)));
        Scatter((int)(area * (grove ? 0.004f : 0.018f)), roads, 1.5f, () => (Pick("nature/flower_yellowA", "nature/flower_redA", "nature/flower_purpleA"), Range(1.6f, 2.3f)));
        Scatter((int)(area * (grove ? 0.012f : 0.004f)), roads, 2f, () => (Pick("nature/plant_bush", "nature/plant_bushLarge"), Range(1.8f, 2.8f)));
        Scatter((int)(area * (grove ? 0.006f : 0.001f)), roads, 2f, () => (Pick("nature/mushroom_redGroup", "nature/mushroom_tanGroup"), Range(1.5f, 2.3f)));
        Scatter((int)(area * 0.004f), roads, 2f, () => (Pick("nature/rock_smallA", "nature/rock_smallC", "nature/rock_smallFlatA"), Range(1.2f, 2.2f)));
        if (grove) Scatter(60, roads, 3f, () => (Pick("nature/stump_old", "nature/log"), Range(1.8f, 2.4f)));

        if (grove)
        {
            // 동굴 입구 — 출구 네모 바로 북쪽의 바위산
            var cave = _map.Exits.First(e => e.TargetMapId == 3).Area;
            Place("nature/cliff_cave_rock", cave.CenterX, cave.Z - 2.6f, 5.5f, shadow: true, angle: 0);
            foreach (var (dx, dz, s) in new[] { (-6.5f, -1.5f, 5f), (6.5f, -1.5f, 5.5f), (-5f, -4.5f, 6.5f), (5f, -4.5f, 6f), (0f, -5.5f, 8f) })
            {
                Place(dz < -4 ? "nature/rock_tallB" : "nature/rock_largeC", cave.CenterX + dx, cave.Z + dz, s, shadow: true);
            }

            AddTorch(new Vector3(cave.X - 0.5f, 0, cave.Z + 0.5f), 9);
            AddTorch(new Vector3(cave.X + cave.Width + 0.5f, 0, cave.Z + 0.5f), 9);
        }
        else
        {
            // 시작점 마을 느낌: 모닥불 · 돌바닥
            Place("nature/path_stoneCircle", 96, 96, 4.5f, shadow: false, y: 0.1f);
            AddCampfire(new Vector3(98.5f, 0, 91));
        }

        // 이웃으로 이어지는 길목: 양쪽에 이정표와 횃불
        if (_east || _west)
        {
            var x = _east ? _map.Width - 6 : 6;
            Place("nature/sign", x, 92.5f, 5f, shadow: true, angle: Mathf.Pi / 4);
            AddTorch(new Vector3(x, 0, 91.5f), 9);
            AddTorch(new Vector3(x, 0, 100.5f), 9);
        }
    }

    private void Border(string[] trees, bool grove)
    {
        var (w, h) = (_map.Width, _map.Height);
        const float depth = 26;
        for (var x = -depth; x < w + depth; x += 3.1f)
        {
            for (var z = -depth; z < h + depth; z += 3.1f)
            {
                var (px, pz) = (x + Range(-1.1f, 1.1f), z + Range(-1.1f, 1.1f));
                if (px > -1.2f && pz > -1.2f && px < w + 1.2f && pz < h + 1.2f) continue;
                if ((_east && px > w) || (_west && px < 0)) continue; // 이웃 맵의 땅
                var near = Mathf.Max(px - w, pz - h); // 카메라 쪽으로 나간 거리
                if (near > 0 && near < 6)
                {
                    if (Chance(0.5f)) Place(Pick("nature/plant_bushDetailed", "nature/rock_largeA", "nature/plant_bushLarge"), px, pz, Range(2, 3), shadow: true);
                    continue;
                }

                if (Chance(0.1f)) Place(Pick("nature/rock_largeC", "nature/rock_tallB"), px, pz, Range(3, 4.5f), shadow: true);
                else Place("nature/" + Pick(trees), px, pz, Range(3.4f, grove ? 5.6f : 4.8f), shadow: true);
            }
        }
    }

    private void Scatter(int count, Vector4[] roads, float roadClear, Func<(string Model, float Scale)> pick)
    {
        for (var i = 0; i < count; i++)
        {
            var (x, z) = (Range(0.5f, _map.Width - 0.5f), Range(0.5f, _map.Height - 0.5f));
            if (_map.Obstacles.Any(o => o.Contains(x, z)) || roads.Any(r => DistanceToSegment(new Vector2(x, z), r) < roadClear)) continue;
            var (model, scale) = pick();
            Place(model, x, z, scale, shadow: false);
        }
    }

    private static float DistanceToSegment(Vector2 p, Vector4 s)
        => p.DistanceTo(Geometry2D.GetClosestPointToSegment(p, new Vector2(s.X, s.Y), new Vector2(s.Z, s.W)));

    private void Ground(bool grove, Vector4[] roads)
    {
        const float extra = 80;
        var shader = new Shader
        {
            Code = """
                shader_type spatial;
                render_mode diffuse_burley, specular_disabled;
                uniform vec3 low : source_color;
                uniform vec3 high : source_color;
                uniform vec3 dirt : source_color;
                uniform sampler2D noise : repeat_enable, filter_linear_mipmap;
                uniform vec4 roads[8];
                uniform int road_count = 0;
                uniform vec3 next_low : source_color;
                uniform vec3 next_high : source_color;
                uniform vec3 next_dirt : source_color;
                uniform vec2 shared_x = vec2(-1e6, 1e6); // 이웃과 맞닿은 서 · 동쪽 변
                varying vec2 world;
                void vertex() { world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xz; }
                void fragment() {
                    float broad = texture(noise, world / 70.0).r;
                    float fine = texture(noise, world / 9.0).r;
                    // 맞닿은 변에서는 두 맵의 색이 반반 — 양쪽에서 같은 색으로 만난다
                    float side = min(world.x - shared_x.x, shared_x.y - world.x);
                    float blend = 0.5 * (1.0 - smoothstep(0.0, 14.0, side));
                    vec3 c = mix(mix(low, next_low, blend), mix(high, next_high, blend), smoothstep(0.3, 0.7, broad * 0.65 + fine * 0.35));
                    vec3 soil = mix(dirt, next_dirt, blend);
                    float d = 1e6;
                    for (int i = 0; i < road_count; i++) {
                        vec2 a = roads[i].xy; vec2 b = roads[i].zw; vec2 ab = b - a;
                        float t = clamp(dot(world - a, ab) / max(dot(ab, ab), 0.001), 0.0, 1.0);
                        d = min(d, distance(world, a + ab * t));
                    }
                    float road = 1.0 - smoothstep(1.1, 2.6, d + (fine - 0.5) * 2.2);
                    float patch_ = smoothstep(0.66, 0.74, broad * 0.8 + fine * 0.2) * 0.45;
                    c = mix(c, soil * (0.8 + fine * 0.4), max(road, patch_));
                    ALBEDO = c;
                    ROUGHNESS = 1.0;
                }
                """,
        };
        var material = new ShaderMaterial { Shader = shader };
        void Palette(string prefix, bool dark)
        {
            material.SetShaderParameter(prefix + "low", dark ? new Color("33482f") : new Color("4b5c36"));
            material.SetShaderParameter(prefix + "high", dark ? new Color("4c6038") : new Color("6e7d4a"));
            material.SetShaderParameter(prefix + "dirt", dark ? new Color("5c4c3a") : new Color("7f6a50"));
        }

        Palette("", grove);
        Palette("next_", _neighbor == MapTheme.Grove);
        material.SetShaderParameter("shared_x", new Vector2(_west ? _map.OriginX : -1e6f, _east ? _map.OriginX + _map.Width : 1e6f));
        material.SetShaderParameter("noise", new NoiseTexture2D
        {
            Width = 256, Height = 256, Seamless = true, GenerateMipmaps = true,
            Noise = new FastNoiseLite { Seed = 1, Frequency = 0.02f, FractalOctaves = 4 },
        });
        var padded = roads.Select(r => r + new Vector4(_map.OriginX, _map.OriginZ, _map.OriginX, _map.OriginZ)).Concat(Enumerable.Repeat(Vector4.Zero, 8)).Take(8).ToArray();
        material.SetShaderParameter("roads", padded);
        material.SetShaderParameter("road_count", roads.Length);
        var (left, right) = (_west ? 0 : -extra, _map.Width + (_east ? 0 : extra)); // 이웃과 맞닿은 변에서 끊는다
        AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(right - left, _map.Height + extra * 2) },
            MaterialOverride = material,
            Position = new Vector3((left + right) / 2, 0, _map.Height / 2),
        });
    }

    // ── 동굴 ─────────────────────────────────────────────────────────

    private void BuildCave()
    {
        for (var x = 2f; x < _map.Width; x += 4)
        {
            for (var z = 2f; z < _map.Height; z += 4)
            {
                Place("dungeon/floor_tile_large", x, z, 1, shadow: false, angle: _random.Next(4) * Mathf.Pi / 2, y: -0.05f);
            }
        }

        var exit = _map.Exits[0].Area;
        for (var x = 2f; x < _map.Width; x += 4)
        {
            Place(Chance(0.2f) ? "dungeon/wall_cracked" : Chance(0.1f) ? "dungeon/wall_broken" : "dungeon/wall", x, -0.5f, 1, shadow: true, angle: 0);
            if (!exit.Contains(x, exit.Z + 1)) Place("dungeon/barrier", x, _map.Height + 0.3f, 1, shadow: true, angle: Mathf.Pi); // 카메라 쪽은 낮은 난간
        }

        for (var z = 2f; z < _map.Height; z += 4)
        {
            Place(Chance(0.2f) ? "dungeon/wall_cracked" : "dungeon/wall", -0.5f, z, 1, shadow: true, angle: Mathf.Pi / 2);
            Place("dungeon/barrier", _map.Width + 0.3f, z, 1, shadow: true, angle: -Mathf.Pi / 2);
        }

        foreach (var o in _map.Obstacles)
        {
            Place("dungeon/pillar", o.X + 1, o.CenterZ, 1, shadow: true, angle: 0);
            Place("dungeon/pillar", o.X + o.Width - 1, o.CenterZ, 1, shadow: true, angle: 0);
            Place("dungeon/rubble_large", o.CenterX, o.CenterZ, 1.05f, shadow: true, angle: 0);
            Place("dungeon/rubble_half", o.CenterX - 5.6f, o.CenterZ, 0.75f, shadow: true, angle: 0);
            AddTorch(new Vector3(o.X + 1, 3.6f, o.CenterZ + 0.95f), 13, mounted: true);
            AddTorch(new Vector3(o.X + o.Width - 1, 3.6f, o.CenterZ + 0.95f), 13, mounted: true);
        }

        for (var x = 12f; x < _map.Width; x += 24)
        {
            AddTorch(new Vector3(x, 2.4f, 0.1f), 15, mounted: true);
            Place(Pick("dungeon/banner_red", "dungeon/banner_blue"), x + 8, -0.35f, 1, shadow: false, angle: 0);
        }

        for (var z = 16f; z < _map.Height; z += 26) AddTorch(new Vector3(0.1f, 2.4f, z), 15, mounted: true, angle: Mathf.Pi / 2);
        foreach (var x in new[] { exit.X - 1, exit.X + exit.Width + 1 }) AddTorch(new Vector3(x, 0, exit.Z + 2), 12);

        // 벽에 붙인 잡동사니
        foreach (var (model, x, z) in new[]
                 {
                     ("dungeon/barrel_large", 1.2f, 20f), ("dungeon/barrel_large", 1.1f, 22.2f), ("dungeon/box_large", 1.2f, 30f), ("dungeon/crates_stacked", 1.4f, 50f),
                     ("dungeon/chest_gold", 48f, 1.2f), ("dungeon/chest", 44.5f, 1.2f), ("dungeon/keg", 70f, 1.3f), ("dungeon/box_large", 73f, 1f), ("dungeon/barrel_large", 24f, 1.2f), ("dungeon/table_medium", 30f, 1.4f),
                 })
        {
            Place(model, x, z, 1, shadow: true, angle: x < 2 ? Mathf.Pi / 2 : 0);
        }

        Place("dungeon/candle_triple", 30, 1.4f, 1, shadow: false, y: 1);
    }

    // ── 빛 ──────────────────────────────────────────────────────────

    private void AddTorch(Vector3 at, float range, bool mounted = false, float angle = 0)
    {
        var torch = Load(mounted ? "dungeon/torch_mounted" : "dungeon/torch_lit").Instantiate<Node3D>();
        torch.Position = mounted ? at : at + Vector3.Up * 1.35f;
        torch.Rotation = new Vector3(0, angle, 0);
        AddChild(torch);
        if (!mounted)
        {
            AddChild(new MeshInstance3D { Mesh = new CylinderMesh { TopRadius = 0.07f, BottomRadius = 0.1f, Height = 1.5f }, MaterialOverride = Paint(new Color("4a3524")), Position = at + Vector3.Up * 0.75f });
        }

        var flame = torch.Position + (mounted ? new Vector3(0, 0.75f, 0.35f).Rotated(Vector3.Up, angle) : Vector3.Up * 0.75f);
        AddFlame(flame, 0.5f);
        AddChild(new OmniLight3D { Position = flame + Vector3.Up * 0.4f, LightColor = new Color(1f, 0.62f, 0.28f), LightEnergy = 2.6f, OmniRange = range, OmniAttenuation = 1.1f });
    }

    private void AddCampfire(Vector3 at)
    {
        Place("nature/campfire_stones", at.X, at.Z, 3.2f, shadow: false);
        Place("nature/log", at.X, at.Z, 1.6f, shadow: false, angle: 0.4f);
        Place("nature/log", at.X, at.Z, 1.6f, shadow: false, angle: 1.9f);
        AddFlame(at + Vector3.Up * 0.35f, 1.1f);
        AddChild(new OmniLight3D { Position = at + Vector3.Up * 1.6f, LightColor = new Color(1f, 0.6f, 0.25f), LightEnergy = 2.4f, OmniRange = 11 });
    }

    private void AddFlame(Vector3 at, float size)
    {
        var fade = new Gradient();
        fade.SetColor(0, new Color(1f, 0.85f, 0.35f));
        fade.SetColor(1, new Color(0.9f, 0.15f, 0.02f, 0));
        AddChild(new CpuParticles3D
        {
            Position = at, Amount = 14, Lifetime = 0.6f, Mesh = Fx.Spark(0.28f * size), Direction = Vector3.Up, Spread = 14, Gravity = Vector3.Up * 1.5f,
            InitialVelocityMin = 0.7f * size, InitialVelocityMax = 1.5f * size, EmissionShape = CpuParticles3D.EmissionShapeEnum.Sphere, EmissionSphereRadius = 0.14f * size,
            ScaleAmountMin = 0.5f, ScaleAmountMax = 1.1f, ColorRamp = fade,
        });
    }

    /// <summary>출구: 바닥의 빛나는 띠와 떠오르는 빛가루.</summary>
    private static Node3D Portal(MapExit exit)
    {
        var a = exit.Area;
        var root = new Node3D { Position = new Vector3(a.CenterX, 0, a.CenterZ), Name = "Exit" + exit.TargetMapId };
        var shader = new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled;
                uniform vec3 tint : source_color;
                void fragment() {
                    vec2 e = min(UV, 1.0 - UV) * 2.0;
                    float edge = smoothstep(0.0, 0.55, e.x) * smoothstep(0.0, 0.55, e.y);
                    float wave = 0.65 + 0.35 * sin(TIME * 2.2 + UV.x * 7.0 + UV.y * 5.0);
                    ALBEDO = tint * edge * wave * 0.75;
                }
                """,
        };
        var material = new ShaderMaterial { Shader = shader };
        var tint = exit.TargetMapId == 3 ? new Color(0.75f, 0.35f, 1f) : new Color(0.3f, 0.75f, 1f);
        material.SetShaderParameter("tint", tint);
        root.AddChild(new MeshInstance3D { Mesh = new PlaneMesh { Size = new Vector2(a.Width, a.Height) }, MaterialOverride = material, Position = Vector3.Up * 0.06f });
        var fade = new Gradient();
        fade.SetColor(0, tint);
        fade.SetColor(1, new Color(tint, 0));
        root.AddChild(new CpuParticles3D
        {
            Amount = 40, Lifetime = 2.2f, Preprocess = 2, Mesh = Fx.Spark(0.12f), EmissionShape = CpuParticles3D.EmissionShapeEnum.Box, EmissionBoxExtents = new Vector3(a.Width / 2, 0.1f, a.Height / 2),
            Direction = Vector3.Up, Spread = 5, Gravity = Vector3.Zero, InitialVelocityMin = 0.6f, InitialVelocityMax = 1.6f, ColorRamp = fade,
        });
        root.AddChild(new OmniLight3D { Position = Vector3.Up * 1.5f, LightColor = tint, LightEnergy = 1.6f, OmniRange = 9 });
        return root;
    }

    // ── 모델 · 묶어 그리기 ──────────────────────────────────────────

    private static PackedScene Load(string model) => GD.Load<PackedScene>($"res://assets/{model}.glb");

    private static StandardMaterial3D Paint(Color color) => new() { AlbedoColor = color, Roughness = 0.95f };

    private float Range(float min, float max) => min + (float)_random.NextDouble() * (max - min);

    private bool Chance(float p) => _random.NextDouble() < p;

    private T Pick<T>(params T[] items) => items[_random.Next(items.Length)];

    private void Place(string model, float x, float z, float scale, bool shadow, float? angle = null, float y = 0)
    {
        var chunk = ((int)(x + 100) / (int)ChunkSize) * 100 + (int)(z + 100) / (int)ChunkSize;
        if (!_instances.TryGetValue((model, chunk, shadow), out var list)) _instances[(model, chunk, shadow)] = list = [];
        var basis = new Basis(Vector3.Up, angle ?? Range(0, Mathf.Tau)).Scaled(Vector3.One * scale);
        list.Add(new Transform3D(basis, new Vector3(x, y, z)));
    }

    /// <summary>모아 둔 자리를 모델 · 구역마다 MultiMesh 하나로 (구역을 나눠야 화면 밖 것을 건너뛴다).</summary>
    private void Flush()
    {
        foreach (var ((model, _, shadow), transforms) in _instances)
        {
            var (mesh, local) = MeshOf(model);
            var multi = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = transforms.Count };
            for (var i = 0; i < transforms.Count; i++) multi.SetInstanceTransform(i, transforms[i] * local);
            AddChild(new MultiMeshInstance3D { Multimesh = multi, CastShadow = shadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off });
        }

        _instances.Clear();
    }

    private readonly Dictionary<string, Transform3D> _locals = new();

    private (Mesh Mesh, Transform3D Local) MeshOf(string model)
    {
        if (!_meshes.TryGetValue(model, out var mesh))
        {
            var scene = Load(model).Instantiate<Node3D>();
            var node = scene as MeshInstance3D ?? scene.FindChildren("*", nameof(MeshInstance3D), owned: false).Cast<MeshInstance3D>().First();
            var local = node.Transform;
            for (var p = node.GetParent() as Node3D; p is not null; p = p.GetParent() as Node3D) local = p.Transform * local;
            mesh = model.StartsWith("nature/", StringComparison.Ordinal) ? Recolor(node.Mesh) : node.Mesh;
            _meshes[model] = mesh;
            _locals[model] = local;
            scene.Free();
        }

        return (mesh, _locals[model]);
    }

    /// <summary>Kenney 모델의 밝은 청록 팔레트를 맵 분위기에 맞게 바꾼다 (재질 이름으로).</summary>
    private Mesh Recolor(Mesh source)
    {
        var grove = _map.Theme == MapTheme.Grove;
        var mesh = (Mesh)source.Duplicate();
        for (var i = 0; i < mesh.GetSurfaceCount(); i++)
        {
            var color = mesh.SurfaceGetMaterial(i)?.ResourceName switch
            {
                "grass" => grove ? new Color("55703f") : new Color("7f9150"),
                "leafsGreen" => new Color("66803f"),
                "leafsDark" => new Color("4d6a40"),
                "woodBark" or "wood" => new Color("6b4a32"),
                "woodBarkDark" or "woodDark" => new Color("4a3427"),
                "woodInner" => new Color("b8925f"),
                "dirt" => grove ? new Color("4c4a48") : new Color("85807a"),   // 바위의 몸통
                "stone" => new Color("8f9290"),
                "stoneDark" => new Color("6d706e"),
                "colorRed" => new Color("b8423c"),
                "colorPurple" => new Color("8b6fc4"),
                "colorYellow" => new Color("e0b040"),
                "colorTan" => new Color("c79a62"),
                _ => new Color("d8d0c0"),
            };
            mesh.SurfaceSetMaterial(i, Paint(color));
        }

        return mesh;
    }
}
