using System.Buffers.Binary;
using System.Text.RegularExpressions;

namespace BatTools.Formats.Demos;

/// <summary>
/// One entry of a demo: the pad word (active low, <c>0xFFFF</c> = nothing pressed) held for <see cref="Count"/> frames.
/// Unused entries are <c>{0xFFFF, 0}</c>.
/// </summary>
public readonly record struct DemoEntry(ushort Buttons, ushort Count);

/// <summary>
/// Recorded pad input of the attract mode: <c>MISC/DEMOn.BIN</c>, 256 entries of 4 bytes
/// (see <c>docs/file_formats/misc_forms_and_raw.md</c> in the research repo). Every byte is kept by <see cref="Entries"/>.
/// </summary>
public sealed partial class DemoRecording
{
    public const int EntryCount = 256;
    public const int EntrySize = 4;
    public const int FileSize = EntryCount * EntrySize;

    private DemoRecording(DemoEntry[] entries) => Entries = entries;

    public IReadOnlyList<DemoEntry> Entries { get; }

    /// <summary>Entries the recording filled (frame count not zero); entry 0, the leading run, is one of them.</summary>
    public int UsedEntries => Entries.Count(e => e.Count != 0);

    /// <summary>Number of frames of the whole recording.</summary>
    public int TotalFrames => Entries.Sum(e => (int)e.Count);

    public static bool IsDemoName(string name) => NamePattern().IsMatch(name);

    public static DemoRecording Read(ReadOnlySpan<byte> data)
    {
        if (data.Length != FileSize)
            throw new InvalidDataException($"DEMO: {data.Length} bytes, expected {FileSize}.");
        var entries = new DemoEntry[EntryCount];
        for (var i = 0; i < EntryCount; i++)
        {
            var entry = data[(i * EntrySize)..];
            entries[i] = new DemoEntry(BinaryPrimitives.ReadUInt16LittleEndian(entry), BinaryPrimitives.ReadUInt16LittleEndian(entry[2..]));
        }
        return new DemoRecording(entries);
    }

    /// <summary>Serialises the entries; equals the bytes given to <see cref="Read"/>.</summary>
    public byte[] Write()
    {
        var result = new byte[FileSize];
        for (var i = 0; i < EntryCount; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * EntrySize), Entries[i].Buttons);
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * EntrySize + 2), Entries[i].Count);
        }
        return result;
    }

    [GeneratedRegex(@"^DEMO\d{1,2}E?\.BIN$", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();
}
