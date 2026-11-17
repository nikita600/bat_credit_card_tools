using System.Buffers.Binary;
using BatTools.Formats.Containers;

namespace BatTools.Formats.Textures;

/// <summary>
/// Parsed id of a <c>_GFX</c> chunk: <c>&lt;kind&gt;&lt;depth&gt;&lt;set&gt;&lt;index&gt;</c>, e.g. <c>T8R1</c>
/// (see <c>docs/file_formats/textures.md</c> in the research repo).
/// </summary>
public readonly record struct TextureChunkId(char Kind, int Depth, char Set, char Index)
{
    /// <summary>Depth, set and index (<c>8R1</c>): the chunks of one page share it.</summary>
    public string PageKey => $"{Depth}{Set}{Index}";

    public override string ToString() => $"{Kind}{PageKey}";

    public static bool TryParse(string id, out TextureChunkId result)
    {
        result = default;
        if (id.Length != 4 || id[0] is not ('B' or 'T' or 'C') || id[1] is not ('4' or '8'))
            return false;
        result = new TextureChunkId(id[0], id[1] - '0', id[2], id[3]);
        return true;
    }
}

/// <summary><c>T</c> chunk: raw VRAM pixels, 256 pixels wide, 4 or 8 bits per pixel. Height follows from the size.</summary>
public sealed class TextureImage
{
    public const int Width = 256;

    public int Depth { get; }
    public int Height { get; }

    /// <summary>The chunk data as stored (row-major, <see cref="RowBytes"/> per row).</summary>
    public byte[] Pixels { get; }

    public int RowBytes => Width * Depth / 8;

    public TextureImage(int depth, byte[] pixels)
    {
        if (depth is not (4 or 8))
            throw new ArgumentOutOfRangeException(nameof(depth), depth, "Depth must be 4 or 8.");
        Depth = depth;
        Pixels = pixels;
        if (pixels.Length == 0 || pixels.Length % RowBytes != 0)
            throw new InvalidDataException($"T{depth} chunk: size 0x{pixels.Length:X} is not a whole number of 0x{RowBytes:X}-byte rows.");
        Height = pixels.Length / RowBytes;
    }

    /// <summary>Palette index of a pixel. 4 bpp: the low nibble is the left pixel (PS1 VRAM order).</summary>
    public int GetIndex(int x, int y)
    {
        if (Depth == 8)
            return Pixels[y * RowBytes + x];
        var b = Pixels[y * RowBytes + (x >> 1)];
        return (x & 1) == 0 ? b & 0x0F : b >> 4;
    }
}

/// <summary><c>C</c> chunk: <c>u32 count</c>, then <c>count</c> palettes of 16 (4 bpp) or 256 (8 bpp) BGR555 colours.</summary>
public sealed class TextureClut
{
    public int Depth { get; }

    /// <summary>The raw colours as stored, before the loader's transparency fix.</summary>
    public IReadOnlyList<ushort[]> Palettes { get; }

    public int ColoursPerPalette => 1 << Depth;

    private TextureClut(int depth, IReadOnlyList<ushort[]> palettes)
    {
        Depth = depth;
        Palettes = palettes;
    }

    public static TextureClut Read(int depth, ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            throw new InvalidDataException($"C{depth} chunk: 0x{data.Length:X} bytes, too short for the u32 count at 0x0.");
        var count = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var colours = 1 << depth;
        var expected = 4L + count * colours * 2L;
        if (expected != data.Length)
            throw new InvalidDataException($"C{depth} chunk: count {count} at 0x0 needs 0x{expected:X} bytes, chunk has 0x{data.Length:X}.");
        var palettes = new ushort[count][];
        for (var p = 0; p < count; p++)
        {
            var palette = palettes[p] = new ushort[colours];
            for (var i = 0; i < colours; i++)
                palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(4 + (p * colours + i) * 2)..]);
        }
        return new TextureClut(depth, palettes);
    }
}

