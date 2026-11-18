using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Models;
using BatTools.Formats.Containers;
using BatTools.Rendering;
using Xunit;

namespace BatTools.Formats.Tests;

public class ModelFormTests
{
    /// <summary>A synthetic M chunk: 4 vertices, one quad and one triangle, 2 attachment points, optional padding.</summary>
    internal static byte[] MeshChunk(int padding = 0)
    {
        const int vertices = 4, primitives = 2, points = 2;
        var data = new byte[0x14 + primitives * 12 + vertices * 6 + points * 2 + padding];
        BinaryPrimitives.WriteUInt16LittleEndian(data, vertices | 0x5000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), primitives);
        data[4] = (byte)'R';
        for (var i = 0; i < 6; i++)
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(6 + i * 2), (short)(i + 1));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x12), points);

        // Quad (handler 0x00), then the last record: triangle (handler 0x01).
        Primitive(data.AsSpan(0x14), 0, 1, 2, 3, 0x0005, 0x03, 0x00);
        Primitive(data.AsSpan(0x20), 0, 1, 2, 0, 0x2007, 0x80 | 0x04, 0x01);

        var xy = 0x14 + primitives * 12;
        short[][] v = [[-10, 0, 0], [10, 0, 0], [10, 20, 0], [-10, 20, 5]];
        for (var i = 0; i < vertices; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(xy + i * 4), v[i][0]);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(xy + i * 4 + 2), v[i][1]);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(xy + vertices * 4 + i * 2), v[i][2]);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(xy + vertices * 6), 6);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(xy + vertices * 6 + 2), 2);
        return data;
    }

    private static void Primitive(Span<byte> r, ushort v0, ushort v1, ushort v2, ushort v3, ushort uv, byte op, byte handler)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(r, v0);
        BinaryPrimitives.WriteUInt16LittleEndian(r[2..], v1);
        BinaryPrimitives.WriteUInt16LittleEndian(r[4..], v2);
        BinaryPrimitives.WriteUInt16LittleEndian(r[6..], v3);
        BinaryPrimitives.WriteUInt16LittleEndian(r[8..], uv);
        r[10] = op;
        r[11] = handler;
    }

    internal static byte[] Form(params (string Id, byte[] Data)[] chunks)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes("MODL"));
        foreach (var (id, data) in chunks)
        {
            body.AddRange(Encoding.ASCII.GetBytes(id));
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            body.AddRange(size);
            body.AddRange(data);
            if ((data.Length & 1) != 0)
                body.Add(0);
        }
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        file.AddRange(total);
        file.AddRange(body);
        return file.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void ReadsMeshFields(int padding)
    {
        var chunk = MeshChunk(padding);
        var mesh = ModelMesh.Read("M007", chunk);

        Assert.Equal(7, mesh.Number);
        Assert.False(mesh.IsBig);
        Assert.Equal(5, mesh.FlagNibble);
        Assert.Equal('R', mesh.TextureSet);
        Assert.Equal(new short[] { 1, 2, 3, 4, 5, 6 }, mesh.Bounds);
        Assert.Equal(4, mesh.Vertices.Count);
        Assert.Equal(new ModelVertex(-10, 20, 5), mesh.Vertices[3]);
        Assert.Equal(new ushort[] { 6, 2 }, mesh.AttachmentPoints);
        Assert.Equal(2, mesh.Primitives.Count);
        Assert.Equal(PrimitiveShape.Quad, mesh.Primitives[0].Shape);
        Assert.Equal(PrimitiveShape.Triangle, mesh.Primitives[1].Shape);
        Assert.False(mesh.Primitives[0].IsLast);
        Assert.True(mesh.Primitives[1].IsLast);
        Assert.Equal(4, mesh.Primitives[1].ColourIndex);
        Assert.Equal((1, 7), (mesh.Primitives[1].UvPage, mesh.Primitives[1].UvIndex));
        Assert.Equal(chunk, mesh.Write());
    }

    [Theory]
    [InlineData(0x00, PrimitiveShape.Quad)]
    [InlineData(0x01, PrimitiveShape.Triangle)]
    [InlineData(0x0F, PrimitiveShape.Triangle)]
    [InlineData(0x10, PrimitiveShape.Quad)]
    [InlineData(0x11, PrimitiveShape.None)]
    [InlineData(0x1A, PrimitiveShape.None)]
    [InlineData(0x18, PrimitiveShape.Quad)]
    [InlineData(0x31, PrimitiveShape.Triangle)]
    [InlineData(0x3D, PrimitiveShape.Quad)]
    [InlineData(0x47, PrimitiveShape.Triangle)]
    [InlineData(0x5D, PrimitiveShape.Triangle)]
    [InlineData(0x5E, PrimitiveShape.Quad)]
    public void ClassifiesHandlers(int handler, PrimitiveShape expected) =>
        Assert.Equal(expected, ModelPrimitive.ShapeOf(handler));

    [Fact]
    public void HandlerAbove0x70IsDrawnAsEntry0x2C()
    {
        var p = new ModelPrimitive(0, 1, 2, 3, 0, 0, 0x90);
        Assert.Equal(0x2C, p.EffectiveHandler);
        Assert.Equal(PrimitiveShape.Quad, p.Shape);
    }

    [Fact]
    public void RejectsSizeMismatch()
    {
        var chunk = MeshChunk();
        Assert.Throws<InvalidDataException>(() => ModelMesh.Read("M001", chunk.AsSpan(0, chunk.Length - 1)));
        Assert.Throws<InvalidDataException>(() => ModelMesh.Read("M001", new byte[4]));
    }

    [Fact]
    public void FormListsMeshesAndOtherChunks()
    {
        var bytes = Form(("M001", MeshChunk()), ("O002", MeshChunk(2)), ("S002", ModelSkeletonTests.SkeletonChunk()), ("N000", ModelSkeletonTests.AnimationChunk()), ("N001", ModelSkeletonTests.AnimationChunk()), ("ABCD", new byte[3]));
        Assert.True(ModelForm.IsModelForm(bytes));

        var form = ModelForm.Read(bytes);
        Assert.Equal(["M001", "O002"], form.Meshes.Select(m => m.Id));
        Assert.True(form.Meshes[1].IsBig);
        Assert.Equal((1, 0, 2), (form.Skeletons.Count, form.Skins.Count, form.Animations.Count));
        Assert.Equal(["ABCD"], form.Others.Select(c => c.Id));
    }

    [Fact]
    public void FormErrorNamesTheChunk()
    {
        var bytes = Form(("M001", new byte[0x14]) /* claims 0 vertices but is fine */, ("M002", MeshChunk()[..30]));
        var exception = Assert.Throws<InvalidDataException>(() => ModelForm.Read(bytes));
        Assert.Contains("M002", exception.Message);
    }

    [Fact]
    public void RasterizerDrawsUndrawnPrimitivesOnlyOnRequest()
    {
        var chunk = MeshChunk();
        chunk[0x14 + 11] = 0x11; // quad -> handler that the game never calls
        chunk[0x20 + 11] = 0x1A; // triangle -> draws nothing
        var mesh = ModelMesh.Read("M001", chunk);
        Assert.All(mesh.Primitives, p => Assert.Equal(PrimitiveShape.None, p.Shape));

        var hidden = ModelRasterizer.Render(mesh, new ModelViewSettings(0, 0, 1, true, false, false), 64, 64);
        Assert.All(hidden, p => Assert.Equal(ModelRasterizer.Background, p));
        var shown = ModelRasterizer.Render(mesh, new ModelViewSettings(0, 0, 1, true, false, false, true), 64, 64);
        Assert.Contains(shown, p => p != ModelRasterizer.Background);
    }

    [Fact]
    public void RasterizerFillsTheQuadAndHandlesBadIndices()
    {
        var mesh = ModelMesh.Read("M001", MeshChunk());
        var pixels = ModelRasterizer.Render(mesh, new ModelViewSettings(0, 0, 1, true, false, false), 64, 64);

        Assert.Equal(64 * 64, pixels.Length);
        Assert.Contains(pixels, p => p != ModelRasterizer.Background);
        Assert.Equal(ModelRasterizer.Background, pixels[0]);

        var wire = ModelRasterizer.Render(mesh, new ModelViewSettings(20, 10, 2, false, true, false), 64, 64);
        Assert.Contains(wire, p => p != ModelRasterizer.Background);

        // A primitive that points past the vertex list is skipped, not fatal.
        var broken = MeshChunk();
        BinaryPrimitives.WriteUInt16LittleEndian(broken.AsSpan(0x14), 99);
        var bad = ModelMesh.Read("M001", broken);
        Assert.Equal(64 * 64, ModelRasterizer.Render(bad, new ModelViewSettings(), 64, 64).Length);
    }
}

