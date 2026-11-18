using System.Buffers.Binary;
using BatTools.Formats.Containers;
using BatTools.Formats.Exe;
using BatTools.Formats.Models;
using BatTools.Formats.Textures;
using BatTools.Rendering;
using Xunit;

namespace BatTools.Formats.Tests;

public class ModelTextureTests
{
    // --- uv corners (func_800207D0 / RenderPolys) ---

    [Fact]
    public void QuadCornersFollowTheGpuVertexOrder()
    {
        // GPU vertices v3, v2, v0, v1 take uv0..uv3 = TL, TR, BL, BR, so the outline v0, v1, v2, v3 gets BL, BR, TR, TL.
        Assert.Equal([UvCorner.BottomLeft, UvCorner.BottomRight, UvCorner.TopRight, UvCorner.TopLeft], ModelUv.CornersFor(PrimitiveShape.Quad, 0));
        // Flag 0x4000 swaps uv0 / uv1 and uv2 / uv3.
        Assert.Equal([UvCorner.BottomRight, UvCorner.BottomLeft, UvCorner.TopLeft, UvCorner.TopRight], ModelUv.CornersFor(PrimitiveShape.Quad, 0x4000));
    }

    [Theory]
    // flags -> corners of v0, v1, v2, worked out by hand from func_800207D0 (GPU vertex 0 = v2, 1 = v1, 2 = v0).
    [InlineData(0x0000, new[] { 0, 2, 1 })] // c = (t1, t2, t0): v2 gets t1, v1 gets t2, v0 gets t0
    [InlineData(0x0001, new[] { 2, 1, 3 })] // c = (t3, t1, t2)
    [InlineData(0x0002, new[] { 1, 2, 0 })] // c = (t0, t2, t1)
    [InlineData(0x0003, new[] { 3, 0, 1 })] // c = (t1, t0, t3)
    [InlineData(0x0080, new[] { 1, 2, 3 })] // mirrored table, rotation 0: c = (t3, t2, t1)
    [InlineData(0x4000, new[] { 3, 1, 2 })] // other three corners: (c1, c0, c3) = (t2, t1, t3)
    public void TriangleCornersFollowTheRotationTable(int flags, int[] expected) =>
        Assert.Equal(expected, ModelUv.CornersFor(PrimitiveShape.Triangle, flags));

    [Fact]
    public void TriangleCornersAreThreeDistinctCornersForEveryFlagCombination()
    {
        foreach (var flags in new[] { 0, 0x80, 0x4000, 0x4080 })
        for (var rotation = 0; rotation < 8; rotation++)
        {
            var corners = ModelUv.CornersFor(PrimitiveShape.Triangle, flags | rotation);
            Assert.Equal(3, corners.Length);
            Assert.Equal(3, corners.Distinct().Count());
            Assert.All(corners, c => Assert.InRange(c, 0, 3));
        }
    }

    // --- sprite tables ---

    internal static TexturePage Page(string key, int bounds) =>
        new(key, key[0] - '0', key[1], key[2], null, null,
            Enumerable.Range(0, bounds).Select(i => new TextureBound((byte)i, 0, 1, 1, 0, 0)).ToList());

    [Fact]
    public void SpriteTableConcatenatesTheBChunksOfTheSetInOrder()
    {
        // Set letters of models are lower case, those of pages upper case; other sets and pages without B are skipped.
        var pages = new[] { Page("8E0", 3), Page("4F0", 5), Page("4E1", 2), new TexturePage("4E2", 4, 'E', '2', null, null, null) };
        var table = ModelUv.BuildSpriteTable(pages, 'e');

        Assert.Equal(5, table.Count);
        Assert.Equal(["8E0", "8E0", "8E0", "4E1", "4E1"], table.Select(r => r.Page.Key));
        Assert.Equal([0, 1, 2, 0, 1], table.Select(r => (int)r.Bound.X));
    }

    internal static TableCandidate Candidate(string name, int records) =>
        new(name, Enumerable.Range(0, records).Select(i => new SpriteRef(Page("8E0", 1), new TextureBound((byte)i, 0, 1, 1, 0, 0))).ToList());