/// <summary>One 6-byte record of a <c>B</c> chunk. Coordinates are pixels of the page.</summary>
public readonly record struct TextureBound(byte X, byte Y, byte Width, byte Height, byte Palette, byte Unused);

/// <summary>
/// <c>B</c> chunk: <c>s16 count</c>, then <c>count</c> records <c>{u8 x, y, w, h, palette, unused}</c>.
/// On the disc the chunk size is <c>2 + 6n</c> rounded up to a multiple of 4: with an even count two zero bytes follow
/// the records (60 of the 140 <c>B</c> chunks of the NTSC-U disc). They are kept as <paramref name="padding"/>.
/// </summary>
public static class TextureBounds
{
    public const int RecordSize = 6;

    public static IReadOnlyList<TextureBound> Read(int depth, ReadOnlySpan<byte> data) => Read(depth, data, out _);

    public static IReadOnlyList<TextureBound> Read(int depth, ReadOnlySpan<byte> data, out byte[] padding)
    {
        if (data.Length < 2)
            throw new InvalidDataException($"B{depth} chunk: 0x{data.Length:X} bytes, too short for the s16 count at 0x0.");
        var count = BinaryPrimitives.ReadInt16LittleEndian(data);
        var expected = 2 + count * RecordSize;
        var aligned = (expected + 3) & ~3;
        if (count < 0 || (data.Length != expected && data.Length != aligned))
            throw new InvalidDataException($"B{depth} chunk: count {count} at 0x0 needs 0x{expected:X} bytes (0x{aligned:X} aligned), chunk has 0x{data.Length:X}.");
        padding = data[expected..].ToArray();
        var records = new TextureBound[count];
        for (var i = 0; i < count; i++)
        {
            var r = data.Slice(2 + i * RecordSize, RecordSize);
            records[i] = new TextureBound(r[0], r[1], r[2], r[3], r[4], r[5]);
        }
        return records;
    }
}

/// <summary>The <c>B</c>, <c>T</c> and <c>C</c> chunks of one page (same depth, set and index). Any part may be missing.</summary>
public sealed record TexturePage(
    string Key,
    int Depth,
    char Set,
    char Index,
    TextureImage? Image,
    TextureClut? Clut,
    IReadOnlyList<TextureBound>? Bounds,
    byte[]? BoundsPadding = null);

/// <summary>Reader for <c>FORM _GFX</c>: groups the chunks into pages in the order their first chunk appears.</summary>
public static class TexturePageSet
{
    public const string SubType = "_GFX";

    public static bool IsTextureForm(ReadOnlySpan<byte> data) =>
        data.Length >= IffForm.HeaderSize && IffForm.IsForm(data) && data.Slice(8, 4).SequenceEqual("_GFX"u8);

    public static IReadOnlyList<TexturePage> Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"_GFX: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");

        var order = new List<string>();
        var parts = new Dictionary<string, (TextureChunkId Id, TextureImage? T, TextureClut? C, IReadOnlyList<TextureBound>? B, byte[]? Pad)>();
        foreach (var chunk in form.Chunks)
        {
            // Chunks the game's texture table does not match are skipped by the game too.
            if (!TextureChunkId.TryParse(chunk.Id, out var id))
                continue;
            var body = data.Slice(chunk.DataOffset, chunk.Size);
            if (!parts.TryGetValue(id.PageKey, out var page))
            {
                order.Add(id.PageKey);
                page = (id, null, null, null, null);
            }
            try
            {
                switch (id.Kind)
                {
                    case 'T': page.T = new TextureImage(id.Depth, body.ToArray()); break;
                    case 'C': page.C = TextureClut.Read(id.Depth, body); break;
                    case 'B': page.B = TextureBounds.Read(id.Depth, body, out var pad); page.Pad = pad; break;
                }
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException($"_GFX: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X}: {exception.Message}", exception);
            }
            parts[id.PageKey] = page;
        }
        return order.Select(key =>
        {
            var p = parts[key];
            return new TexturePage(key, p.Id.Depth, p.Id.Set, p.Id.Index, p.T, p.C, p.B, p.Pad);
        }).ToList();
    }
}
