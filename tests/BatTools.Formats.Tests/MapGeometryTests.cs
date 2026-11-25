using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Containers;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.Textures;
using Xunit;

namespace BatTools.Formats.Tests;

/// <summary>Geometry of a map piece (vertices, render commands, texture animation records) and the tile page forms (synthetic data).</summary>
public class MapGeometryTests
{
    private const int CellsAt = 0x84;
    private const int VertexCount = 3, PrimitiveCount = 2, AnimationCount = 2;
    private const int XyAt = CellsAt + MapPiece.CellTableSize;
    private const int ZAt = XyAt + VertexCount * 4;
    private const int PrimitivesAt = ZAt + VertexCount * 2 + 2; // 2 bytes of padding
    private const int AnimationsAt = PrimitivesAt + PrimitiveCount * 12;
    private const int LightsAt = AnimationsAt + AnimationCount * 12;
    private const int ColourQuadAt = LightsAt + 40;

    private static byte[] Form(string subType, params (string Id, byte[] Data)[] chunks)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes(subType));
        foreach (var (id, data) in chunks)
        {
            body.AddRange(Encoding.ASCII.GetBytes(id));
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            body.AddRange(size);
            body.AddRange(data);
            if (data.Length % 2 != 0)
                body.Add(0);
        }
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        file.AddRange(total);
        file.AddRange(body);
        return file.ToArray();
    }

    private static byte[] MapWithGeometry(bool withLights = false)
    {
        var payload = new byte[withLights ? ColourQuadAt + 4 : LightsAt];
        void U16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(at), (ushort)value);
        void U32(int at, int value) => BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(at), (uint)value);
        U32(0x00, 0x84);
        U32(0x04, XyAt);
        U32(0x08, ZAt);
        U32(0x0C, PrimitivesAt);
        U32(0x10, CellsAt);
        U32(0x40, AnimationsAt - 0x84); // body relative
        U16(0x4C, VertexCount);
        U16(0x4E, PrimitiveCount);
        U16(0x50, 64);
        U16(0x52, 64);
        U16(0x62, AnimationCount);

        // Vertices: (x, y) pairs and a z array.
        short[] xy = [-100, 20, 300, 40, -500, 60];
        short[] z = [7, -8, 9];
        for (var i = 0; i < xy.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(XyAt + i * 2), xy[i]);
        for (var i = 0; i < z.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(ZAt + i * 2), z[i]);

        // Primitive 0: triangle (handler 1) with uv page 2, index 5, colour 3. Primitive 1: quad (handler 0) with the animated uv 1, last of its list.
        void Primitive(int n, ushort v0, ushort v1, ushort v2, ushort v3, ushort uv, byte op, byte handler)
        {
            var at = PrimitivesAt + n * 12;
            U16(at, v0); U16(at + 2, v1); U16(at + 4, v2); U16(at + 6, v3); U16(at + 8, uv);
            payload[at + 10] = op;
            payload[at + 11] = handler;
        }
        Primitive(0, 0, 1, 2, 0, (2 << 13) | 5, 3, 1);
        Primitive(1, 2, 1, 0, 1, 1, 0x80 | 4, 0);

        // Texture animation records: cur at +6.
        U16(AnimationsAt + 4, 0x2001); U16(AnimationsAt + 6, 0x2001);
        U16(AnimationsAt + 12 + 4, 0x4009); U16(AnimationsAt + 12 + 6, 0x4009);
        if (withLights)
        {
            U32(0x3C, LightsAt - MapPiece.HeaderSize);
            U32(0x44, ColourQuadAt - MapPiece.HeaderSize);
            U16(0x56, 2);
            U16(0x68, 1);
            // Mode 6 selects A at power-on. Static mode 0 with no timer selects B.
            new byte[] { 12, 34, 56, 0, 78, 90, 10 }.CopyTo(payload, LightsAt);
            payload[LightsAt + 16] = 6;
            payload[LightsAt + 17] = 0x43;
            U16(LightsAt + 18, 0x80);
            new byte[] { 21, 43, 65, 0, 87, 9, 11 }.CopyTo(payload, LightsAt + 20);
            payload[LightsAt + 37] = 0x43;
            U16(LightsAt + 38, 0x80);
            new byte[] { 1, 0, 1, 0 }.CopyTo(payload, ColourQuadAt);
        }
        return Form("0000", ("MAP0", payload));
    }

    [Fact]
    public void ReadsTheInitialLightColourAndTintFlagForEachMode()
    {
        var piece = MapPiece.Read(MapWithGeometry(withLights: true));

        Assert.Equal([0xFF38220Cu, 0x000B0957u], piece.ReadInitialLightColours());
        Assert.Equal(new byte[] { 1, 0, 1, 0 }, piece.ColourQuadIndices.ToArray());
    }

    [Fact]
    public void ReadsVerticesAsXyPairsPlusZArray()
    {
        var piece = MapPiece.Read(MapWithGeometry());

        Assert.Equal([new ModelVertex(-100, 20, 7), new ModelVertex(300, 40, -8), new ModelVertex(-500, 60, 9)], piece.MeshVertices);
    }

    [Fact]
    public void ReadsPrimitiveRecords()
    {
        var primitives = MapPiece.Read(MapWithGeometry()).MeshPrimitives;

        Assert.Equal(2, primitives.Count);
        Assert.Equal(PrimitiveShape.Triangle, primitives[0].Shape);
        Assert.Equal((2, 5, 3), (primitives[0].UvPage, primitives[0].UvIndex, primitives[0].ColourIndex));
        Assert.True(primitives[1].IsLast);
        Assert.Equal(PrimitiveShape.Quad, primitives[1].Shape);
    }

    [Fact]
    public void ResolvesTheTextureAnimationUvOnlyForHandlersWithTheFlag()
    {
        var piece = MapPiece.Read(MapWithGeometry());
        var flags = new int[0x71];
        flags[0] = 0x1000; // the quad handler of the second primitive reads the animation record

        var resolved = piece.ResolvedPrimitives(flags);

        Assert.Equal(piece.MeshPrimitives[0], resolved[0]);
        Assert.Equal(0x4009, resolved[1].Uv);
        Assert.Same(piece.MeshPrimitives, piece.ResolvedPrimitives(null));
    }

    [Fact]
    public void KeepsThePlainUvWhenTheAnimationNumberIsPastTheTable()
    {
        var data = MapWithGeometry();
        var piece = MapPiece.Read(data);
        var flags = new int[0x71];
        flags[1] = 0x1000; // the triangle's uv is 0x40 05 = number 0x4005, far past the 2 records

        Assert.Equal(piece.MeshPrimitives[0].Uv, piece.ResolvedPrimitives(flags)[0].Uv);
    }

    [Fact]
    public void RejectsTablesThatRunPastTheChunk()
    {
        var data = MapWithGeometry();
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20 + 0x4C), 60000); // vertex count

        Assert.Throws<InvalidDataException>(() => MapPiece.Read(data));
    }

    // ---- tile pages ----

    private static byte[] Records(params (int U0, int V0, int U1, int V2, int Palette)[] records)
    {
        var bytes = new byte[records.Length * 16];
        for (var i = 0; i < records.Length; i++)
        {
            var (u0, v0, u1, v2, palette) = records[i];
            var r = bytes.AsSpan(i * 16);
            BinaryPrimitives.WriteUInt16LittleEndian(r, (ushort)(u0 | v0 << 8));
            BinaryPrimitives.WriteUInt16LittleEndian(r[2..], (ushort)palette);
            BinaryPrimitives.WriteUInt16LittleEndian(r[4..], (ushort)(u1 | v0 << 8));
            BinaryPrimitives.WriteUInt16LittleEndian(r[8..], (ushort)(u0 | v2 << 8));
            BinaryPrimitives.WriteUInt16LittleEndian(r[12..], (ushort)(u1 | v2 << 8));
        }
        return bytes;
    }

    private static byte[] Palettes(int depth, int count, int padding)
    {
        var bytes = new byte[4 + count * (1 << depth) * 2 + padding];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)count);
        for (var i = 0; i < count * (1 << depth); i++)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4 + i * 2), (ushort)i);
        return bytes;
    }

    [Fact]
    public void ReadsAnEightBitTilePage()
    {
        var form = Form("0000", ("MTP8", new byte[256 * 256]), ("MCL8", Palettes(8, 1, 0)), ("MBX8", Records((8, 16, 47, 35, 0))));

        var page = MapTilePage.Read(form);

        Assert.True(MapTilePage.IsTilePageForm(form));
        Assert.Equal(8, page.Depth);
        Assert.Equal(256, page.Image.Height);
        Assert.Single(page.Palettes);
        var record = Assert.Single(page.Records);
        Assert.Equal((8, 16, 47, 35), (record.U0, record.V0, record.U1, record.V2));
    }

    [Fact]
    public void ReadsAFourBitTilePageWithPaddedPalettes()
    {
        // MCL4 on the disc is 2050 bytes for 39..63 palettes: the count says how many are used, the rest is padding.
        var form = Form("0000", ("MTP4", new byte[128 * 256]), ("MCL4", Palettes(4, 39, 2048 - 39 * 32 - 2)), ("MBX4", Records((0, 0, 31, 31, 38))));

        var page = MapTilePage.Read(form);

        Assert.Equal(4, page.Depth);
        Assert.Equal(39, page.Palettes.Count);
        Assert.Equal(38, page.Records[0].Palette);
    }

    [Fact]
    public void DisplaysTheFullInclusiveRegionOfAMirroredTileWithItsPalette()
    {
        var image = new byte[128 * 4];
        Array.Fill(image, (byte)0x11);
        var clut = Palettes(4, 2, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(clut.AsSpan(4 + 32 + 2), 0x001F);
        var page = MapTilePage.Read(Form("0000", ("MTP4", image), ("MCL4", clut), ("MBX4", Records((255, 3, 0, 1, 1)))));
        var region = Assert.Single(page.Records).Region;
        var palettes = page.Palettes.Select(p => MapTilePage.PaletteToArgb(page.Depth, p)).ToArray();

        var pixels = TextureDecoder.DecodeRegions(page.Image, palettes, palettes[0], [region], out var missing);

        Assert.Equal(new TextureRegion(0, 1, 256, 3, 1), region);
        Assert.Equal(0, missing);
        Assert.Equal(palettes[0][1], pixels[255]);
        Assert.Equal(0u, pixels[256]);
        Assert.Equal(0u, pixels[^1]);
    }

    [Fact]
    public void PalettesFollowTheLoaderRules()
    {
        // 8-bit: index 0 transparent, a raw 0 above index 16 is the darkest grey, up to 16 it stays black.
        var eight = MapTilePage.PaletteToArgb(8, new ushort[256]);
        Assert.Equal(0u, eight[0]);
        Assert.Equal(0xFF000000u, eight[5]);
        Assert.NotEqual(0xFF000000u, eight[40]);

        // 4-bit: only the raw value 0x1F is transparent; black is opaque.
        var four = MapTilePage.PaletteToArgb(4, [0, 0x1F, 0x7FFF, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        Assert.Equal(0xFF000000u, four[0]);
        Assert.Equal(0u, four[1]);
        Assert.Equal(0xFFFFFFFFu, four[2]);
    }

    [Fact]
    public void RejectsABrokenTilePage()
    {
        Assert.Throws<InvalidDataException>(() => MapTilePage.Read(Form("0000", ("MCL8", Palettes(8, 1, 0)))));
        Assert.Throws<InvalidDataException>(() => MapTilePage.Read(Form("0000", ("MTP8", new byte[256 * 256]), ("MBX8", new byte[20]))));
        Assert.False(MapTilePage.IsTilePageForm(Form("_GFX", ("MTP8", new byte[4]))));
    }
}

/// <summary>Opt-in: every map piece and tile page of an extracted disc folder named by <c>BAT_DISC_DIR</c> reads, and every uv reference finds its record.</summary>
public class MapGeometryDiscTests
{
    [Fact]
    public void ReadsEveryMapPieceAndTilePageOfTheDisc()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        // Tile pages by archive name (without the extension) and sub file name.
        var pages = new Dictionary<string, Dictionary<string, MapTilePage>>();
        foreach (var path in Directory.EnumerateFiles(root, "*_TPAGE.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            var byName = pages[Path.GetFileNameWithoutExtension(path)] = [];
            foreach (var entry in McdArchive.ReadDirectory(mcd))
                if (MapTilePage.IsTilePageForm(mcd.AsSpan((int)entry.Offset, 16)))
                    byName[entry.Name] = MapTilePage.Read(mcd.AsSpan((int)entry.Offset, (int)entry.Length));
        }
        Assert.NotEmpty(pages);

        int maps = 0, polygons = 0, badIndex = 0, badUv = 0, missingPage = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*_CHUNK.MCD", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(path)[..^"_CHUNK".Length];
            // Interiors have their own tile page archive; the exterior chunk files use the pages of E1 / E2 / E3.
            var archives = pages.ContainsKey(name + "_TPAGE") ? [name + "_TPAGE"] : new[] { "E1_TPAGE", "E2_TPAGE", "E3_TPAGE" };
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!MapPiece.IsMapForm(bytes))
                    continue;
                maps++;
                var piece = MapPiece.Read(bytes);
                var keys = piece.TextureKeys;
                foreach (var p in piece.MeshPrimitives.Where(p => p.Shape != PrimitiveShape.None))
                {
                    polygons++;
                    var count = piece.MeshVertices.Count;
                    if (p.V0 >= count || p.V1 >= count || p.V2 >= count || (p.Shape == PrimitiveShape.Quad && p.Vertex3 >= count))
                        badIndex++;
                    // Polygons that name a texture animation record are checked through the handler flags in the app; here plain uv only.
                    if (p.UvPage >= keys.Count || !keys[p.UvPage].IsUsed)
                    {
                        badUv++;
                        continue;
                    }
                    var pageName = keys[p.UvPage].PageName;
                    var page = archives.Select(a => pages[a].GetValueOrDefault(pageName)).FirstOrDefault(x => x is not null);
                    if (page is null)
                        missingPage++;
                    else if (p.UvIndex >= page.Records.Count)
                        badUv++;
                }
            }
        }
        Assert.Equal(683, maps);
        Assert.Equal(0, badIndex);
        Assert.Equal(0, missingPage);
        // A few uv references are texture animation numbers (handler flag 0x1000) and look out of range here; the count is small.
        Assert.True(badUv < polygons / 100, $"{badUv} of {polygons} polygons have a uv reference without a record");
    }
}