    [Fact]
    public void ChooseTablePrefersTheNamedFormThenAnyLongEnoughOne()
    {
        var list = new[] { Candidate("A", 100), Candidate("B", 120), Candidate("C", 0) };

        Assert.Equal("A", ModelUv.ChooseTable(list, 90)!.Name);
        Assert.Equal("B", ModelUv.ChooseTable(list, 90, "B")!.Name);          // the paired name goes first
        Assert.Equal("B", ModelUv.ChooseTable(list, 110)!.Name);              // A is too short
        Assert.Equal("A", ModelUv.ChooseTable(list, 500)!.Name);              // nothing is long enough: the first, as before
        Assert.Null(ModelUv.ChooseTable(list, 500, allowTooShort: false));
        Assert.Null(ModelUv.ChooseTable([Candidate("C", 0)], 1));             // an empty table is no candidate
    }

    [Fact]
    public void ChooseTableCanPreferTheExactRecordCount()
    {
        var list = new[] { Candidate("long", 449), Candidate("exact", 182), Candidate("longer", 423) };

        Assert.Equal("exact", ModelUv.ChooseTable(list, 182, preferExact: true)!.Name);
        Assert.Equal("long", ModelUv.ChooseTable(list, 182)!.Name);           // without it the first long enough one
        Assert.Equal("long", ModelUv.ChooseTable(list, 100, preferExact: true)!.Name); // no exact one: first long enough
    }

    [Fact]
    public void MaxUvIndexIgnoresUndrawnPrimitivesAndOtherSets()
    {
        var chunk = ModelFormTests.MeshChunk(); // set 'R', uv indices 5 and 7
        chunk[0x20 + 11] = 0x1A;                // the triangle (uv 7) draws nothing
        var mesh = ModelMesh.Read("M001", chunk);

        Assert.Equal(5, ModelUv.MaxUvIndex([mesh], 'r'));
        Assert.Equal(-1, ModelUv.MaxUvIndex([mesh], 'c'));
    }

    // --- EXE command table ---

