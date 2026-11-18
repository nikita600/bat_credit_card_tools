using System.Buffers.Binary;

namespace BatTools.Formats.Vehicles;

/// <summary>
/// One record of the vehicle table <c>VCFG</c> (see <c>docs/file_formats/misc_forms_and_raw.md</c> in the research repo).
/// Field names follow that document; <see cref="Raw"/> keeps all 32 bytes so a write reproduces the file.
/// </summary>
public sealed class VehicleRecord(int index, byte[] raw)
{
    public int Index { get; } = index;
    public byte[] Raw { get; } = raw;

    public uint F00 => BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(0x00));
    public uint F04 => BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(0x04));
    public ushort F08 => U16(0x08);
    public ushort F0A => U16(0x0A);
    public ushort F0C => U16(0x0C);

    /// <summary>Model number of the vehicle; 0 in records 0-5 (the player's vehicles, the model comes from the character).</summary>
    public ushort Model => U16(0x0E);

    public short SpeedA => (short)U16(0x10);

    /// <summary>Top speed (the game scales it: <c>((value &lt;&lt; 9) / 20) &lt;&lt; 12</c>).</summary>
    public short SpeedB => (short)U16(0x12);

    public ushort F14 => U16(0x14);
    public ushort F16 => U16(0x16);
    public ushort F18 => U16(0x18);
    public ushort F1A => U16(0x1A);
    public ushort F1C => U16(0x1C);

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Raw.AsSpan(offset));
}

/// <summary>The vehicle table: 20 records of 32 bytes in a one-sector sub file <c>VCFG</c> of <c>INGAME.MCD</c>.</summary>
public sealed class VehicleTable
{
    public const string FileName = "VCFG";
    public const int RecordSize = 32;
    public const int RecordCount = 20;

    /// <summary>The game requires at least this many bytes (<c>VehicleHandler</c>); the rest of the sector is zero.</summary>
    public const int MinimumSize = RecordSize * RecordCount;

    private VehicleTable(IReadOnlyList<VehicleRecord> records, byte[] tail)
    {
        Records = records;
        Tail = tail;
    }

    public IReadOnlyList<VehicleRecord> Records { get; }

    /// <summary>Bytes after the last record, kept unchanged.</summary>
    public byte[] Tail { get; }

    public static bool IsVehicleTableName(string name) => name.Equals(FileName, StringComparison.OrdinalIgnoreCase);

    public static VehicleTable Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < MinimumSize)
            throw new InvalidDataException($"VCFG: {data.Length} bytes, at least 0x{MinimumSize:X} are required.");
        var records = new VehicleRecord[RecordCount];
        for (var i = 0; i < RecordCount; i++)
            records[i] = new VehicleRecord(i, data.Slice(i * RecordSize, RecordSize).ToArray());
        return new VehicleTable(records, data[MinimumSize..].ToArray());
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
}
