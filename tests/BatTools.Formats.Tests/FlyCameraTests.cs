using System.Numerics;
using BatTools.Rendering;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>The free perspective camera of the GL viewers (pure maths; synthetic values).</summary>
public class FlyCameraTests
{
    private static readonly Vector3 Min = new(-50, -20, -30), Max = new(50, 60, 30);

    private static Vector4 Clip(CameraMatrices camera, Vector3 p)
    {
        var m = camera.Clip; // column major: clip = M * (p, 1)
        return new Vector4(
            m[0] * p.X + m[4] * p.Y + m[8] * p.Z + m[12],
            m[1] * p.X + m[5] * p.Y + m[9] * p.Z + m[13],
            m[2] * p.X + m[6] * p.Y + m[10] * p.Z + m[14],
            m[3] * p.X + m[7] * p.Y + m[11] * p.Z + m[15]);
    }

    private static Vector3 Ndc(CameraMatrices camera, Vector3 p)
    {
        var c = Clip(camera, p);
        return new Vector3(c.X, c.Y, c.Z) / c.W;
    }

    private static FlyCamera Framed(Vector3 forward)
    {
        var camera = new FlyCamera();
        camera.Frame(Min, Max, 80, forward);
        return camera;
    }

    [Fact]
    public void FramedCameraSeesTheCentreInTheMiddleOfTheScreen()
    {
        var camera = Framed(new Vector3(0.3f, -0.2f, -1));
        var matrices = camera.ToMatrices(800, 600);
        var centre = (Min + Max) / 2;
        var ndc = Ndc(matrices, centre);
        Assert.Equal(0f, ndc.X, 1e-3f);
        Assert.Equal(0f, ndc.Y, 1e-3f);
        Assert.InRange(ndc.Z, -1f, 1f);
        Assert.True(Clip(matrices, centre).W > 0, "the centre is in front of the camera");
    }

    [Fact]
    public void FramedCameraSeesTheWholeBox()
    {
        var camera = Framed(new Vector3(0, 0, -1));
        var matrices = camera.ToMatrices(800, 600);
        foreach (var x in new[] { Min.X, Max.X })
        foreach (var y in new[] { Min.Y, Max.Y })
        foreach (var z in new[] { Min.Z, Max.Z })
        {
            var ndc = Ndc(matrices, new Vector3(x, y, z));
            Assert.InRange(ndc.X, -1f, 1f);
            Assert.InRange(ndc.Y, -1f, 1f);
            Assert.InRange(ndc.Z, -1f, 1f);
        }
    }

    [Fact]
    public void VisibleLabelAnchorDoesNotShowALabelForAnOffscreenSpawn()
    {
        var camera = new FlyCamera { Position = new Vector3(10000, 2000, 30000), FixedNear = 1, FixedFar = 1000 };
        var matrices = camera.ToMatrices(800, 600, cameraRelative: true);
        var anchor = camera.Position + camera.Forward * 100;
        var belowFrame = anchor - Vector3.UnitY * 100;
        var behindCamera = camera.Position - camera.Forward * 100;

        Assert.True(matrices.TryProjectLabel(anchor - Vector3.UnitY * 10, anchor, out var projected));
        Assert.Equal(0f, projected.Y, 1e-3f);
        Assert.False(matrices.TryProjectLabel(belowFrame, anchor, out _));
        Assert.False(matrices.TryProjectLabel(behindCamera, anchor, out _));
    }

    [Fact]
    public void PointsBehindTheCameraHaveNegativeW()
    {
        var camera = Framed(new Vector3(0, 0, -1));
        var behind = camera.Position - camera.Forward * 10;
        Assert.True(Clip(camera.ToMatrices(100, 100), behind).W < 0);
    }

