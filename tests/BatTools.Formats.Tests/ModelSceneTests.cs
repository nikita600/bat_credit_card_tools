using System.Numerics;
using BatTools.Formats.Models;
using BatTools.Rendering;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>The CPU side of the GL renderer: camera, sprite atlas and scene builder (synthetic data only).</summary>
public class ModelSceneTests
{
    private const byte Quad = 0x02, Triangle = 0x01, Undrawn = 0x1A;

    private static ModelPrimitive Prim(ushort v0, ushort v1, ushort v2, ushort v3, byte handler, ushort uv = 0) =>
        new(v0, v1, v2, v3, uv, 0, handler);

    private static readonly ModelVertex[] SquareVertices = [new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(0, 10, 0)];
    private static readonly ModelViewSettings Solid = new(0, 0, 1, true, false, false, false, true);

    [Fact]
    public void CameraPutsVerticesWhereTheSoftwareRendererDrawsThem()
    {
        ModelVertex[] vertices = [new(-50, -30, 0), new(60, -20, 10), new(0, 50, -20)];
        ModelPrimitive[] primitives = [Prim(0, 1, 2, 0, Triangle)];
        var settings = new ModelViewSettings(30, 15, 1.2f, true, false, false, false, false, 5, -3);
        const int width = 160, height = 120;

        var pixels = ModelRasterizer.Render(vertices, primitives, settings, width, height);
        var scene = new ModelSceneBuilder().Build(vertices, primitives, settings);
        var camera = new ModelCamera(settings, scene.FitMin, scene.FitMax, scene.DepthRadius, width, height);

        // Bounding box of the drawn pixels against the projected corners (a pixel is covered when its centre is inside).
        int minX = width, maxX = -1, minY = height, maxY = -1;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            if (pixels[y * width + x] != ModelRasterizer.Background)
            {
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        var projected = vertices.Select(v => camera.Project(v.X, v.Y, v.Z)).ToArray();
        Assert.InRange((float)minX, projected.Min(p => p.X) - 1.5f, projected.Min(p => p.X) + 1.5f);
        Assert.InRange((float)maxX, projected.Max(p => p.X) - 1.5f, projected.Max(p => p.X) + 1.5f);
        Assert.InRange((float)minY, projected.Min(p => p.Y) - 1.5f, projected.Min(p => p.Y) + 1.5f);
        Assert.InRange((float)maxY, projected.Max(p => p.Y) - 1.5f, projected.Max(p => p.Y) + 1.5f);
    }

    [Fact]
    public void ClipMatrixAgreesWithProjectToClip()
    {
        var settings = new ModelViewSettings(70, -25, 0.8f, true, false, false, false, false, 12, 7);
        var camera = new ModelCamera(settings, new Vector3(-40, -10, -30), new Vector3(50, 60, 20), 90, 200, 150);
        var m = camera.ClipMatrix();
        foreach (var (x, y, z) in new[] { (0f, 0f, 0f), (10f, -20f, 5f), (-33f, 41f, 17f) })
        {
            // Column major: clip = M * (x, y, z, 1).
            var clip = new float[4];
            for (var row = 0; row < 4; row++)
                clip[row] = m[row] * x + m[4 + row] * y + m[8 + row] * z + m[12 + row];
            var expected = camera.ProjectToClip(x, y, z);
            Assert.Equal(expected.X, clip[0], 1e-4f);
            Assert.Equal(expected.Y, clip[1], 1e-4f);
            Assert.Equal(expected.Z, clip[2], 1e-4f);
            Assert.Equal(1f, clip[3], 1e-6f);
        }
    }

    [Fact]
    public void ViewAxesAreYUpOnScreen()
    {
        // Screen y grows downwards and clip y upwards: the top left of the screen is clip (-1, 1).
        var camera = new ModelCamera(new ModelViewSettings(0, 0, 1), Vector3.Zero, new Vector3(10, 10, 10), 10, 100, 100);
        var topLeft = camera.ProjectToClip(0, 0, 0);
        var screen = camera.Project(0, 0, 0);
        Assert.Equal(screen.X / 100 * 2 - 1, topLeft.X, 1e-5f);
        Assert.Equal(1 - screen.Y / 100 * 2, topLeft.Y, 1e-5f);
    }

    [Fact]
    public void RotationMatrixIsAProperRotation()
    {
        var camera = new ModelCamera(new ModelViewSettings(123, 37, 2, true, false, false, false, false, 9, 4), Vector3.Zero, new Vector3(30, 20, 10), 25, 320, 240);
        var r = camera.RotationMatrix();
        var c0 = new Vector3(r[0], r[1], r[2]);
        var c1 = new Vector3(r[3], r[4], r[5]);
        var c2 = new Vector3(r[6], r[7], r[8]);
        Assert.Equal(1f, c0.Length(), 1e-4f);
        Assert.Equal(1f, c1.Length(), 1e-4f);
        Assert.Equal(1f, c2.Length(), 1e-4f);
        Assert.Equal(0f, Vector3.Dot(c0, c1), 1e-4f);
        Assert.Equal(1f, Vector3.Dot(Vector3.Cross(c0, c1), c2), 1e-4f); // right handed: faces keep their orientation
    }

    private static SpriteTexture Sprite(int width, int height, uint argb) =>
        new(width, height, Enumerable.Repeat(argb, width * height).ToArray());

    [Fact]
    public void AtlasPlacesEverySpriteInsideItsBoundsWithoutOverlap()
    {
        var sprites = new[] { Sprite(16, 16, 0xFFFF0000), Sprite(32, 8, 0xFF00FF00), Sprite(7, 30, 0xFF0000FF), Sprite(64, 64, 0x80FFFFFF), Sprite(1, 1, 0xFF123456) };
        var atlas = SpriteAtlas.Pack(sprites, 256);
        Assert.Equal(sprites.Length, atlas.Count);
        Assert.Equal(atlas.Width * atlas.Height * 4, atlas.Rgba.Length);

        var rects = sprites.Select(s => { Assert.True(atlas.TryGet(s, out var r)); return r; }).ToArray();
        foreach (var r in rects)
        {
            Assert.InRange(r.X, 0, atlas.Width - r.Width);
            Assert.InRange(r.Y, 0, atlas.Height - r.Height);
        }
        for (var i = 0; i < rects.Length; i++)
        for (var j = i + 1; j < rects.Length; j++)
        {
            bool apart = rects[i].X + rects[i].Width <= rects[j].X || rects[j].X + rects[j].Width <= rects[i].X ||
                         rects[i].Y + rects[i].Height <= rects[j].Y || rects[j].Y + rects[j].Height <= rects[i].Y;
            Assert.True(apart, $"sprites {i} and {j} overlap");
        }
    }

    [Fact]
    public void AtlasStoresBytesAsRgba()
    {
        var sprite = new SpriteTexture(2, 1, [0x80112233, 0xFFAABBCC]);
        var atlas = SpriteAtlas.Pack([sprite], 64);
        Assert.True(atlas.TryGet(sprite, out var r));
        byte[] At(int x, int y) => atlas.Rgba[(((r.Y + y) * atlas.Width + r.X + x) * 4)..][..4];
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33, 0x80 }, At(0, 0));
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xFF }, At(1, 0));
    }

    [Fact]
    public void AtlasStoresASharedSpriteOnceAndLeavesOutWhatDoesNotFit()
    {
        var shared = Sprite(20, 20, 0xFF000000);
        var huge = Sprite(300, 10, 0xFFFFFFFF);
        var atlas = SpriteAtlas.Pack([shared, shared, huge], 256);
        Assert.Equal(1, atlas.Count);
        Assert.True(atlas.TryGet(shared, out _));
        Assert.False(atlas.TryGet(huge, out _));
    }

    [Fact]
    public void AtlasOfATextureSetIsBuiltOnce()
    {
        var textures = new ModelTextures([Sprite(8, 8, 0xFFFF0000)]);
        Assert.Same(SpriteAtlas.For(textures), SpriteAtlas.For(textures));
    }

    [Fact]
    public void AtlasIncludesTheExtraPagesOfAMapPiece()
    {
        var page0 = Sprite(8, 8, 0xFFFF0000);
        var page1 = Sprite(8, 8, 0xFF00FF00);
        var atlas = SpriteAtlas.For(new ModelTextures([page0], null, [[page1]]));
        Assert.True(atlas.TryGet(page0, out _));
        Assert.True(atlas.TryGet(page1, out _));
    }

    [Fact]
    public void SharedAtlasIsUsedInsteadOfOneBuiltFromTheTextures()
    {
        var own = Sprite(8, 8, 0xFFFF0000);
        var other = Sprite(8, 8, 0xFF00FF00);
        var shared = SpriteAtlas.Pack([other, own], 64);
        var textures = new ModelTextures([own]);

        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid, textures, null, shared);

        Assert.Same(shared, scene.Atlas);
        shared.TryGet(own, out var rect);
        Assert.Equal(new[] { rect.X, rect.Y, rect.Width, rect.Height }.Select(v => (float)v),
            new[] { scene.Fill[0].RectX, scene.Fill[0].RectY, scene.Fill[0].RectWidth, scene.Fill[0].RectHeight });
        Assert.Equal(FillMode.Textured, scene.Fill[0].Mode);
    }

    [Fact]
    public void TrimKeepsTheContentAndDropsTheSlack()
    {
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid with { Edges = true });
        var fill = scene.Fill.ToArray();
        var edges = scene.Edges.ToArray();

        scene.Trim();

        Assert.Equal(fill, scene.Fill.ToArray());
        Assert.Equal(edges, scene.Edges.ToArray());
        Assert.Equal(6, scene.FillCount);
    }

    [Fact]
    public void CityKeepsOneMeshForManyInstances()
    {
        var piece = new CityPiece(0x101);
        Assert.Null(piece.Mesh);
        var city = new CityScene
        {
            Instances = [new CityInstance(piece, new Vector3(0, 0, 0)), new CityInstance(piece, new Vector3(32768, 0, 0))],
        };
        Assert.False(city.IsComplete);

        piece.Mesh = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid);

        Assert.True(city.IsComplete);
        Assert.Same(city.Instances[0].Piece.Mesh, city.Instances[1].Piece.Mesh);
    }

    [Fact]
    public void QuadBecomesTwoTrianglesAndFourOutlineSegments()
    {
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid with { Edges = true });
        Assert.Equal(6, scene.FillCount);
        Assert.Equal(8, scene.EdgeCount);
        // Fan from v0: (v0, v1, v2) and (v0, v2, v3).
        Assert.Equal((10f, 0f), (scene.Fill[1].X, scene.Fill[1].Y));
        Assert.Equal((10f, 10f), (scene.Fill[2].X, scene.Fill[2].Y));
        Assert.Equal((0f, 0f), (scene.Fill[3].X, scene.Fill[3].Y));
        Assert.Equal((10f, 10f), (scene.Fill[4].X, scene.Fill[4].Y));
        Assert.Equal((0f, 10f), (scene.Fill[5].X, scene.Fill[5].Y));
    }

    [Fact]
    public void TriangleBecomesOneTriangleAndThreeSegments()
    {
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 0, Triangle)], Solid with { Edges = true });
        Assert.Equal(3, scene.FillCount);
        Assert.Equal(6, scene.EdgeCount);
    }

    [Fact]
    public void SolidOffDropsTheFillAndEdgesOffTheOutline()
    {
        var builder = new ModelSceneBuilder();
        var wire = builder.Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid with { Solid = false, Edges = true });
        Assert.Equal(0, wire.FillCount);
        Assert.Equal(8, wire.EdgeCount);
        var solid = builder.Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid);
        Assert.Equal(6, solid.FillCount);
        Assert.Equal(0, solid.EdgeCount);
    }

    [Fact]
    public void UndrawnHandlersAndBadIndicesAreSkipped()
    {
        var builder = new ModelSceneBuilder();
        ModelPrimitive[] primitives = [Prim(0, 1, 2, 0, Undrawn), Prim(0, 1, 99, 0, Triangle), Prim(0, 1, 2, 3, Quad)];
        Assert.Equal(6, builder.Build(SquareVertices, primitives, Solid).FillCount);
        // A triangle-shaped undrawn handler (v3 = 0) is shown as a triangle when asked.
        Assert.Equal(9, builder.Build(SquareVertices, primitives, Solid with { ShowUndrawn = true }).FillCount);
    }

    [Fact]
    public void PolygonsWhollyAboveTheClipHeightAreDropped()
    {
        ModelVertex[] vertices = [new(0, 0, 0), new(10, 0, 0), new(0, 10, 0), new(0, 100, 0), new(10, 100, 0), new(0, 110, 0)];
        ModelPrimitive[] primitives = [Prim(0, 1, 2, 0, Triangle), Prim(3, 4, 5, 0, Triangle)];
        var scene = new ModelSceneBuilder().Build(vertices, primitives, Solid with { ClipAbove = 50 });
        Assert.Equal(3, scene.FillCount);
        Assert.All(scene.Fill.ToArray(), v => Assert.True(v.Y <= 10));
    }

    [Fact]
    public void ATexturedPolygonCarriesItsAtlasRectangleAndTheQuadCornerRule()
    {
        var sprite = Sprite(8, 4, 0xFFFF0000);
        var textures = new ModelTextures([sprite]);
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid, textures);
        Assert.True(scene.Atlas!.TryGet(sprite, out var rect));
        var first = scene.Fill[0];
        Assert.Equal(FillMode.Textured, first.Mode);
        Assert.Equal((rect.X, rect.Y, 8, 4), ((int)first.RectX, (int)first.RectY, (int)first.RectWidth, (int)first.RectHeight));
        // Quad rule (flags 0): GPU vertex order v3, v2, v0, v1 is TL, TR, BL, BR, so v0 = bottom left and v2 = top right.
        Assert.Equal((0f, 1f), (scene.Fill[0].U, scene.Fill[0].V));   // v0
        Assert.Equal((1f, 1f), (scene.Fill[1].U, scene.Fill[1].V));   // v1 = BR
        Assert.Equal((1f, 0f), (scene.Fill[2].U, scene.Fill[2].V));   // v2 = TR
        Assert.Equal((0f, 0f), (scene.Fill[5].U, scene.Fill[5].V));   // v3 = TL
    }

    [Fact]
    public void APolygonOfAMapPieceTakesItsSpriteFromTheUvPageItNames()
    {
        // uv = page << 13 | index: page 2 is the second extra table (MorePages[1]).
        var page0 = Sprite(8, 8, 0xFFFF0000);
        var page2 = Sprite(4, 6, 0xFF00FF00);
        var textures = new ModelTextures([page0], null, [[Sprite(2, 2, 0xFF0000FF)], [null, page2]]);
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad, uv: (2 << 13) | 1)], Solid, textures);
        Assert.True(scene.Atlas!.TryGet(page2, out var rect));
        Assert.Equal((rect.X, rect.Y, 4, 6), ((int)scene.Fill[0].RectX, (int)scene.Fill[0].RectY, (int)scene.Fill[0].RectWidth, (int)scene.Fill[0].RectHeight));
    }

    [Fact]
    public void APolygonWithoutASpriteIsFlatAndTexturingOffMakesEverythingFlat()
    {
        var textures = new ModelTextures([Sprite(8, 8, 0xFFFF0000)]);
        var builder = new ModelSceneBuilder();
        var missing = builder.Build(SquareVertices, [Prim(0, 1, 2, 3, Quad, uv: 5)], Solid, textures);
        Assert.All(missing.Fill.ToArray(), v => Assert.Equal(FillMode.Flat, v.Mode));
        var off = builder.Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid with { Textured = false }, textures);
        Assert.All(off.Fill.ToArray(), v => Assert.Equal(FillMode.Flat, v.Mode));
        Assert.Null(off.Atlas);
    }

    [Fact]
    public void VertexColoursReplaceTextures()
    {
        var textures = new ModelTextures([Sprite(8, 8, 0xFFFF0000)]);
        uint[] colours = [0xFF112233, 0xFF445566, 0xFF778899, 0xFFAABBCC];
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid, textures, new ModelOverlay(VertexColours: colours));
        Assert.All(scene.Fill.ToArray(), v => Assert.Equal(FillMode.VertexColour, v.Mode));
        Assert.Equal(0xFF332211u, scene.Fill[0].Colour); // 0xAARRGGBB -> bytes R, G, B, A in memory order (read back as a little-endian uint)
    }

    [Fact]
    public void PosedVerticesReplaceTheMeshAndTheFitComesFromTheOverlay()
    {
        ModelVertex[] posed = [new(5, 5, 5), new(15, 5, 5), new(15, 15, 5), new(5, 15, 5)];
        ModelVertex[] fit = [new(-100, -100, -100), new(100, 100, 100)];
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid, null, new ModelOverlay(Vertices: posed, Fit: fit));
        Assert.Equal((5f, 5f, 5f), (scene.Fill[0].X, scene.Fill[0].Y, scene.Fill[0].Z));
        Assert.Equal(new Vector3(-100), scene.FitMin);
        Assert.Equal(new Vector3(100), scene.FitMax);
        Assert.True(scene.DepthRadius > 0);
    }

    [Fact]
    public void BonesAndJointsAreCollected()
    {
        var bones = new[] { new SkeletonLine((0, 0, 0), (10, 0, 0), 0xFFFFA020), new SkeletonLine((10, 0, 0), (10, 10, 0), 0xFFFFA020) };
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid, null, new ModelOverlay(Skeleton: bones));
        Assert.Equal(4, scene.BoneCount);
        Assert.Equal(4, scene.JointCount);
        Assert.Equal(0xFF20A0FFu, scene.Bones[0].Colour);
        Assert.Equal(0xFF40E0FFu, scene.Joints[0].Colour);
    }

    [Fact]
    public void MarkersRenderWithNoMapGeometryAndClearWhenTheSceneIsRebuilt()
    {
        const int size = 64;
        const uint colour = 0xFF4BE0B6;
        var origin = new ModelVertex(0, 0, 0);
        var overlay = new ModelOverlay(Fit: [origin], Markers: [new ModelMarker(origin, colour)]);
        var builder = new ModelSceneBuilder();
        var scene = builder.Build([], [], Solid, overlay: overlay);

        Assert.False(scene.IsEmpty);
        Assert.Equal(1, scene.MarkerCount);
        Assert.Equal(0, scene.JointCount);
        var pixels = ModelRasterizer.Render([], [], Solid, size, size, overlay: overlay);
        Assert.Equal(colour, pixels[(size / 2) * size + size / 2]);

        builder.Build([], [], Solid, overlay: overlay with { Markers = null });
        Assert.True(scene.IsEmpty);
        Assert.Equal(0, scene.MarkerCount);
    }

    [Fact]
    public void PlacedModelUsesItsOwnTextureAndSharesTheMapDepthBuffer()
    {
        const int size = 64;
        var ground = new ModelTextures([Sprite(2, 2, 0xFFFF0000)]);
        var model = new ModelTextures([Sprite(2, 2, 0xFF00FF00)]);
        var quad = new[] { Prim(0, 1, 2, 3, Quad) };
        var vertices = SquareVertices.Select(v => v with { Z = 1 }).ToArray();
        var overlay = new ModelOverlay(Parts: [new ModelPart(vertices, quad, model)]);
        var scene = new ModelSceneBuilder().Build(SquareVertices, quad, Solid, ground, overlay);

        Assert.Equal(12, scene.FillCount);
        Assert.Equal(2, scene.Atlas!.Count);
        Assert.NotEqual((scene.Fill[0].RectX, scene.Fill[0].RectY), (scene.Fill[6].RectX, scene.Fill[6].RectY));
        var pixels = ModelRasterizer.Render(SquareVertices, quad, Solid, size, size, ground, overlay);
        Assert.NotEqual(0u, pixels[(size / 2) * size + size / 2] & 0x0000FF00);
        Assert.Equal(0u, pixels[(size / 2) * size + size / 2] & 0x00FF0000);
    }

    [Fact]
    public void RebuildingReusesTheSceneAndBumpsTheVersion()
    {
        var builder = new ModelSceneBuilder();
        var first = builder.Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid);
        var version = first.Version;
        var second = builder.Build(SquareVertices, [Prim(0, 1, 2, 0, Triangle)], Solid);
        Assert.Same(first, second);
        Assert.NotEqual(version, second.Version);
        Assert.Equal(3, second.FillCount); // the old quad is gone
    }

    [Fact]
    public void AnEmptyMeshGivesAnEmptyScene()
    {
        var scene = new ModelSceneBuilder().Build([], [], Solid);
        Assert.True(scene.IsEmpty);
    }

    [Fact]
    public void EdgesCarryTheNormalTheSoftwareRendererCullsBy()
    {
        var scene = new ModelSceneBuilder().Build(SquareVertices, [Prim(0, 1, 2, 3, Quad)], Solid with { Edges = true, Solid = false });
        // (v1 - v0) x (v2 - v0) = (10,0,0) x (10,10,0) = (0,0,100)
        Assert.All(scene.Edges.ToArray(), e => Assert.Equal((0f, 0f, 100f), (e.NormalX, e.NormalY, e.NormalZ)));
    }
}
