using System.Numerics;

namespace BatTools.Rendering;

/// <summary>
/// The orthographic view of a model, with the same placement as <see cref="ModelRasterizer"/>: the model is centred on the middle of
/// its frame points, turned 180 degrees about X (the files are y down), then yawed and pitched, scaled so that the frame fits
/// <c>Zoom</c> times the smaller side of the viewport, and shifted by the pan in pixels. Screen x grows to the right, screen y
/// downwards, depth grows away from the viewer (smaller wins the depth test).
/// </summary>
/// <remarks>
/// The projection is affine, so it is stored as a 3 x 3 matrix and an offset; <see cref="ClipMatrix"/> turns that into the matrix
/// of a GPU, so that the software and the GL picture put every vertex on the same pixel. Width and height are the viewport in
/// logical units (the pan is in the same units).
/// </remarks>
public readonly struct ModelCamera
{
    private readonly Vector3 _screenX, _screenY, _screenZ; // the columns: where the model axes x, y, z go
    private readonly Vector3 _offset;                      // screen position of the model's origin
    private readonly float _depthRange;

    public ModelCamera(ModelViewSettings settings, Vector3 fitMin, Vector3 fitMax, float depthRadius, float width, float height)
    {
        var centre = (fitMin + fitMax) / 2;
        var extent = fitMax - fitMin;
        var radius = MathF.Max(1, extent.Length() / 2);
        var scale = settings.Zoom * Math.Min(width, height) / 2f / radius * 0.95f;
        Scale = scale;
        Width = width;
        Height = height;

        var yaw = settings.YawDegrees * MathF.PI / 180;
        var pitch = settings.PitchDegrees * MathF.PI / 180;
        float cosY = MathF.Cos(yaw), sinY = MathF.Sin(yaw), cosP = MathF.Cos(pitch), sinP = MathF.Sin(pitch);

        Vector3 Project(Vector3 p)
        {
            // Same formulas as ModelRasterizer.Render: y and z negated (no mirroring), yaw about Y, pitch about X.
            float x = p.X - centre.X, y = -(p.Y - centre.Y), z = -(p.Z - centre.Z);
            var x1 = x * cosY + z * sinY;
            var z1 = -x * sinY + z * cosY;
            var y2 = y * cosP - z1 * sinP;
            var z2 = y * sinP + z1 * cosP;
            return new Vector3(width / 2f + settings.PanX + x1 * scale, height / 2f + settings.PanY + y2 * scale, z2 * scale);
        }

        _offset = Project(Vector3.Zero);
        _screenX = Project(Vector3.UnitX) - _offset;
        _screenY = Project(Vector3.UnitY) - _offset;
        _screenZ = Project(Vector3.UnitZ) - _offset;
        // Everything the scene holds must fit the depth range, or the GPU clips it (the software renderer never clips in depth).
        _depthRange = (depthRadius * 1.05f + 1) * scale;
        RadiusInScreenUnits = radius * scale;
    }

    /// <summary>Screen pixels per model unit.</summary>
    public float Scale { get; }

    public float Width { get; }
    public float Height { get; }

    /// <summary>Half the diagonal of the frame in screen units (the software renderer's edge depth bias is a fraction of it).</summary>
    public float RadiusInScreenUnits { get; }

    /// <summary>Screen position (x right, y down, in logical pixels) and depth of a model point.</summary>
    public Vector3 Project(float x, float y, float z) => _offset + _screenX * x + _screenY * y + _screenZ * z;

    /// <summary>The same in normalised device coordinates: x and y in -1 .. 1 (y up), z in -1 .. 1 with smaller = nearer.</summary>
    public Vector3 ProjectToClip(float x, float y, float z)
    {
        var s = Project(x, y, z);
        return new Vector3(s.X / Width * 2 - 1, 1 - s.Y / Height * 2, s.Z / _depthRange);
    }

    /// <summary>
    /// The 4 x 4 matrix (column major, 16 floats, for <c>glUniformMatrix4fv</c> without transpose) that maps a model point
    /// <c>(x, y, z, 1)</c> to clip space; w stays 1.
    /// </summary>
    public float[] ClipMatrix()
    {
        // Row i of the result: sx * columns of the screen matrix, as the clip x, y, z are linear in the screen x, y, z.
        float kx = 2 / Width, ky = -2 / Height, kz = 1 / _depthRange;
        return
        [
            _screenX.X * kx, _screenX.Y * ky, _screenX.Z * kz, 0,
            _screenY.X * kx, _screenY.Y * ky, _screenY.Z * kz, 0,
            _screenZ.X * kx, _screenZ.Y * ky, _screenZ.Z * kz, 0,
            _offset.X * kx - 1, _offset.Y * ky + 1, _offset.Z * kz, 1,
        ];
    }

    /// <summary>
    /// The pure rotation part (3 x 3, column major, 9 floats) from model directions to screen directions, without the scale: used to
    /// turn face normals so that the shading can be done in screen space as the software renderer does.
    /// </summary>
    public float[] RotationMatrix() =>
    [
        _screenX.X / Scale, _screenX.Y / Scale, _screenX.Z / Scale,
        _screenY.X / Scale, _screenY.Y / Scale, _screenY.Z / Scale,
        _screenZ.X / Scale, _screenZ.Y / Scale, _screenZ.Z / Scale,
    ];

    /// <summary>Where the viewer looks, in model space: the depth row of the projection (screen z grows away from the viewer).</summary>
    public Vector3 ViewDirection => new Vector3(_screenX.Z, _screenY.Z, _screenZ.Z) / Scale;

    /// <summary>Everything the GL shaders need of this camera.</summary>
    public CameraMatrices ToMatrices() => new(ClipMatrix(), RotationMatrix(), ViewDirection, Vector3.Zero, false, EdgeDepthBias);

    /// <summary>The depth bias of the software renderer's edge test (<c>0.01 * radius * scale</c>) in clip-space z units.</summary>
    public float EdgeDepthBias => 0.01f * RadiusInScreenUnits / _depthRange;
}
