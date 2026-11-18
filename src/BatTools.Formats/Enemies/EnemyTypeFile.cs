using System.Buffers.Binary;

namespace BatTools.Formats.Enemies;

/// <summary>One pair of a weighted action table: the next action and the cumulative limit (1..255) it is chosen up to.</summary>
public readonly record struct ActionChoice(byte Action, byte Limit);

/// <summary>A weighted action table of an enemy type (<c>func_800C303C</c>): id 0x1D..0x28 at a fixed offset in the record.</summary>
public sealed record ActionTable(int Id, int Offset, int Pairs);

/// <summary>
/// One 210 byte record of <c>NMES</c> (see <c>docs/file_formats/map_records.md</c> in the research repo).
/// <see cref="Raw"/> keeps every byte, so a write reproduces the file.
/// </summary>
public sealed class EnemyTypeRecord(int index, byte[] raw)
{
    public const int AnimationOffset = 0x8C;
    public const int AnimationCount = 35;

    public int Index { get; } = index;
    public byte[] Raw { get; } = raw;

    /// <summary>Four bytes at +0x00, probably an RGB colour factor <b>[guess]</b>; not read by the game code.</summary>
    public ReadOnlySpan<byte> Tint => Raw.AsSpan(0, 4);

    /// <summary>Animation number by action slot; -1 means the overlay default.</summary>
    public short Animation(int slot) =>
        BinaryPrimitives.ReadInt16LittleEndian(Raw.AsSpan(AnimationOffset + slot * 2));

    public IEnumerable<ActionChoice> Choices(ActionTable table)
    {
        for (var i = 0; i < table.Pairs; i++)
            yield return new ActionChoice(Raw[table.Offset + i * 2], Raw[table.Offset + i * 2 + 1]);
    }
}

/// <summary>The enemy type file: 48 records of 210 bytes (the first 47 are filled) in the raw sub file <c>NMES</c> of <c>INGAME.MCD</c>.</summary>
public sealed class EnemyTypeFile
{
    public const string FileName = "NMES";
    public const int RecordSize = 210;
    public const int RecordCount = 48;
    public const int MinimumSize = RecordSize * RecordCount;

    /// <summary>The twelve weighted action tables, contiguous from +0x04 to +0x8C.</summary>
    public static IReadOnlyList<ActionTable> Tables { get; } = BuildTables();

    private EnemyTypeFile(IReadOnlyList<EnemyTypeRecord> records, byte[] tail)
    {
        Records = records;
        Tail = tail;
    }

    public IReadOnlyList<EnemyTypeRecord> Records { get; }

    /// <summary>Bytes after the last record (160 unused bytes on the disc), kept unchanged.</summary>
    public byte[] Tail { get; }

    public static bool IsEnemyTypeName(string name) => name.Equals(FileName, StringComparison.OrdinalIgnoreCase);

    public static EnemyTypeFile Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < MinimumSize)
            throw new InvalidDataException($"NMES: {data.Length} bytes, at least {MinimumSize} (48 x 210) are required.");
        var records = new EnemyTypeRecord[RecordCount];
        for (var i = 0; i < RecordCount; i++)
            records[i] = new EnemyTypeRecord(i, data.Slice(i * RecordSize, RecordSize).ToArray());
        return new EnemyTypeFile(records, data[MinimumSize..].ToArray());
    }

    /// <summary>Serialises the records and the tail; equals the bytes given to <see cref="Read"/>.</summary>
    public byte[] Write()
    {
        var result = new byte[MinimumSize + Tail.Length];
        foreach (var record in Records)
            record.Raw.CopyTo(result, record.Index * RecordSize);
        Tail.CopyTo(result, MinimumSize);
        return result;
    }

    private static ActionTable[] BuildTables()
    {
        int[] pairs = [4, 9, 8, 8, 7, 6, 4, 6, 6, 3, 3, 4]; // ids 0x1D..0x28
        var tables = new ActionTable[pairs.Length];
        var offset = 0x04;
        for (var i = 0; i < pairs.Length; i++)
        {
            tables[i] = new ActionTable(0x1D + i, offset, pairs[i]);
            offset += pairs[i] * 2;
        }
        return tables;
    }
}
