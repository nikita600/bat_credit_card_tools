using System.Buffers.Binary;
using BatTools.Formats.Containers;

namespace BatTools.Formats.Levels;

/// <summary>A texture record of a level: VRAM position, bits per pixel (4 or 8, 0 = unused) and the texture set (0xFF = a tile page context).</summary>
public readonly record struct LevelTextureRecord(ushort X, ushort Y, ushort Type, ushort Kind);

/// <summary>A pair of the view table: angle and scale; the last pair has a negative angle.</summary>
public readonly record struct ViewPair(short Angle, short Scale);

/// <summary>
/// One level record (chunk <c>LDnn</c>, 0x154 bytes; see <c>docs/file_formats/level_data.md</c> in the research repo).
/// <see cref="Raw"/> holds every byte, the properties read from it.
/// </summary>
public sealed class LevelRecord(int level, string chunkId, int chunkOffset, byte[] raw)
{
    public const int Size = 0x154;
    public const ushort NoFile = 0xFFFF;
    public const int ChunkFileCount = 6;
    public const int TextureRecordCount = 16;
    public const int ViewTableOffset = 0xD4;
    public const int ViewTableMaxPairs = 32;

    /// <summary>Level number: the decimal number in the chunk name.</summary>
    public int Level { get; } = level;

    public string ChunkId { get; } = chunkId;

    /// <summary>Offset of the chunk data inside the file.</summary>
    public int DataOffset { get; } = chunkOffset;

    public byte[] Raw { get; } = raw;

    public uint Flags => U32(0x00);
    public uint StartX => U32(0x04);
    public uint StartZ => U32(0x08);
    public ushort StartYaw => U16(0x0C);
    public uint TpageFile => U32(0x10);
    public uint MainFile => U32(0x2C);
    public uint MaxChunk => U32(0x30);
    public uint MaxBody => U32(0x34);
    public ushort Objects => U16(0x38);
    public ushort Units => U16(0x3A);
    public ushort TpageContexts => U16(0x3C);
    public ushort TexturesKind1 => U16(0x3E);
    public ushort TexturesKind4 => U16(0x40);
    public ushort TexturesKind3 => U16(0x42);
    public ushort TexturesKind9 => U16(0x44);
    public ushort Music => U16(0x46);
    public ushort LoadingA => U16(0x48);
    public ushort LoadingB => U16(0x4A);
    public ushort FogNear => U16(0xCC);
    public ushort FogFar => U16(0xCE);
    public ushort View => U16(0xD0);

    public uint ChunkFile(int index) => U32(0x14 + index * 4);

    public LevelTextureRecord TextureRecord(int index) =>
        new(U16(0x4C + index * 8), U16(0x4C + index * 8 + 2), U16(0x4C + index * 8 + 4), U16(0x4C + index * 8 + 6));

    /// <summary>The view table up to and including the pair with a negative angle; trailing zero pairs are not returned.</summary>
    public IReadOnlyList<ViewPair> ViewTable()
    {
        var pairs = new List<ViewPair>();
        for (var i = 0; i < ViewTableMaxPairs; i++)
        {
            var pair = new ViewPair((short)U16(ViewTableOffset + i * 4), (short)U16(ViewTableOffset + i * 4 + 2));
            if (pair is { Angle: 0, Scale: 0 })
                break;
            pairs.Add(pair);
            if (pair.Angle < 0)
                break;
        }
        return pairs;
    }

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(Raw.AsSpan(offset));
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(offset));
}

/// <summary>
/// The level descriptor file <c>SECT0/LEVDATA.BND</c>: a FORM <c>LEVL</c> with a chunk <c>LD00..LD32</c> per level.
/// The source bytes are kept, so <see cref="Write"/> reproduces the file.
/// </summary>
public sealed class LevelDescriptors
{
    public const string SubType = "LEVL";

    private readonly byte[] _source;

    private LevelDescriptors(byte[] source, IReadOnlyList<LevelRecord> levels)
    {
        _source = source;
        Levels = levels;
    }

    public IReadOnlyList<LevelRecord> Levels { get; }

    /// <summary>True for <c>FORM</c> with the subtype <c>LEVL</c> (the first 12 bytes are enough).</summary>
    public static bool IsLevelForm(ReadOnlySpan<byte> data) =>
        data.Length >= IffForm.HeaderSize && IffForm.IsForm(data) && data.Slice(8, 4).SequenceEqual("LEVL"u8);

    public static LevelDescriptors Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"LEVL: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");
        var levels = new List<LevelRecord>();
        foreach (var chunk in form.Chunks)
        {
            if (chunk.Id.Length != 4 || !chunk.Id.StartsWith("LD", StringComparison.Ordinal) ||
                !int.TryParse(chunk.Id.AsSpan(2), out var level))
                throw new InvalidDataException($"LEVL: unexpected chunk '{chunk.Id}' at offset 0x{chunk.Offset:X}.");
            if (chunk.Size != LevelRecord.Size)
                throw new InvalidDataException(
                    $"LEVL: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X} has size 0x{chunk.Size:X}, expected 0x{LevelRecord.Size:X}.");
            levels.Add(new LevelRecord(level, chunk.Id, chunk.DataOffset, data.Slice(chunk.DataOffset, chunk.Size).ToArray()));
        }
        return new LevelDescriptors(data.ToArray(), levels);
    }

    /// <summary>The file with the (possibly edited) record bytes; equals the input of <see cref="Read"/> when nothing changed.</summary>
    public byte[] Write()
    {
        var result = (byte[])_source.Clone();
        foreach (var level in Levels)
            level.Raw.CopyTo(result, level.DataOffset);
        return result;
    }
}
