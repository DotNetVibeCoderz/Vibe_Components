using System.Numerics;
using ThreeNet;

namespace OilGas.XrViewer;

/// <summary>
/// Orbit camera for the standalone ThreeNet window (the Avalonia <c>OrbitController</c> needs an Avalonia view).
/// Drives either the desktop camera node or the <see cref="StereoRig"/> head node.
/// </summary>
internal sealed class OrbitRig
{
    public Vector3 Target;
    public float Distance, Yaw = 0.8f, Pitch = 0.55f, MinDistance, MaxDistance;
    public bool AutoRotate = true;
    public float AutoRotateSpeed = 0.12f;
    private Vector3 _homeTarget;
    private float _homeDistance;
    private bool _rotating, _panning;
    private Vector2 _last;

    public void Frame(BoundingBox bounds, float distanceFactor = 1.25f)
    {
        Target = _homeTarget = (bounds.Min + bounds.Max) / 2;
        float extent = MathF.Max(1, Vector3.Distance(bounds.Min, bounds.Max));
        Distance = _homeDistance = extent * distanceFactor;
        MinDistance = extent * 0.05f;
        MaxDistance = extent * 10f;
    }

    public void Reset()
    {
        Target = _homeTarget; Distance = _homeDistance; Yaw = 0.8f; Pitch = 0.55f;
    }

    public Vector3 Eye => Target + Distance * new Vector3(MathF.Cos(Pitch) * MathF.Sin(Yaw), MathF.Sin(Pitch), MathF.Cos(Pitch) * MathF.Cos(Yaw));

    public void Step(float dt)
    {
        if (AutoRotate && !_rotating) Yaw += AutoRotateSpeed * dt;
    }

    public void Apply(Node node)
    {
        node.Position = Eye;
        node.LookAt(Target, Vector3.UnitY);
    }

    /// <summary>Feed a window input event; returns true when the orbit changed.</summary>
    public bool Handle(InputEvent e)
    {
        switch (e.Kind)
        {
            case InputEventKind.MouseDown:
                if (e.Button == MouseButton.Left) _rotating = true; else _panning = true;
                return false;
            case InputEventKind.MouseUp:
                _rotating = _panning = false;
                return false;
            case InputEventKind.TouchBegin:
                _rotating = true; _last = e.Position;
                return false;
            case InputEventKind.TouchEnd:
                _rotating = false;
                return false;
            case InputEventKind.MouseMove or InputEventKind.TouchMove:
                {
                    var d = e.Position - _last;
                    _last = e.Position;
                    if (_rotating)
                    {
                        Yaw -= d.X * 0.006f;
                        Pitch = Math.Clamp(Pitch + d.Y * 0.006f, -1.45f, 1.45f);
                        return true;
                    }
                    if (_panning)
                    {
                        var fwd = Vector3.Normalize(Target - Eye);
                        var right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
                        var up = Vector3.Cross(right, fwd);
                        float k = Distance * 0.0015f;
                        Target += (-d.X * right + d.Y * up) * k;
                        return true;
                    }
                    return false;
                }
            case InputEventKind.MouseWheel:
                Distance = Math.Clamp(Distance * MathF.Pow(0.9f, e.Delta.Y), MinDistance, MaxDistance);
                return true;
        }
        return false;
    }

    /// <summary>Project a world point to window pixels for a symmetric perspective camera (null when behind the eye).</summary>
    public Vector2? Project(Vector3 world, float fovY, float width, float height, float near, float far)
    {
        var view = Matrix4x4.CreateLookAt(Eye, Target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(fovY, width / MathF.Max(1, height), near, far);
        var clip = Vector4.Transform(new Vector4(world, 1), view * proj);
        if (clip.W <= 1e-4f) return null;
        var ndc = new Vector2(clip.X / clip.W, clip.Y / clip.W);
        if (MathF.Abs(ndc.X) > 1.1f || MathF.Abs(ndc.Y) > 1.1f) return null;
        return new Vector2((ndc.X + 1) / 2 * width, (1 - ndc.Y) / 2 * height);
    }
}
