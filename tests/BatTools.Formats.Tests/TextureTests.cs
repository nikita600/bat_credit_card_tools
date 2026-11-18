using System.Buffers.Binary;
using BatTools.Formats.Containers;
using BatTools.Formats.Textures;
using Xunit;

namespace BatTools.Formats.Tests;

public class PaletteLoaderRuleTests
{
    [Fact]
    public void OnlyColourIndexZeroIsTransparentAndOtherBlacksBecomeDarkGrey()
    {
        // Texture_CLUT_Handler: index 0 is forced to 0 whatever it holds; a black colour at another index becomes 0x0421.
        var palette = TextureDecoder.PaletteToArgb([0x7FFF, 0x0000, 0x0000, 0x001F]);

        Assert.Equal(0u, palette[0]);                                  // index 0: transparent although the file holds white
        Assert.Equal(TextureDecoder.ToOpaqueArgb(0x0421), palette[1]); // black: opaque near-black
        Assert.Equal(0xFF000000u, palette[1] & 0xFF000000u);
        Assert.NotEqual(0xFF000000u, palette[1]);                      // but not pure 0x000000
        Assert.Equal(palette[1], palette[2]);
        Assert.Equal(0xFFFF0000u, palette[3]);                         // red
    }
}

public class TexturePageSetTests
{
    [Fact]
    public void GroupsChunksByDepthSetAndIndex()
    {
        var form = IffFormTests.BuildForm("_GFX",
            ("B4X0", Bounds((1, 2, 3, 4, 1, 0))),
            ("T4X0", new byte[128 * 2]),
            ("C4X0", Clut(4, 2)),
            ("T8X1", new byte[256 * 3]),
            ("C8X1", Clut(8, 1)),
            ("ABCD", new byte[2]));

        var pages = TexturePageSet.Read(form);

        Assert.Equal(["4X0", "8X1"], pages.Select(p => p.Key));
        var p4 = pages[0];
        Assert.Equal((4, 'X', '0', 2, 2), (p4.Depth, p4.Set, p4.Index, p4.Image!.Height, p4.Clut!.Palettes.Count));
        Assert.Equal([new TextureBound(1, 2, 3, 4, 1, 0)], p4.Bounds);
        Assert.Equal(3, pages[1].Image!.Height);
        Assert.Null(pages[1].Bounds);
    }

    [Fact]
    public void ReportsAClutWhoseCountDoesNotFit()
    {
        var clut = Clut(4, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(clut, 3);
        var form = IffFormTests.BuildForm("_GFX", ("C4X0", clut));

        var error = Assert.Throws<InvalidDataException>(() => TexturePageSet.Read(form));
        Assert.Contains("C4X0", error.Message);
        Assert.Contains("count 3", error.Message);
    }

    [Fact]
    public void KeepsTheAlignmentBytesOfBounds()
    {
        var two = Bounds((1, 1, 1, 1, 0, 0), (2, 2, 2, 2, 0, 0)).Concat(new byte[2]).ToArray(); // 14 -> 16

        Assert.Equal(2, TextureBounds.Read(4, two, out var padding).Count);
        Assert.Equal(new byte[2], padding);
        Assert.Throws<InvalidDataException>(() => TextureBounds.Read(4, two.Concat(new byte[4]).ToArray()));
    }

    [Fact]
    public void RejectsAnImageOfPartRows() =>
        Assert.Throws<InvalidDataException>(() => new TextureImage(8, new byte[300]));

    [Fact]
    public void RecognisesOnlyTextureForms()
    {
        Assert.True(TexturePageSet.IsTextureForm(IffFormTests.BuildForm("_GFX")));
        Assert.False(TexturePageSet.IsTextureForm(IffFormTests.BuildForm("MODL")));
    }

    internal static byte[] Bounds(params (byte X, byte Y, byte W, byte H, byte Palette, byte Unused)[] records)
    {
        var data = new byte[2 + records.Length * TextureBounds.RecordSize];
        BinaryPrimitives.WriteInt16LittleEndian(data, (short)records.Length);
        for (var i = 0; i < records.Length; i++)
        {
            var r = records[i];
            new[] { r.X, r.Y, r.W, r.H, r.Palette, r.Unused }.CopyTo(data, 2 + i * TextureBounds.RecordSize);
        }
        return data;
    }

    /// <summary>Palette p, colour i = p * 0x100 + i (non-zero except the very first).</summary>
    internal static byte[] Clut(int depth, int count)
    {
        var colours = 1 << depth;
        var data = new byte[4 + count * colours * 2];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)count);
        for (var p = 0; p < count; p++)
        for (var i = 0; i < colours; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4 + (p * colours + i) * 2), (ushort)(p * 0x100 + i));
        return data;
    }
}

