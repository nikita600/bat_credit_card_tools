using System.Buffers.Binary;

namespace BatTools.Formats.Maps;

/// <summary>The inclusive range used by IsInMissionProgressWindow.</summary>
public readonly record struct SpawnProgressWindow(byte Start, ushort Length)
{
    public bool Contains(byte progress) => progress >= Start && progress <= Start + Length;
}

/// <summary>An enemy entry of MAP0. The index is the enemy number used in map scripts.</summary>
public sealed class MapEnemy(int index, ReadOnlyMemory<byte> raw)
{
    internal const int Size = 36;

    public int Index { get; } = index;
    public ReadOnlyMemory<byte> Raw { get; } = raw;
    public short X => BinaryPrimitives.ReadInt16LittleEndian(Raw.Span[4..]);
    public short Z => BinaryPrimitives.ReadInt16LittleEndian(Raw.Span[6..]);
    public int Yaw => ((0x30 - Raw.Span[0x0A]) & 0x1F) << 7;
    public byte Power => Raw.Span[9];
    public ushort Model => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x14..]);
    public ushort Flags => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x16..]);
    public ushort Type => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x1A..]);
    public bool Enabled => Power >= 0x80 || (Flags & 4) != 0;
    public SpawnProgressWindow ProgressWindow => new(Raw.Span[0x0B], BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x1C..]));
}

/// <summary>A pickup entry of MAP0. The index is the pickup number used in map scripts.</summary>
public sealed class MapPickup(int index, ReadOnlyMemory<byte> raw)
{
    internal const int Size = 20;

    public int Index { get; } = index;
    public ReadOnlyMemory<byte> Raw { get; } = raw;
    public ushort X => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[4..]);
    public ushort Z => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[6..]);
    public byte Behaviour => Raw.Span[9];
    public byte Power => Raw.Span[0x0A];
    public byte Flags => Raw.Span[0x0B];
    public int? CollectionScript => Raw.Span[0x0C] == 0xFF ? null : Raw.Span[0x0C];
    public byte Kind => Raw.Span[0x0F];
    public ushort Model => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x10..]);
    public ushort Amount => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x12..]);
    public bool Enabled => Power >= 0x80;
    public bool UnderCeiling => (Flags & 0x40) != 0;
    public SpawnProgressWindow ProgressWindow => new(Raw.Span[0x0D], Raw.Span[0x0E]);
}

/// <summary>A scripted 3D object record in MAP0.</summary>
public sealed class MapObject(int index, ReadOnlyMemory<byte> raw)
{
    internal const int Size = 28;

    public int Index { get; } = index;
    public ReadOnlyMemory<byte> Raw { get; } = raw;
    public ushort X => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[4..]);
    public ushort Z => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[6..]);
    public byte Kind => Raw.Span[8];
    public byte Flags => Raw.Span[9];
    public byte Behaviour => Raw.Span[10];
    public byte Script => Raw.Span[12];
    public byte ModelByte => Raw.Span[17];
    public int Yaw => ((0x30 - Raw.Span[18]) & 0x1F) << 7;
    public byte Power => Raw.Span[19];
    public bool InitiallyPowered => Power >= 0x80;
    public bool CreatedAtLowPower => (Flags & 4) != 0;
    public SpawnProgressWindow? ProgressWindow => Kind is 0x59 or 0x65 or 0x68 ? null : new(Raw.Span[0x14], Raw.Span[0x0B]);
    public ushort Energy => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[22..]);
    public int? Model => Kind switch
    {
        0x59 or 0x65 or 0x68 => null,
        0x58 => ModelByte,
        >= 0x5A and <= 0x63 => 0x1E0 + ModelByte,
        _ => 0xA0 + ModelByte,
    };
}

/// <summary>A moving platform or ceiling record in MAP0.</summary>
public sealed class MapLift(int index, ReadOnlyMemory<byte> raw)
{
    internal const int Size = 20;

    public int Index { get; } = index;
    public ReadOnlyMemory<byte> Raw { get; } = raw;
    public ushort X => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[4..]);
    public ushort Z => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[6..]);
    public ushort Lower => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[8..]);
    public ushort Upper => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[10..]);
    public byte Width => Raw.Span[12];
    public byte Depth => Raw.Span[13];
    public bool IsCeiling => (Raw.Span[15] & 0x20) != 0;
    public byte Power => Raw.Span[16];
    public bool InitiallyPowered => Power >= 0x80;
    public int? Model => Raw.Span[17] == 0xFF ? null : 0x160 + Raw.Span[17];
    public int StartHeight => Raw.Span[19] << 5;
}
