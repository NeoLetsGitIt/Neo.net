using Godot;

namespace NeoWander;

/// <summary>쿼터뷰 카메라: 정해진 각도에서 대상을 따라가고, 휠로 거리만 바꾼다.</summary>
public partial class CameraRig : Camera3D
{
    private static readonly Vector3 s_direction = new Vector3(1, 1.68f, 1).Normalized();

    private Vector3 _focus;
    private float _distance = 21;
    private float _shake;

    /// <summary>원하는 거리 (m).</summary>
    public float Distance { get; set; } = 21;

    public CameraRig()
    {
        Fov = 35;
        Near = 1;
        Far = 140;
    }

    public void Snap(Vector3 focus)
    {
        _focus = focus;
        _distance = Distance;
        Apply();
    }

    public void Follow(Vector3 focus, float dt)
    {
        _focus = _focus.Lerp(focus, 1 - Mathf.Exp(-12 * dt));
        _distance = Mathf.Lerp(_distance, Distance, 1 - Mathf.Exp(-10 * dt));
        _shake = Mathf.MoveToward(_shake, 0, dt * 1.2f);
        Apply();
    }

    public void Zoom(int notches) => Distance = Mathf.Clamp(Distance * Mathf.Pow(1.1f, notches), 14, 34);

    public void Shake(float strength) => _shake = Mathf.Max(_shake, strength);

    /// <summary>화면 위 한 점이 가리키는 바닥 (y = 0).</summary>
    public Vector3? GroundAt(Vector2 screen)
    {
        var (from, dir) = (ProjectRayOrigin(screen), ProjectRayNormal(screen));
        return dir.Y > -0.01f ? null : from - dir * (from.Y / dir.Y);
    }

    private void Apply()
    {
        var at = _focus + Vector3.Up;
        var jitter = _shake <= 0 ? Vector3.Zero : new Vector3(GD.Randf() - 0.5f, GD.Randf() - 0.5f, GD.Randf() - 0.5f) * _shake;
        LookAtFromPosition(at + s_direction * _distance + jitter, at + jitter);
    }
}
