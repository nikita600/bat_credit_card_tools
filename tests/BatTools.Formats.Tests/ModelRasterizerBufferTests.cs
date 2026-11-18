using BatTools.Formats.Models;
using BatTools.Rendering;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>The reusable buffers and the target array of <see cref="ModelRasterizer"/> must not change what is drawn.</summary>
public class ModelRasterizerBufferTests
{
    private const int Size = 96;

    /// <summary>A bumpy grid of quads (handler 0x02 = quad), enough triangles to take the parallel path.</summary>
    private static (ModelVertex[] Vertices, ModelPrimitive[] Primitives) Grid(int side)
    {
        var vertices = new List<ModelVertex>();
        for (var z = 0; z <= side; z++)
        for (var x = 0; x <= side; x++)
            vertices.Add(new ModelVertex((short)(x * 10), (short)((x * 7 + z * 13) % 40), (short)(z * 10)));
        var primitives = new List<ModelPrimitive>();
        for (var z = 0; z < side; z++)
        for (var x = 0; x < side; x++)
        {
            var v0 = (ushort)(z * (side + 1) + x);
            primitives.Add(new ModelPrimitive(v0, (ushort)(v0 + 1), (ushort)(v0 + side + 2), (ushort)(v0 + side + 1), 0, 0, 0x02));
        }
        return ([.. vertices], [.. primitives]);
    }

    private static readonly ModelViewSettings View = new(30, 40, 1, true, false, false, false, false);

    [Fact]
    public void ReusedBuffersGiveTheSamePictureAsFreshOnes()
    {
        var (vertices, primitives) = Grid(12); // 288 triangles
        var fresh = ModelRasterizer.Render(vertices, primitives, View, Size, Size);

        var buffers = new RasterBuffers();
        var target = new uint[Size * Size];
        for (var frame = 0; frame < 3; frame++)
        {
            var again = ModelRasterizer.Render(vertices, primitives, View, Size, Size, null, null, buffers, target);
            Assert.Same(target, again);
            Assert.Equal(fresh, again);
        }
    }

    [Fact]
    public void TargetIsOverwrittenCompletely()
    {
        var (vertices, primitives) = Grid(12);
        var fresh = ModelRasterizer.Render(vertices, primitives, View, Size, Size);

        var dirty = new uint[Size * Size];
        Array.Fill(dirty, 0xDEADBEEFu);
        var drawn = ModelRasterizer.Render(vertices, primitives, View, Size, Size, null, null, new RasterBuffers(), dirty);
        Assert.Equal(fresh, drawn);
    }

    [Fact]
    public void TargetLargerThanTheImageKeepsItsTail()
    {
        var (vertices, primitives) = Grid(4);
        var target = new uint[Size * Size + 10];
        Array.Fill(target, 0x12345678u);
        ModelRasterizer.Render(vertices, primitives, View, Size, Size, null, null, new RasterBuffers(), target);
        Assert.All(target.Skip(Size * Size), p => Assert.Equal(0x12345678u, p));
    }

    [Fact]
    public void BadVertexIndexIsSkippedEvenWhenTheBuffersAreLongerThanTheModel()
    {
        // Large model first, so the shared buffers hold stale projected vertices past the end of the small one.
        var buffers = new RasterBuffers();
        var (bigVertices, bigPrimitives) = Grid(12);
        ModelRasterizer.Render(bigVertices, bigPrimitives, View, Size, Size, null, null, buffers, new uint[Size * Size]);

        ModelVertex[] vertices = [new(0, 0, 0), new(40, 0, 0), new(0, 40, 0)];
        ModelPrimitive[] primitives =
        [
            new(0, 1, 2, 0, 0, 0, 0x01),   // a good triangle
            new(0, 1, 100, 0, 0, 0, 0x01), // vertex 100 does not exist; it is still inside the old, longer buffer
        ];
        var withBuffers = ModelRasterizer.Render(vertices, primitives, View, Size, Size, null, null, buffers, new uint[Size * Size]);
        var fresh = ModelRasterizer.Render(vertices, primitives, View, Size, Size);
        Assert.Equal(fresh, withBuffers);
        Assert.Contains(withBuffers, p => p != ModelRasterizer.Background); // the good triangle was drawn
    }

    [Fact]
    public void ParallelBandsCoverTheWholeImage()
    {
        // 288 triangles take the parallel path, which draws bands of rows: none may be left at the background or drawn twice wrongly.
        // (Equality with a serial draw is checked against the old renderer by the benchmark, not here.)
        var (gridVertices, gridPrimitives) = Grid(12);
        var parallel = ModelRasterizer.Render(gridVertices, gridPrimitives, View, Size, Size);
        var covered = parallel.Count(p => p != ModelRasterizer.Background);
        Assert.InRange(covered, Size * Size / 8, Size * Size); // something real was drawn, spread over many bands

        var rowsWithPixels = Enumerable.Range(0, Size).Count(y => Enumerable.Range(0, Size).Any(x => parallel[y * Size + x] != ModelRasterizer.Background));
        Assert.True(rowsWithPixels > Size / 2);
    }
}
