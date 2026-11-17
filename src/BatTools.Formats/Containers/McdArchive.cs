using System.Buffers.Binary;

namespace BatTools.Formats.Containers;

/// <summary>One used slot of an MCD directory (see <c>docs/file_formats/mcd_archive.md</c> in the research repo).</summary>
/// <param name="Slot">Slot index in the 0x100-entry hash table.</param>
/// <param name="Sectors">Length of the sub file in sectors.</param>
/// <param name="StartSector">First sector, counted from the start of the MCD file.</param>
/// <param name="RawName">The 4 name bytes as stored.</param>
public sealed record McdEntry(int Slot, ushort Sectors, ushort StartSector, byte[] RawName)
{
    public long Offset => (long)StartSector * McdArchive.SectorSize;
    public long Length => (long)Sectors * McdArchive.SectorSize;

    /// <summary>Name for display: printable ASCII kept, other bytes shown as <c>\xNN</c>.</summary>
    public string Name => string.Concat(RawName.Select(b => b is >= 0x20 and < 0x7F ? ((char)b).ToString() : $"\\x{b:X2}"));
}

/// <summary>MCD archive: sector 0 is a directory of 0x100 slots of 8 bytes, sub files follow in whole sectors.</summary>
public static class McdArchive
{
    public const int SectorSize = 0x800;
    public const int SlotCount = 0x100;
    public const int EntrySize = 8;

    /// <summary>Returns the non-empty slots in slot order.</summary>
    public static IReadOnlyList<McdEntry> ReadDirectory(ReadOnlySpan<byte> directory)
    {
        if (directory.Length < SlotCount * EntrySize)
            throw new InvalidDataException($"MCD directory: expected 0x{SlotCount * EntrySize:X} bytes, got 0x{directory.Length:X}.");

        var entries = new List<McdEntry>();
        for (var slot = 0; slot < SlotCount; slot++)
        {
            var raw = directory.Slice(slot * EntrySize, EntrySize);
            if (!raw.ContainsAnyExcept((byte)0))
                continue;
            entries.Add(new McdEntry(
                slot,
                BinaryPrimitives.ReadUInt16LittleEndian(raw),
                BinaryPrimitives.ReadUInt16LittleEndian(raw[2..]),
                raw.Slice(4, 4).ToArray()));
        }
        return entries;
    }
}
