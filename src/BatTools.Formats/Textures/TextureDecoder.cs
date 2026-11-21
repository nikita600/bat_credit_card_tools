namespace BatTools.Formats.Textures;

/// <summary>A rectangle of an indexed texture page and the palette to use for it.</summary>
public readonly record struct TextureRegion(int X, int Y, int Width, int Height, int Palette);

/// <summary>Turns texture pages into 32-bit pixels (<c>0xAARRGGBB</c>, straight alpha) for display.</summary>
public static class TextureDecoder
{
    /// <summary>
    /// PS1 BGR555 colour to ARGB with raw 0 transparent and every other value opaque (what the GPU does with a texel); for a whole
    /// palette use <see cref="PaletteToArgb"/>, which follows the loader (index 0 transparent, other blacks opaque).
    /// 5-bit channels are widened by repeating the top bits.
    /// </summary>
    public static uint ToArgb(ushort raw)
    {
        if (raw == 0)
            return 0;
        static uint Widen(int v) => (uint)((v << 3) | (v >> 2));
        return 0xFF000000u | Widen(raw & 0x1F) << 16 | Widen((raw >> 5) & 0x1F) << 8 | Widen((raw >> 10) & 0x1F);
    }

    /// <summary>PS1 BGR555 to opaque ARGB for direct-colour pictures: raw 0 is black, bit 15 (the STP bit) is ignored.</summary>
    public static uint ToOpaqueArgb(ushort raw)
    {
        static uint Widen(int v) => (uint)((v << 3) | (v >> 2));
        return 0xFF000000u | Widen(raw & 0x1F) << 16 | Widen((raw >> 5) & 0x1F) << 8 | Widen((raw >> 10) & 0x1F);
    }

    /// <summary>Greyscale ramp used when a page has no CLUT: index 0 transparent, others opaque.</summary>
    public static uint[] GreyRamp(int depth)
    {
        var count = 1 << depth;
        var ramp = new uint[count];
        for (var i = 1; i < count; i++)
        {
            var v = (uint)(i * 255 / (count - 1));
            ramp[i] = 0xFF000000u | v << 16 | v << 8 | v;
        }
        return ramp;
    }

    /// <summary>
    /// One palette as the game's CLUT loader leaves it (<c>Texture_CLUT_Handler</c>): colour index 0 is forced to 0 (transparent, whatever
    /// the file says); every other colour is opaque, and a black one (<c>0x0000</c>) becomes <c>0x0421</c>, the darkest visible grey.
    /// </summary>
    public static uint[] PaletteToArgb(ReadOnlySpan<ushort> palette)
    {
        var result = new uint[palette.Length];
        for (var i = 1; i < palette.Length; i++)
            result[i] = ToOpaqueArgb(palette[i] == 0 ? (ushort)0x0421 : palette[i]);
        return result;
    }

    /// <summary>The whole page through one palette.</summary>
    public static uint[] Decode(TextureImage image, ReadOnlySpan<uint> palette)
    {
        var pixels = new uint[TextureImage.Width * image.Height];
        Fill(image, palette, pixels, 0, 0, TextureImage.Width, image.Height);
        return pixels;
    }

    /// <summary>
    /// The page through <paramref name="basePalette"/>, then every bound rectangle again through the palette its record names
    /// (what the game uses when it draws that sprite). A record whose palette is not in <paramref name="palettes"/> is left
    /// in the base palette and counted in <paramref name="missingPalettes"/>.
    /// </summary>
    public static uint[] DecodeSprites(
        TextureImage image, IReadOnlyList<uint[]> palettes, ReadOnlySpan<uint> basePalette,
        IReadOnlyList<TextureBound> bounds, out int missingPalettes) =>
        DecodeRegions(image, palettes, basePalette,
            bounds.Select(b => new TextureRegion(b.X, b.Y, b.Width, b.Height, b.Palette)), out missingPalettes);

    /// <summary>Decodes a page and colours each region using its own palette.</summary>
    public static uint[] DecodeRegions(
        TextureImage image, IReadOnlyList<uint[]> palettes, ReadOnlySpan<uint> basePalette,
        IEnumerable<TextureRegion> bounds, out int missingPalettes)
    {
        var pixels = Decode(image, basePalette);
        missingPalettes = 0;
        foreach (var b in bounds)
        {
            if ((uint)b.Palette >= palettes.Count)
            {
                missingPalettes++;
                continue;
            }
            Fill(image, palettes[b.Palette], pixels, b.X, b.Y, b.Width, b.Height);
        }
        return pixels;
    }

    private static void Fill(TextureImage image, ReadOnlySpan<uint> palette, uint[] pixels, int x0, int y0, int width, int height)
    {
        var x1 = Math.Min(x0 + width, TextureImage.Width);
        var y1 = Math.Min(y0 + height, image.Height);
        for (var y = y0; y < y1; y++)
        for (var x = x0; x < x1; x++)
        {
            var index = image.GetIndex(x, y);
            pixels[y * TextureImage.Width + x] = index < palette.Length ? palette[index] : 0;
        }
    }
}
