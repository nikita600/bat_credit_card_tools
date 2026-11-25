using System.Numerics;
using System.Runtime.InteropServices;

namespace BatTools.Rendering;

/// <summary>
/// What the GL shaders need of a camera: the matrix to clip space, the rotation into the shading frame (x right, y down, z away from
/// the viewer, as <see cref="ModelRasterizer"/> shades), and what decides which side of a face the viewer sees: for an orthographic
/// view one direction (<see cref="ViewDirection"/>), for a perspective view the direction from the <see cref="Eye"/> to the point.
/// </summary>
/// <param name="Clip">Model point to clip space, 16 floats, column major.</param>
/// <param name="Rotation">Model direction to the shading frame, 9 floats, column major.</param>
/// <param name="ViewDirection">Where the viewer looks, in model space (orthographic views).</param>
/// <param name="Eye">The viewer's position in model space (perspective views).</param>
/// <param name="Perspective">True when face sides are decided from <paramref name="Eye"/>, false from <paramref name="ViewDirection"/>.</param>
/// <param name="EdgeDepthBias">Push of the outlines towards the viewer in clip z, so they show over the faces they outline (orthographic).</param>
public readonly record struct CameraMatrices(
    float[] Clip, float[] Rotation, Vector3 ViewDirection, Vector3 Eye, bool Perspective, float EdgeDepthBias)
{
    /// <summary>
    /// Camera relative views (<see cref="FlyCamera.ToMatrices(float, float, bool)"/> with <c>cameraRelative</c>): the matrices expect points
    /// minus this world position and <c>Eye</c> is the origin. Zero for ordinary views, whose matrices take world points.
    /// </summary>
    public Vector3 Origin { get; init; }

    /// <summary>Projects a label only when both its target and anchor are in the camera frustum.</summary>
    public bool TryProjectLabel(Vector3 target, Vector3 anchor, out Vector3 projected)
    {
        var matrix = MemoryMarshal.Read<Matrix4x4>(MemoryMarshal.AsBytes(Clip.AsSpan()));
        var targetClip = Vector4.Transform(new Vector4(target - Origin, 1), matrix);
        var anchorClip = Vector4.Transform(new Vector4(anchor - Origin, 1), matrix);
        projected = default;
        if (!InsideFrustum(targetClip) || !InsideFrustum(anchorClip))
            return false;

        projected = new Vector3(anchorClip.X, anchorClip.Y, anchorClip.Z) / anchorClip.W;
        return true;
    }

    private static bool InsideFrustum(Vector4 point) =>
        point.W > 0 && MathF.Abs(point.X) <= point.W && MathF.Abs(point.Y) <= point.W && MathF.Abs(point.Z) <= point.W;
}

/// <summary>
/// A free perspective camera for flying through a scene: a position and a view direction (yaw and pitch), moved along the view
/// axes. The model's own axes are used as the world: y is up (the files are y down on the PS1 screen, but the viewers show the
/// model with y up, see <see cref="ModelCamera"/>), a viewer at yaw 0 looks along -z, positive yaw turns towards +x.
/// </summary>
/// <remarks>
/// Speeds scale with the size of the scene (set by <see cref="UpdateScene"/>), so a model of a hundred units and a map piece of thirty
/// thousand fly alike. The near and far planes follow the distance to the scene.
/// </remarks>
public sealed class FlyCamera
{
    public const float FovDegrees = 60;
    public const float MaxPitch = 89;

    public Vector3 Position { get; set; }

    /// <summary>Degrees; 0 looks along -z, 90 along +x.</summary>
    public float Yaw { get; private set; }

    /// <summary>Degrees, -89 .. 89; positive looks up.</summary>
    public float Pitch { get; private set; }

    public Vector3 SceneCentre { get; private set; }

    public float SceneRadius { get; private set; } = 1;

    /// <summary>Flying speed in model units per second at normal pace (default: half the scene radius per second).</summary>
    public float Speed => FixedSpeed ?? SceneRadius * 0.5f;

    /// <summary>Overrides <see cref="Speed"/> for scenes whose radius says little about a useful pace (a whole city).</summary>
    public float? FixedSpeed { get; set; }

    /// <summary>Overrides the near clip distance (default: 1/30000 of the far distance).</summary>
    public float? FixedNear { get; set; }

    /// <summary>Overrides the far clip distance (default: from the distance to the scene centre and its radius).</summary>
    public float? FixedFar { get; set; }