    [Fact]
    public void RightIsToTheRightAndUpIsUpOnTheScreen()
    {
        var camera = new FlyCamera();
        camera.UpdateScene(Vector3.Zero, 100);
        camera.Position = new Vector3(0, 0, 100);
        camera.SetDirection(new Vector3(0, 0, -1)); // yaw 0: looking along -z, x to the right, y up
        var matrices = camera.ToMatrices(400, 400);
        Assert.True(Ndc(matrices, new Vector3(10, 0, 0)).X > 0);
        Assert.True(Ndc(matrices, new Vector3(-10, 0, 0)).X < 0);
        Assert.True(Ndc(matrices, new Vector3(0, 10, 0)).Y > 0);
        Assert.True(Ndc(matrices, new Vector3(0, -10, 0)).Y < 0);
    }

    [Fact]
    public void YawAndPitchTurnTheViewTheWayTheNamesSay()
    {
        var camera = new FlyCamera();
        Assert.Equal(new Vector3(0, 0, -1), camera.Forward, VectorComparer);
        camera.Look(90, 0);
        Assert.Equal(new Vector3(1, 0, 0), camera.Forward, VectorComparer);
        camera.Look(-90, 45);
        Assert.True(camera.Forward.Y > 0.7f); // up
    }

    [Fact]
    public void PitchStopsShortOfStraightUpAndDown()
    {
        var camera = new FlyCamera();
        camera.Look(0, 500);
        Assert.Equal(FlyCamera.MaxPitch, camera.Pitch);
        camera.Look(0, -1000);
        Assert.Equal(-FlyCamera.MaxPitch, camera.Pitch);
        Assert.False(float.IsNaN(camera.Right.X)); // the side vector stays defined
    }

    [Fact]
    public void YawWrapsAround()
    {
        var camera = new FlyCamera();
        camera.Look(350, 0);
        camera.Look(20, 0);
        Assert.InRange(camera.Yaw, -180f, 180f);
        Assert.Equal(10f, camera.Yaw, 1e-3f);
    }

    [Fact]
    public void MovingForwardFollowsTheViewAndADiagonalIsNotFaster()
    {
        var camera = new FlyCamera();
        camera.Look(40, 20);
        var start = camera.Position;
        camera.Move(1, 0, 0, 10);
        Assert.Equal(10f, Vector3.Distance(start, camera.Position), 1e-3f);
        Assert.Equal(camera.Forward, Vector3.Normalize(camera.Position - start), VectorComparer);

        var before = camera.Position;
        camera.Move(1, 1, 1, 10);
        Assert.Equal(10f, Vector3.Distance(before, camera.Position), 1e-3f);
    }

    [Fact]
    public void UpIsAlongTheWorldAxis()
    {
        var camera = new FlyCamera();
        camera.Look(30, 40); // looking up and aside: "up" still moves straight up
        camera.Move(0, 0, 1, 5);
        Assert.Equal(new Vector3(0, 5, 0), camera.Position, VectorComparer);
    }

    [Fact]
    public void SpeedScalesWithTheScene()
    {
        var camera = new FlyCamera();
        camera.UpdateScene(Vector3.Zero, 100);
        var small = camera.Speed;
        camera.UpdateScene(Vector3.Zero, 30000);
        Assert.True(camera.Speed > small * 100);
    }

    [Fact]
    public void FixedSpeedAndClipPlanesOverrideTheSceneDerivedOnes()
    {
        var camera = new FlyCamera { FixedSpeed = 100, FixedNear = 16, FixedFar = 400_000 };
        camera.UpdateScene(Vector3.Zero, 30000);
        Assert.Equal(100, camera.Speed);

        var m = camera.ToMatrices(640, 480).Clip;
        // Perspective matrix terms: m[10] = (far + near) / (near - far), m[14] = 2 far near / (near - far).
        Assert.Equal((400_000f + 16) / (16 - 400_000f), m[10], 1e-3f);
        Assert.Equal(2 * 400_000f * 16 / (16 - 400_000f), m[14], 1e-2f);
    }

