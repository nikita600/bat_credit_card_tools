using System.Buffers.Binary;

namespace BatTools.Formats.Compression;

/// <summary>
/// LZNP unpacker (see <c>docs/file_formats/lznp.md</c> in the research repo; mirrors <c>func_8004FA94</c>).
/// Header: <c>"LZNP"</c>, u32 BE unpacked size, then the stream; the stream alone (no header) is accepted too.
/// The stream is an LZSS variant: control bytes of 8 flags (LSB first), flag 0 = literal, flag 1 = back reference.
/// </summary>
public static class LznpDecoder
{
    public const int HeaderSize = 8;

    public static bool HasHeader(ReadOnlySpan<byte> data) => data.Length >= HeaderSize && data[..4].SequenceEqual("LZNP"u8);

    /// <summary>The unpacked size stored in the header.</summary>
    public static int ReadUnpackedSize(ReadOnlySpan<byte> data)
    {
        if (!HasHeader(data))
            throw new InvalidDataException("LZNP: no 'LZNP' header at offset 0x0.");
        var size = BinaryPrimitives.ReadInt32BigEndian(data[4..]);
        if (size < 0)
            throw new InvalidDataException($"LZNP: unpacked size 0x{size:X} at offset 0x4 is negative.");
        return size;
    }

    /// <summary>
    /// Unpacks a blob. With a header the output must match the stored size exactly (a stored size of 0 gives an empty
    /// result without reading the stream: the empty stubs of the disc). Without a header the output size is whatever
    /// the stream produces.
    /// </summary>
    public static byte[] Unpack(ReadOnlySpan<byte> data)
    {
        if (!HasHeader(data))
            return Decode(data, expectedSize: -1);

        var size = ReadUnpackedSize(data);
        return size == 0 ? [] : Decode(data[HeaderSize..], size);
    }

    private static byte[] Decode(ReadOnlySpan<byte> src, int expectedSize)
    {
        var output = new List<byte>(expectedSize >= 0 ? expectedSize : src.Length * 2);
        var reader = new Reader(src);
        var flags = 0;

        while (true)
        {
            if ((flags & 0xFF00) == 0)
                flags = reader.Next() | 0xFF00;
            var isReference = (flags & 1) != 0;
            flags >>= 1;

            if (!isReference)
            {
                output.Add(reader.Next());
                continue;
            }

            int b = reader.Next();
            int length, distance;
            if (b >= 0x60)
            {
                length = 2;
                distance = 0x100 - b;
            }
            else
            {
                length = b >> 4;
                distance = ((b & 0xF) << 8) | reader.Next();
                if (distance == 0)
                    break;
                length = length == 5 ? reader.Next() + 8 : length + 3;
            }

            if (distance > output.Count)
                throw new InvalidDataException(
                    $"LZNP: back reference of distance 0x{distance:X} at output offset 0x{output.Count:X} points before the start.");
            // Byte by byte on purpose: the source and destination ranges may overlap.
            for (var i = 0; i < length; i++)
                output.Add(output[^distance]);
        }

        if (expectedSize >= 0 && output.Count != expectedSize)
            throw new InvalidDataException($"LZNP: unpacked 0x{output.Count:X} bytes, the header says 0x{expectedSize:X}.");
        return output.ToArray();
    }

    private ref struct Reader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _pos;

        public byte Next()
        {
            if (_pos >= _data.Length)
                throw new InvalidDataException($"LZNP: stream ends at offset 0x{_pos:X} without the end marker.");
            return _data[_pos++];
        }
    }
}
