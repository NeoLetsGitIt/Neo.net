using Godot;

namespace NeoWander;

/// <summary>빛가루 · 불꽃에 함께 쓰는 재료.</summary>
public static class Fx
{
    private static StandardMaterial3D? s_spark;

    /// <summary>카메라를 보는 작은 빛점 (입자 색을 그대로 쓴다).</summary>
    public static QuadMesh Spark(float size)
    {
        if (s_spark is null)
        {
            var fade = new Gradient();
            fade.SetColor(0, Colors.White);
            fade.SetColor(1, new Color(1, 1, 1, 0));
            s_spark = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                BlendMode = BaseMaterial3D.BlendModeEnum.Add,
                BillboardMode = BaseMaterial3D.BillboardModeEnum.Particles,
                BillboardKeepScale = true,
                VertexColorUseAsAlbedo = true,
                AlbedoTexture = new GradientTexture2D { Gradient = fade, Width = 64, Height = 64, Fill = GradientTexture2D.FillEnum.Radial, FillFrom = new Vector2(0.5f, 0.5f), FillTo = new Vector2(1f, 0.5f) },
            };
        }

        return new QuadMesh { Size = Vector2.One * size, Material = s_spark };
    }

    /// <summary>한 번 튀고 사라지는 빛가루.</summary>
    public static void Burst(Node parent, Vector3 at, Color color, int amount = 14, float speed = 4, float size = 0.22f)
    {
        var fade = new Gradient();
        fade.SetColor(0, color);
        fade.SetColor(1, new Color(color, 0));
        var burst = new CpuParticles3D
        {
            Position = at, Amount = amount, Lifetime = 0.45f, OneShot = true, Explosiveness = 0.95f, Mesh = Spark(size), Direction = Vector3.Up, Spread = 80,
            Gravity = Vector3.Down * 9, InitialVelocityMin = speed * 0.4f, InitialVelocityMax = speed, ColorRamp = fade, Emitting = true,
        };
        parent.AddChild(burst);
        burst.Finished += burst.QueueFree;
    }

    /// <summary>바닥에서 퍼지며 사라지는 고리 (이동 지점 · 강타 · 레벨 업).</summary>
    public static void Ring(Node parent, Vector3 at, Color color, float from, float to, float seconds)
    {
        var material = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, Transparency = BaseMaterial3D.TransparencyEnum.Alpha, BlendMode = BaseMaterial3D.BlendModeEnum.Add, AlbedoColor = color,
        };
        var ring = new MeshInstance3D
        {
            Mesh = new TorusMesh { InnerRadius = 0.86f, OuterRadius = 1f, Rings = 40, RingSegments = 4 }, MaterialOverride = material, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = at + Vector3.Up * 0.08f, Scale = new Vector3(from, 0.15f, from),
        };
        parent.AddChild(ring);
        var tween = ring.CreateTween().SetParallel();
        tween.TweenProperty(ring, "scale", new Vector3(to, 0.15f, to), seconds).SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Quad);
        tween.TweenProperty(material, "albedo_color", new Color(color, 0), seconds);
        tween.Chain().TweenCallback(Callable.From(ring.QueueFree));
    }

    /// <summary>발밑의 고리 (타깃 · 마우스가 가리키는 것).</summary>
    public static MeshInstance3D Marker(Color color) => new()
    {
        Mesh = new TorusMesh { InnerRadius = 0.88f, OuterRadius = 1f, Rings = 40, RingSegments = 4 }, Scale = new Vector3(0.9f, 0.15f, 0.9f), Visible = false,
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = color, EmissionEnabled = true, Emission = color },
    };
}