/// <summary>Opt-in: reads every <c>FORM MODL</c> in the MCDs of an extracted disc folder named by <c>BAT_DISC_DIR</c>.</summary>
public class ModelFormDiscTests
{
    [Fact]
    public void ReadsEveryModelFormOfTheDisc()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        int forms = 0, meshes = 0, big = 0, skeletons = 0, skins = 0, animations = 0, lastOnly = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!ModelForm.IsModelForm(bytes))
                    continue;
                forms++;
                var form = ModelForm.Read(bytes);
                meshes += form.Meshes.Count;
                big += form.Meshes.Count(m => m.IsBig);
                skeletons += form.Skeletons.Count;
                skins += form.Skins.Count;
                animations += form.Animations.Count;
                foreach (var mesh in form.Meshes)
                {
                    var where = $"{Path.GetFileName(path)}/{entry.Name} {mesh.Id}";
                    // models.md: a model is one list, only the last record has bit 7.
                    if (mesh.Primitives.Count > 0 && mesh.Primitives.Count(p => p.IsLast) == 1 && mesh.Primitives[^1].IsLast)
                        lastOnly++;
                    Assert.All(mesh.Primitives.Where(p => p.Shape != PrimitiveShape.None),
                        p => Assert.True(p.V0 < mesh.Vertices.Count && p.V1 < mesh.Vertices.Count && p.V2 < mesh.Vertices.Count &&
                                         (p.Shape == PrimitiveShape.Triangle || p.Vertex3 < mesh.Vertices.Count), where));
                }
            }
        }
        // models.md: 74 forms, M 987 + O 148 = 1135 chunks, S / W 148 each, N 1769.
        Assert.Equal(74, forms);
        Assert.Equal(1135, meshes);
        Assert.Equal(148, big);
        Assert.Equal((148, 148, 1769), (skeletons, skins, animations));
        Assert.Equal(1135, lastOnly);
    }
}
