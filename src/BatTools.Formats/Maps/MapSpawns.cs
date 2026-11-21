using System.Buffers.Binary;

namespace BatTools.Formats.Maps;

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
    public byte Kind => Raw.Span[0x0F];
    public ushort Model => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x10..]);
    public ushort Amount => BinaryPrimitives.ReadUInt16LittleEndian(Raw.Span[0x12..]);
    public bool Enabled => Power >= 0x80;
    public bool UnderCeiling => (Flags & 0x40) != 0;
}