public class TextureDecoderTests
{
    [Theory]
    [InlineData((ushort)0x0000, 0x00000000u)] // transparent
    [InlineData((ushort)0x8000, 0xFF000000u)] // black with STP: opaque black
    [InlineData((ushort)0x001F, 0xFFFF0000u)] // red is the low field
    [InlineData((ushort)0x03E0, 0xFF00FF00u)]
    [InlineData((ushort)0x7C00, 0xFF0000FFu)]
    [InlineData((ushort)0x0421, 0xFF080808u)] // 1 widens to 8
    public void ConvertsBgr555(ushort raw, uint argb) => Assert.Equal(argb, TextureDecoder.ToArgb(raw));

    [Fact]
    public void Reads4BitPixelsLowNibbleFirst()
    {
        var pixels = new byte[128];
        pixels[0] = 0x21;
        var image = new TextureImage(4, pixels);

        Assert.Equal((1, 2, 0), (image.GetIndex(0, 0), image.GetIndex(1, 0), image.GetIndex(2, 0)));
    }

    [Fact]
    public void DrawsEachSpriteWithItsOwnPalette()
    {
        var pixels = new byte[256 * 2];
        pixels.AsSpan().Fill(5);
        var image = new TextureImage(8, pixels);
        uint[] p0 = [.. Enumerable.Range(0, 256).Select(i => (uint)i)];
        uint[] p1 = [.. Enumerable.Range(0, 256).Select(i => 0x1000u + (uint)i)];

        var result = TextureDecoder.DecodeSprites(image, [p0, p1], p0,
            [new TextureBound(1, 1, 2, 1, 1, 0), new TextureBound(0, 0, 1, 1, 9, 0)], out var missing);

        Assert.Equal(1, missing);
        Assert.Equal((5u, 5u, 0x1005u, 0x1005u, 5u), (result[0], result[256], result[257], result[258], result[259]));
    }
}

/// <summary>Opt-in: reads every <c>FORM _GFX</c> in the MCDs of an extracted disc folder named by <c>BAT_DISC_DIR</c>.</summary>
public class TextureDiscTests
{
    [Fact]
    public void ReadsEveryTextureFormOfTheDisc()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var forms = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.MCD", SearchOption.AllDirectories))
        {
            var mcd = File.ReadAllBytes(path);
            foreach (var entry in McdArchive.ReadDirectory(mcd))
            {
                var bytes = mcd.AsSpan((int)entry.Offset, (int)entry.Length);
                if (!TexturePageSet.IsTextureForm(bytes))
                    continue;
                forms++;
                foreach (var page in TexturePageSet.Read(bytes))
                {
                    var where = $"{Path.GetFileName(path)}/{entry.Name} page {page.Key}";
                    Assert.True(page.Image is not null && page.Clut is not null && page.Bounds is not null, $"{where}: B, T and C expected");
                    Assert.All(page.Bounds!, b => Assert.True(b.X + b.Width <= 256 && b.Y + b.Height <= 256, where));
                }
            }
        }
        // textures.md: 36 forms on the NTSC-U disc.
        Assert.Equal(36, forms);
    }
}
