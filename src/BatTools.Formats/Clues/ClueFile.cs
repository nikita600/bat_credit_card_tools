using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace BatTools.Formats.Clues;

public enum ClueRecordKind
{
    Event,
    Group,
    Position,
}

/// <summary>
/// One 20-byte record <c>{u32 tag; u8 data[16]}</c> of <c>CLU1..3</c> (see <c>docs/file_formats/clue_records.md</c> in the
/// research repo). <see cref="Data"/> keeps all 16 bytes; the properties read the fields of the record kind.
/// </summary>
public sealed class ClueRecord(uint tag, byte[] data)
{
    public const int Size = 20;
    public const int DataSize = 16;
    public const uint EndTag = 0xFFFFFFFF;

    public uint Tag { get; } = tag;
    public byte[] Data { get; } = data;

    /// <summary>Bit 16 = group, bit 17 = position, neither = event.</summary>
    public ClueRecordKind Kind => (Tag & 0x10000) != 0 ? ClueRecordKind.Group : (Tag & 0x20000) != 0 ? ClueRecordKind.Position : ClueRecordKind.Event;

    /// <summary>Low halfword of the tag: index in the target table.</summary>
    public int Index => (int)(Tag & 0xFFFF);

    // Event record (14 bytes).
    public ushort EventFlags => U16(0x00);
    public int LeftPage => EventFlags & 7;
    public int Mode => (EventFlags >> 3) & 7;
    public int RightPage => (EventFlags >> 6) & 7;
    public int EventKind => (EventFlags >> 9) & 7;
    public byte Sub => Data[0x02];
    public byte Sel => Data[0x03];
    public byte B04 => Data[0x04];
    public byte Group => Data[0x05];
    public byte LeftArg => Data[0x06];
    public byte LeftTitle => Data[0x07];
    public byte RightArg => Data[0x08];
    public byte RightTitle => Data[0x09];
    public byte B0A => Data[0x0A];
    public byte B0B => Data[0x0B];
    public byte Cond => Data[0x0C];
    public byte Hi => Data[0x0D];

    // Group record (12 bytes).
    public ushort GroupData => U16(0x00);

    /// <summary>The four member slots: low byte = event index, 0xFF = empty.</summary>
    public IEnumerable<byte> Members => Enumerable.Range(0, 4).Select(i => Data[0x02 + i * 2]);

    public ushort GroupFlags => U16(0x0A);

    // Position record (4 bytes).
    public byte X => Data[0x00];
    public byte Y => Data[0x01];
    public ushort W => U16(0x02);

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(offset));
}

/// <summary>
/// A clue file <c>CLU1</c>, <c>CLU2</c> or <c>CLU3</c> of <c>CLUE.MCD</c>: records of 20 bytes ended by the tag
/// <c>0xFFFFFFFF</c>. The bytes after the end marker are left over, are not read by the game and are kept.
/// </summary>
public sealed partial class ClueFile
{
    private ClueFile(IReadOnlyList<ClueRecord> records, byte[] tail)
    {
        Records = records;
        Tail = tail;
    }

    public IReadOnlyList<ClueRecord> Records { get; }

    /// <summary>Bytes after the end marker.</summary>
    public byte[] Tail { get; }

    public IEnumerable<ClueRecord> OfKind(ClueRecordKind kind) => Records.Where(r => r.Kind == kind);

    public static bool IsClueName(string name) => NamePattern().IsMatch(name);

    public static ClueFile Read(ReadOnlySpan<byte> data)
    {
        var records = new List<ClueRecord>();
        var position = 0;
        while (true)
        {
            if (position + 4 > data.Length)
                throw new InvalidDataException($"CLU: no end tag 0xFFFFFFFF before the end of the data (0x{data.Length:X} bytes).");
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
            if (tag == ClueRecord.EndTag)
                break;
            if (position + ClueRecord.Size > data.Length)
                throw new InvalidDataException($"CLU: truncated record at offset 0x{position:X}.");
            records.Add(new ClueRecord(tag, data.Slice(position + 4, ClueRecord.DataSize).ToArray()));
            position += ClueRecord.Size;
        }
        return new ClueFile(records, data[(position + 4)..].ToArray());
    }

    /// <summary>Serialises the records, the end marker and the tail; equals the bytes given to <see cref="Read"/>.</summary>
    public byte[] Write()
    {
        var result = new byte[Records.Count * ClueRecord.Size + 4 + Tail.Length];
        for (var i = 0; i < Records.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * ClueRecord.Size), Records[i].Tag);
            Records[i].Data.CopyTo(result, i * ClueRecord.Size + 4);
        }
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(Records.Count * ClueRecord.Size), ClueRecord.EndTag);
        Tail.CopyTo(result, Records.Count * ClueRecord.Size + 4);
        return result;
    }

    [GeneratedRegex(@"^CLU\d$", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();
}
