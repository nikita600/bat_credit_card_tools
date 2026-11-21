using System.Buffers.Binary;
using BatTools.Formats.Containers;
using BatTools.Formats.Textures;

namespace BatTools.Formats.Maps;

/// <summary>
/// One 16-byte <c>MBX</c> record: the uv table entry of a map polygon (<c>uv0, clut, uv1, tpage, uv2, -, uv3, -</c> as halfwords, <c>u</c> the
/// low byte, <c>v</c> the high byte). The game fills <c>clut</c> and <c>tpage</c> at load time; in the file <c>clut</c> is the palette number of
/// a 4-bit page (0 for an 8-bit page). Corner coordinates are pixels of the tile page and the last pixel is included: a box
/// <c>u0..u1</c> by <c>v0..v2</c>. The raw bytes are kept.
/// </summary>
public sealed class MapUvRecord(byte[] raw)
{
    public const int Size = 16;

    public byte[] Raw { get; } = raw;

    public int U0 => Raw[0];
    public int V0 => Raw[1];
    public int U1 => Raw[4];
    public int V1 => Raw[5];
    public int U2 => Raw[8];
    public int V2 => Raw[9];
    public int U3 => Raw[12];
    public int V3 => Raw[13];

    /// <summary>Palette number of a 4-bit page (halfword at +2); 0 in every record of an 8-bit page.</summary>
    public int Palette => BinaryPrimitives.ReadUInt16LittleEndian(Raw.AsSpan(2));

    /// <summary>The record's inclusive rectangle on the source page, regardless of mirror direction.</summary>
    public TextureRegion Region => new(Math.Min(U0, U1), Math.Min(V0, V2), Math.Abs(U1 - U0) + 1, Math.Abs(V2 - V0) + 1, Palette);
}

/// <summary>
/// A map tile page <c>FORM 0000</c> of <c>*_TPAGE.MCD</c>: <c>MTP8</c>/<c>MTP4</c> (256 x 256 pixels, 8 or 4 bits), <c>MCL8</c>/<c>MCL4</c>
/// (palettes) and <c>MBX8</c>/<c>MBX4</c> (uv records), see <c>docs/file_formats/maps_and_levels.md</c> in the research repo.
/// </summary>
public sealed class MapTilePage
{
    public const string SubType = "0000";

    private MapTilePage(int depth, TextureImage image, IReadOnlyList<ushort[]> palettes, IReadOnlyList<MapUvRecord> records)
    {
        Depth = depth;
        Image = image;
        Palettes = palettes;
        Records = records;
    }

    public int Depth { get; }
    public TextureImage Image { get; }

    /// <summary>
    /// The raw colours of the palettes: 8-bit pages have one or two of 256 (only the first is used by the records), 4-bit pages up to 64
    /// of 16. The chunk may carry padding after <c>count</c> palettes; it is not part of the palettes.
    /// </summary>
    public IReadOnlyList<ushort[]> Palettes { get; }

    public IReadOnlyList<MapUvRecord> Records { get; }

    public static bool IsTilePageForm(ReadOnlySpan<byte> header) =>
        header.Length >= 16 && IffForm.IsForm(header) && header.Slice(8, 4).SequenceEqual("0000"u8) &&
        header.Slice(12, 3).SequenceEqual("MTP"u8);

    public static MapTilePage Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"Tile page: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");
        var image = form.Chunks.FirstOrDefault(c => c.Id.StartsWith("MTP", StringComparison.Ordinal))
            ?? throw new InvalidDataException("Tile page: the form has no 'MTP4' / 'MTP8' chunk.");
        var depth = image.Id[3] switch
        {
            '8' => 8,
            '4' => 4,
            _ => throw new InvalidDataException($"Tile page: chunk '{image.Id}' is neither MTP4 nor MTP8."),
        };
        var palettes = new List<ushort[]>();
        var records = new List<MapUvRecord>();
        foreach (var chunk in form.Chunks)
        {
            var body = data.Slice(chunk.DataOffset, chunk.Size);
            if (chunk.Id == $"MCL{depth}")
            {
                palettes.AddRange(ReadPalettes(depth, body));
            }
            else if (chunk.Id == $"MBX{depth}")
            {
                if (body.Length % MapUvRecord.Size != 0)
                    throw new InvalidDataException($"Tile page: '{chunk.Id}' has {body.Length} bytes, not a multiple of {MapUvRecord.Size}.");
                for (var i = 0; i < body.Length; i += MapUvRecord.Size)
                    records.Add(new MapUvRecord(body.Slice(i, MapUvRecord.Size).ToArray()));
            }
        }
        return new MapTilePage(depth, new TextureImage(depth, data.Slice(image.DataOffset, image.Size).ToArray()), palettes, records);
    }

    private static List<ushort[]> ReadPalettes(int depth, ReadOnlySpan<byte> body)
    {
        if (body.Length < 4)
            throw new InvalidDataException($"Tile page: palette chunk of {body.Length} bytes is too short for its count.");
        var colours = 1 << depth;
        var count = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(body), (uint)((body.Length - 4) / (colours * 2)));
        var result = new List<ushort[]>(count);
        for (var p = 0; p < count; p++)
        {
            var palette = new ushort[colours];
            for (var i = 0; i < colours; i++)
                palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(body[(4 + (p * colours + i) * 2)..]);
            result.Add(palette);
        }
        return result;
    }

    /// <summary>
    /// A palette as the game's loader leaves it. 8-bit (<c>MCL8</c>): colour 0 transparent, every other colour opaque (a raw 0 above
    /// index 16 becomes <c>0x0421</c>, one up to 16 stays black). 4-bit (<c>MCL4</c>): only the raw value <c>0x001F</c> is transparent,
    /// every other colour opaque including black.
    /// </summary>
    public static uint[] PaletteToArgb(int depth, ReadOnlySpan<ushort> palette)
    {
        var result = new uint[palette.Length];
        for (var i = 0; i < palette.Length; i++)
        {
            var raw = palette[i];
            if (depth == 8)
                result[i] = i == 0 ? 0 : TextureDecoder.ToOpaqueArgb(raw == 0 && i > 16 ? (ushort)0x0421 : raw);
            else
                result[i] = raw == 0x1F ? 0 : TextureDecoder.ToOpaqueArgb(raw);
        }
        return result;
    }
}
