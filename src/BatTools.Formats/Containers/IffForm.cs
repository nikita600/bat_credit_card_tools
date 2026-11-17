using System.Buffers.Binary;
using System.Text;

namespace BatTools.Formats.Containers;

/// <summary>A chunk of a FORM. <see cref="Offset"/> is the position of the 8-byte chunk header inside the form bytes.</summary>
public sealed record IffChunk(string Id, int Offset, int Size)
{
    public int DataOffset => Offset + 8;
}

/// <summary>
/// IFF container (see <c>docs/file_formats/iff_container.md</c> in the research repo):
/// <c>"FORM"</c>, u32 BE size (bytes after the field, subtype included), 4-char subtype, then chunks
/// <c>{id[4], u32 BE size, data, pad to even}</c>.
/// </summary>
public sealed class IffForm
{
    public const int HeaderSize = 12;

    public string SubType { get; }

    /// <summary>The size field: bytes after it, the subtype included.</summary>
    public int Size { get; }

    public IReadOnlyList<IffChunk> Chunks { get; }

    private IffForm(string subType, int size, IReadOnlyList<IffChunk> chunks)
    {
        SubType = subType;
        Size = size;
        Chunks = chunks;
    }

    public static bool IsForm(ReadOnlySpan<byte> data) => data.Length >= 4 && data[..4].SequenceEqual("FORM"u8);

    public static IffForm Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || !IsForm(data))
            throw new InvalidDataException("IFF: no 'FORM' header at offset 0x0.");
        var size = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
        var end = 8L + size;
        if (size < 4 || end > data.Length)
            throw new InvalidDataException($"IFF: form size 0x{size:X} at offset 0x4 runs past the data (0x{data.Length:X} bytes).");
        var subType = Encoding.ASCII.GetString(data.Slice(8, 4));

        var chunks = new List<IffChunk>();
        var position = HeaderSize;
        while (position < end)
        {
            if (position + 8 > end)
                throw new InvalidDataException($"IFF: truncated chunk header at offset 0x{position:X}.");
            var id = Encoding.ASCII.GetString(data.Slice(position, 4));
            var chunkSize = BinaryPrimitives.ReadInt32BigEndian(data[(position + 4)..]);
            if (chunkSize < 0 || position + 8L + chunkSize > end)
                throw new InvalidDataException($"IFF: chunk '{id}' at offset 0x{position:X} has size 0x{chunkSize:X} past the form end 0x{end:X}.");
            chunks.Add(new IffChunk(id, position, chunkSize));
            position += 8 + chunkSize + (chunkSize & 1);
        }
        return new IffForm(subType, size, chunks);
    }
}