    public Vector3 Forward
    {
        get
        {
            float yaw = Yaw * MathF.PI / 180, pitch = Pitch * MathF.PI / 180;
            return new Vector3(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        }
    }

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitY));

    public Vector3 Up => Vector3.Cross(Right, Forward);

    /// <summary>Tells the camera how big the scene is and where it is (for the speed and the clip planes).</summary>
    public void UpdateScene(Vector3 centre, float radius)
    {
        SceneCentre = centre;
        SceneRadius = MathF.Max(1, radius);
    }

    /// <summary>Puts the camera in front of the frame box looking along <paramref name="forward"/>, far enough to see all of it.</summary>
    public void Frame(Vector3 fitMin, Vector3 fitMax, float depthRadius, Vector3 forward)
    {
        var centre = (fitMin + fitMax) / 2;
        var radius = MathF.Max(1, (fitMax - fitMin).Length() / 2);
        UpdateScene(centre, depthRadius);
        SetDirection(forward);
        // The frame's bounding sphere just fits the narrower half of the field of view.
        var distance = radius / MathF.Sin(FovDegrees / 2 * MathF.PI / 180) * 1.1f;
        Position = centre - Forward * distance;
    }

    public void SetDirection(Vector3 forward)
    {
        if (forward.LengthSquared() < 1e-12f)
            return;
        forward = Vector3.Normalize(forward);
        Pitch = Math.Clamp(MathF.Asin(Math.Clamp(forward.Y, -1f, 1f)) * 180 / MathF.PI, -MaxPitch, MaxPitch);
        Yaw = MathF.Atan2(forward.X, -forward.Z) * 180 / MathF.PI;
    }

    /// <summary>Turns the view by the given degrees (yaw to the right, pitch up); the pitch stops short of straight up and down.</summary>
    public void Look(float yawDegrees, float pitchDegrees)
    {
        var yaw = Yaw + yawDegrees;
        Yaw = yaw - MathF.Floor((yaw + 180) / 360) * 360;
        Pitch = Math.Clamp(Pitch + pitchDegrees, -MaxPitch, MaxPitch);
    }

    /// <summary>
    /// Moves by <paramref name="distance"/> model units along the view direction, to the right and up (world up); the three factors
    /// are normally -1, 0 or 1. A diagonal is not faster than a straight line.
    /// </summary>
    public void Move(float forward, float right, float up, float distance)
    {
        var step = Forward * forward + Right * right + Vector3.UnitY * up;
        if (step.LengthSquared() > 1)
            step = Vector3.Normalize(step);
        Position += step * distance;
    }

    public CameraMatrices ToMatrices(float width, float height) => ToMatrices(width, height, false);

    /// <summary>
    /// With <paramref name="cameraRelative"/> the camera sits at the origin of the matrices and the caller subtracts <see cref="Position"/>
    /// from every point (<see cref="CameraMatrices.Origin"/>): far from the world origin a float cannot hold a position finely enough, and the
    /// scene shakes; the difference of two nearby positions is small and exact.
    /// </summary>
    public CameraMatrices ToMatrices(float width, float height, bool cameraRelative)
    {
        var forward = Forward;
        var right = Right;
        var up = Vector3.Cross(right, forward);

        var toCentre = (SceneCentre - Position).Length();
        var far = FixedFar ?? (toCentre + SceneRadius) * 1.2f + 1;
        var near = FixedNear ?? MathF.Max(far / 30000f, 0.001f);
        var focal = 1 / MathF.Tan(FovDegrees / 2 * MathF.PI / 180);
        var aspect = height > 0 ? width / height : 1;

        // Row vector convention of System.Numerics: v' = v * View * Projection. The memory order of the result is also the column
        // major order of the matrix GLSL multiplies with a column vector, so it can be uploaded as it is.
        var eye = cameraRelative ? Vector3.Zero : Position;
        var view = Matrix4x4.CreateLookAt(eye, eye + forward, Vector3.UnitY);
        var projection = new Matrix4x4(
            focal / aspect, 0, 0, 0,
            0, focal, 0, 0,
            0, 0, (far + near) / (near - far), -1,
            0, 0, 2 * far * near / (near - far), 0);
        var m = view * projection;
        float[] clip =
        [
            m.M11, m.M12, m.M13, m.M14,
            m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34,
            m.M41, m.M42, m.M43, m.M44,
        ];

        // The shading frame of the software renderer: x right, y down, z away from the viewer.
        float[] rotation =
        [
            right.X, -up.X, forward.X,
            right.Y, -up.Y, forward.Y,
            right.Z, -up.Z, forward.Z,
        ];
        return new CameraMatrices(clip, rotation, forward, eye, true, 0) { Origin = cameraRelative ? Position : Vector3.Zero };
    }
}
