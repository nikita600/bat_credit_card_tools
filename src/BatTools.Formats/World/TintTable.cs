namespace BatTools.Formats.World;

/// <summary>One colour factor of the table: <c>0x80</c> is neutral. <see cref="Pad"/> is the fourth byte, 0 on the disc.</summary>
public readonly record struct TintColour(byte R, byte G, byte B, byte Pad);

/// <summary>
/// The colour table <c>TINT</c> of a district archive: a one sector sub file whose first 0x80 bytes are 32 entries of
/// <c>{r, g, b, 0}</c> (see <c>docs/file_formats/world_grid.md</c> in the research repo). The rest is padding and is kept.
/// </summary>
public sealed class TintTable
{
    public const string FileName = "TINT";
    public const int EntrySize = 4;
    public const int EntryCount = 32;
    public const int TableSize = EntrySize * EntryCount;

    /// <summary>A cell word reaches only the first 16 entries (its colour index has 4 bits).</summary>
    public const int ReachableEntries = 16;

    private TintTable(TintColour[] colours, byte[] tail)
    {
        Colours = colours;
        Tail = tail;
    }

    public IReadOnlyList<TintColour> Colours { get; }

    /// <summary>Bytes after the table (padding up to the sector), kept unchanged.</summary>
    public byte[] Tail { get; }

    public static bool IsTintName(string name) => name.Equals(FileName, StringComparison.OrdinalIgnoreCase);

    public static TintTable Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < TableSize)
            throw new InvalidDataException($"TINT: {data.Length} bytes, at least 0x{TableSize:X} are required.");
        var colours = new TintColour[EntryCount];
        for (var i = 0; i < EntryCount; i++)
            colours[i] = new TintColour(data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]);
        return new TintTable(colours, data[TableSize..].ToArray());
    }

    /// <summary>Serialises the table and the tail; equals the bytes given to <see cref="Read"/>.</summary>
    public byte[] Write()
    {
        var result = new byte[TableSize + Tail.Length];
        for (var i = 0; i < EntryCount; i++)
        {
            var c = Colours[i];
            result[i * 4] = c.R;
            result[i * 4 + 1] = c.G;
            result[i * 4 + 2] = c.B;
            result[i * 4 + 3] = c.Pad;
        }
        Tail.CopyTo(result, TableSize);
        return result;
    }
}