    private static byte[] SyntheticExe(uint entry0 = RenderCommandEntry.RenderPolys, uint entry1 = RenderCommandEntry.RenderTriangle)
    {
        const uint load = 0x80010000;
        var exe = new byte[ExeInfo.HeaderSize + 0x20000];
        "PS-X EXE"u8.CopyTo(exe);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(0x18), load);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(0x1C), 0x20000);
        var table = ExeInfo.HeaderSize + (int)(ExeInfo.CommandTableAddress - load);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(table), entry0);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(table + 4), 0xFFFF8000);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(table + 8), entry1);
        BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(table + 12), 0xFFFF4083);
        return exe;
    }

    [Fact]
    public void ExeInfoReadsTheCommandTable()
    {
        var info = ExeInfo.Parse(SyntheticExe());

        Assert.Equal(0x80010000u, info.LoadAddress);
        Assert.Equal(ExeInfo.CommandCount, info.Commands.Count);
        Assert.Equal((0x8000, 0xFFFF), (info.Commands[0].HandlerFlags, info.Commands[0].Mask));
        Assert.True(info.Commands[1].UsesUvFlags);
        Assert.Equal(0x4083, info.Commands[1].HandlerFlags);
        Assert.False(info.Commands[2].UsesUvFlags);
    }

    [Fact]
    public void ExeInfoRefusesOtherVersions()
    {
        Assert.Throws<InvalidDataException>(() => ExeInfo.Parse(SyntheticExe(entry0: 0x80020000)));
        Assert.Throws<InvalidDataException>(() => ExeInfo.Parse(new byte[0x900]));
        var small = SyntheticExe();
        BinaryPrimitives.WriteUInt32LittleEndian(small.AsSpan(0x1C), 0x100); // size too small to hold the table
        Assert.Throws<InvalidDataException>(() => ExeInfo.Parse(small));
    }

    // --- textured rasteriser ---

    [Fact]
    public void RasterizerSamplesSpritesAndSkipsTransparentTexels()
    {
        var chunk = ModelFormTests.MeshChunk();
        chunk[0x20 + 9] = 0; // the triangle: uv page 0 (the synthetic one says page 1, which models never use), index 7
        var mesh = ModelMesh.Read("M001", chunk);
        var settings = new ModelViewSettings(0, 0, 1, true, false, false);
        var red = new SpriteTexture(2, 2, [0xFFFF0000, 0xFFFF0000, 0xFFFF0000, 0xFFFF0000]);
        // Primitive 0 has uv index 5, primitive 1 index 7.
        var sprites = Enumerable.Range(0, 8).Select(i => i is 5 or 7 ? red : null).ToArray();

        var textured = ModelRasterizer.Render(mesh, settings, 64, 64, new ModelTextures(sprites));
        Assert.Contains(textured, p => p != ModelRasterizer.Background && ((p >> 16) & 0xFF) > ((p >> 8) & 0xFF) + 40);

        var clear = new SpriteTexture(1, 1, [0]);
        var hidden = ModelRasterizer.Render(mesh, settings, 64, 64, new ModelTextures(Enumerable.Repeat<SpriteTexture?>(clear, 8).ToArray()));
        Assert.All(hidden, p => Assert.Equal(ModelRasterizer.Background, p));

        // Textures off, or a sprite index past the table: flat grey.
        var flat = ModelRasterizer.Render(mesh, settings with { Textured = false }, 64, 64, new ModelTextures(sprites));
        Assert.All(flat.Where(p => p != ModelRasterizer.Background), p => Assert.Equal((p >> 16) & 0xFF, p & 0xFF));
        var shortTable = ModelRasterizer.Render(mesh, settings, 64, 64, new ModelTextures([red]));
        Assert.All(shortTable.Where(p => p != ModelRasterizer.Background), p => Assert.Equal((p >> 16) & 0xFF, p & 0xFF));
    }

    [Fact]
    public void SpriteCornersLandOnTheMatchingQuadCorners()
    {
        // One quad, vertices as v0 = left top ... in file units (y down): v0 (0,0), v1 (10,0), v2 (10,10), v3 (0,10).
        // The viewer turns the model 180 degrees about X, so on screen v0 / v1 are at the bottom, v3 / v2 at the top.
        var data = new byte[0x14 + 12 + 4 * 6];
        BinaryPrimitives.WriteUInt16LittleEndian(data, 4);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14 + 0), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14 + 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14 + 4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(0x14 + 6), 3);
        data[0x14 + 10] = 0x80; // last
        short[][] v = [[0, 0, 0], [10, 0, 0], [10, 10, 0], [0, 10, 0]];
        var xy = 0x14 + 12;
        for (var i = 0; i < 4; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(xy + i * 4), v[i][0]);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(xy + i * 4 + 2), v[i][1]);
        }
        var mesh = ModelMesh.Read("M001", data);

        // 2 x 2 sprite: TL red, TR green, BL blue, BR white. Quad rule: v3 = TL, v2 = TR, v0 = BL, v1 = BR.
        var sprite = new SpriteTexture(2, 2, [0xFFFF0000, 0xFF00FF00, 0xFF0000FF, 0xFFFFFFFF]);
        var pixels = ModelRasterizer.Render(mesh, new ModelViewSettings(0, 0, 1, true, false, false), 64, 64, new ModelTextures([sprite]));

        uint At(int x, int y) => pixels[y * 64 + x];
        static bool Dominant(uint p, int channel) // channel 0 = R, 1 = G, 2 = B
        {
            var c = new[] { (int)((p >> 16) & 0xFF), (int)((p >> 8) & 0xFF), (int)(p & 0xFF) };
            return c[channel] > 60 && c.Where((_, i) => i != channel).All(o => o < c[channel] / 2);
        }
        // The quad is centred; after the half turn about X, v3 / v2 (file y = 10) are the top corners, v0 / v1 the bottom.
        Assert.True(Dominant(At(24, 24), 0), "top left of the screen = v3 = sprite top left (red)");
        Assert.True(Dominant(At(39, 24), 1), "top right of the screen = v2 = sprite top right (green)");
        Assert.True(Dominant(At(24, 39), 2), "bottom left of the screen = v0 = sprite bottom left (blue)");
    }

    [Fact]
    public void BackfaceCullingDropsOneSideOfAPolygon()
    {
        var mesh = ModelMesh.Read("M001", ModelFormTests.MeshChunk());
        var front = ModelRasterizer.Render(mesh, new ModelViewSettings(0, 0, 1, true, false, true), 64, 64);
        var back = ModelRasterizer.Render(mesh, new ModelViewSettings(180, 0, 1, true, false, true), 64, 64);

        // The same polygon seen from the other side is drawn in one view and culled in the other.
        Assert.NotEqual(front.Any(p => p != ModelRasterizer.Background), back.Any(p => p != ModelRasterizer.Background));
    }
}

/// <summary>Opt-in: the EXE command table and the sprite tables of the district archives of the disc named by <c>BAT_DISC_DIR</c>.</summary>
public class ModelTextureDiscTests
{
    [Fact]
    public void ExeCommandTableMatchesTheDocument()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;
        var exe = Directory.EnumerateFiles(root, "SLUS_*", SearchOption.TopDirectoryOnly).FirstOrDefault();
        if (exe is null)
            return;