    [Fact]
    public void CameraRelativeMatricesPutTheEyeAtTheOriginAndGiveTheSameImage()
    {
        var camera = new FlyCamera { Position = new Vector3(1_500_000, 900, -2_000_000) };
        camera.Look(35, -10);
        var absolute = camera.ToMatrices(640, 480);
        var relative = camera.ToMatrices(640, 480, true);

        Assert.Equal(Vector3.Zero, relative.Eye);
        Assert.Equal(camera.Position, relative.Origin);
        Assert.Equal(Vector3.Zero, absolute.Origin);

        // A point 1000 units in front of the camera lands on the same clip position either way.
        var point = camera.Position + camera.Forward * 1000;
        static Vector4 Apply(float[] m, Vector3 p) => new(
            m[0] * p.X + m[4] * p.Y + m[8] * p.Z + m[12], m[1] * p.X + m[5] * p.Y + m[9] * p.Z + m[13],
            m[2] * p.X + m[6] * p.Y + m[10] * p.Z + m[14], m[3] * p.X + m[7] * p.Y + m[11] * p.Z + m[15]);
        var a = Apply(relative.Clip, point - relative.Origin);
        Assert.Equal(0, a.X / a.W, 1e-3f);
        Assert.Equal(0, a.Y / a.W, 1e-3f);
        Assert.True(a.W > 0);
    }

    [Fact]
    public void FramingTakesTheDirectionOfTheOrbitView()
    {
        var orbit = new ModelCamera(new ModelViewSettings(30, 15, 1), Min, Max, 80, 640, 480);
        var camera = new FlyCamera();
        camera.Frame(Min, Max, 80, orbit.ViewDirection);
        Assert.Equal(Vector3.Normalize(orbit.ViewDirection), camera.Forward, VectorComparer);
    }

    [Fact]
    public void OrbitViewDirectionAtRestLooksAlongMinusZ()
    {
        var orbit = new ModelCamera(new ModelViewSettings(0, 0, 1), Min, Max, 80, 640, 480);
        Assert.Equal(new Vector3(0, 0, -1), orbit.ViewDirection, VectorComparer);
        // It is the third row of the shading rotation (z away from the viewer), which the shaders rely on.
        var r = orbit.RotationMatrix();
        Assert.Equal(orbit.ViewDirection, new Vector3(r[2], r[5], r[8]), VectorComparer);
    }

    [Fact]
    public void ShadingRotationIsAProperRotationWithTheViewDirectionAsItsDepthRow()
    {
        var camera = Framed(new Vector3(0.5f, 0.2f, -1));
        var m = camera.ToMatrices(640, 480);
        var r = m.Rotation;
        var c0 = new Vector3(r[0], r[1], r[2]);
        var c1 = new Vector3(r[3], r[4], r[5]);
        var c2 = new Vector3(r[6], r[7], r[8]);
        Assert.Equal(1f, c0.Length(), 1e-4f);
        Assert.Equal(0f, Vector3.Dot(c0, c1), 1e-4f);
        Assert.Equal(1f, Vector3.Dot(Vector3.Cross(c0, c1), c2), 1e-4f);
        Assert.Equal(camera.Forward, new Vector3(r[2], r[5], r[8]), VectorComparer);
        Assert.True(m.Perspective);
        Assert.Equal(camera.Position, m.Eye);
    }

    [Fact]
    public void ClipPlanesFollowTheDistanceToTheScene()
    {
        // Far away from the scene the far plane must still hold it.
        var camera = Framed(new Vector3(0, 0, -1));
        camera.Position = new Vector3(0, 0, 5000);
        var ndc = Ndc(camera.ToMatrices(640, 480), (Min + Max) / 2);
        Assert.InRange(ndc.Z, -1f, 1f);
    }

    private static readonly IEqualityComparer<Vector3> VectorComparer = new NearVector();

    private sealed class NearVector : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;

        public int GetHashCode(Vector3 v) => 0;
    }
}