        var info = ExeInfo.Parse(File.ReadAllBytes(exe));
        Assert.Equal(ExeInfo.CommandCount, info.Commands.Count);
        // models.md: the odd entries documented as triangles all use the FT3 handler.
        Assert.All(Enumerable.Range(0, ExeInfo.CommandCount).Where(i => ModelPrimitive.ShapeOf(i) == PrimitiveShape.Triangle),
            i => Assert.Equal(RenderCommandEntry.RenderTriangle, info.Commands[i].Handler));
        // ... and no other entry does.
        Assert.All(Enumerable.Range(0, ExeInfo.CommandCount).Where(i => ModelPrimitive.ShapeOf(i) != PrimitiveShape.Triangle),
            i => Assert.NotEqual(RenderCommandEntry.RenderTriangle, info.Commands[i].Handler));
    }

    [Fact]
    public void ClueModelsFindTheirTexturesInTheMuseumArchiveByRecordCount()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        // CLUE.MCD has no texture forms. Its models use set 'c', which needs exactly 182 / 423 / 449 records; IU.MCD holds the forms
        // TPGE / TPG1 / TPG2 of that set with exactly these counts.
        var tables = new Dictionary<string, int>();
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (TexturePageSet.IsTextureForm(bytes))
                    tables[$"{Path.GetFileName(path)}/{entry.Name}"] = ModelUv.BuildSpriteTable(TexturePageSet.Read(bytes), 'c').Count;
            }
        }
        var clue = Path.Combine(root, "GFX0", "CLUE.MCD");
        var clueMcd = File.ReadAllBytes(clue);
        var needed = new Dictionary<string, int>();
        foreach (var entry in McdArchive.ReadDirectory(clueMcd))
        {
            var bytes = clueMcd.AsSpan((int)entry.Offset, (int)entry.Length);
            if (ModelForm.IsModelForm(bytes))
                needed[entry.Name] = ModelUv.MaxUvIndex(ModelForm.Read(bytes).Meshes, 'c') + 1;
        }

        Assert.Equal(new Dictionary<string, int> { ["MOD1"] = 182, ["MOD2"] = 423, ["MOD3"] = 449 }, needed);
        Assert.Equal(182, tables["IU.MCD/TPGE"]);
        Assert.Equal(423, tables["IU.MCD/TPG1"]);
        Assert.Equal(449, tables["IU.MCD/TPG2"]);
        // So the exact-count rule picks TPGE, TPG1, TPG2 for MOD1, MOD2, MOD3.
        foreach (var (model, count) in needed)
        {
            var candidates = tables.Where(t => t.Value > 0).Select(t => ModelTextureTests.Candidate(t.Key, t.Value)).ToList();
            var chosen = ModelUv.ChooseTable(candidates, count, preferExact: true, allowTooShort: false)!;
            Assert.Equal(count, chosen.Table.Count);
            Assert.Equal($"IU.MCD/TPG{(model[3] == '1' ? "E" : (model[3] - '1').ToString())}", chosen.Name);
        }
    }

    [Fact]
    public void EveryModelSetHasEnoughSpriteRecordsInItsArchive()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var checkedSets = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            var entries = McdArchive.ReadDirectory(mcd);
            var pages = entries
                .Where(e => TexturePageSet.IsTextureForm(mcd.AsSpan((int)e.Offset, (int)e.Length)))
                .Select(e => TexturePageSet.Read(mcd.AsSpan((int)e.Offset, (int)e.Length)))
                .ToList();
            foreach (var entry in entries)
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!ModelForm.IsModelForm(bytes))
                    continue;
                var form = ModelForm.Read(bytes);
                foreach (var set in form.Meshes.Select(m => char.ToLowerInvariant(m.TextureSet)).Distinct())
                {
                    var tables = pages.Select(p => ModelUv.BuildSpriteTable(p, set)).Where(t => t.Count > 0).ToList();
                    if (tables.Count == 0)
                        continue; // 'w' (none) or a set whose pages live in another archive
                    var needed = ModelUv.MaxUvIndex(form.Meshes, set) + 1;
                    checkedSets++;
                    Assert.True(tables.Any(t => t.Count >= needed),
                        $"{Path.GetFileName(path)}/{entry.Name} set '{set}': largest table {tables.Max(t => t.Count)} records, meshes use {needed}");
                }
            }
        }
        Assert.True(checkedSets > 0);
    }
}
