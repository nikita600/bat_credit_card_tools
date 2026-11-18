using System.Buffers.Binary;
using BatTools.Formats.Compression;
using Xunit;

namespace BatTools.Formats.Tests;

public class LznpDecoderTests
{
    private static byte[] WithHeader(int size, params byte[] stream)
    {
        var data = new byte[LznpDecoder.HeaderSize + stream.Length];
        "LZNP"u8.CopyTo(data);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), size);
        stream.CopyTo(data, LznpDecoder.HeaderSize);
        return data;
    }

    [Fact]
    public void CopiesLiterals()
    {
        // flags 0b00000000 -> literals; then a reference flag (bit 3) with the end marker (dist 0).
        byte[] stream = [0b0000_1000, (byte)'A', (byte)'B', (byte)'C', 0x00, 0x00];

        Assert.Equal("ABC"u8.ToArray(), LznpDecoder.Unpack(stream));
    }

    [Fact]
    public void ShortReferenceRepeatsWithOverlap()
    {
        // 'A', then ref b=0xFF (length 2, distance 1) -> "AAA", then end marker.
        byte[] stream = [0b0000_0110, (byte)'A', 0xFF, 0x00, 0x00];

        Assert.Equal("AAA"u8.ToArray(), LznpDecoder.Unpack(WithHeader(3, stream)));
    }

    [Fact]
    public void LongReferenceUsesLengthPlusThree()
    {
        // "ABC" then ref b=0x13 (len 1 + 3 = 4, dist (3 << 8 | next) must be 3 -> b low nibble 0, next 3).
        // b = 0x10 -> len 1; dist = (0 << 8) | 3 = 3.
        byte[] stream = [0b0001_1000, (byte)'A', (byte)'B', (byte)'C', 0x10, 0x03, 0x00, 0x00];

        Assert.Equal("ABCABCA"u8.ToArray(), LznpDecoder.Unpack(stream));
    }

    [Fact]
    public void LengthFiveReadsAnExtraByte()
    {
        // 'A', ref b=0x50 dist 1 (next=1), extra byte 4 -> length 12; then end marker.
        byte[] stream = [0b0000_0110, (byte)'A', 0x50, 0x01, 0x04, 0x00, 0x00];

        Assert.Equal(new string('A', 13), System.Text.Encoding.ASCII.GetString(LznpDecoder.Unpack(stream)));
    }

    [Fact]
    public void ControlByteIsRefilledAfterEightFlags()
    {
        var stream = new List<byte> { 0x00 };
        for (var i = 0; i < 8; i++) stream.Add((byte)i);
        stream.AddRange([0b0000_0010, 8, 0x00, 0x00]); // new control byte: one literal, then the end marker

        var result = LznpDecoder.Unpack(stream.ToArray());

        Assert.Equal(Enumerable.Range(0, 9).Select(i => (byte)i).ToArray(), result);
    }

    [Fact]
    public void EmptyStubReturnsNothing()
    {
        Assert.Empty(LznpDecoder.Unpack(WithHeader(0)));
    }

    [Fact]
    public void SizeMismatchIsAnError()
    {
        byte[] stream = [0b0000_0010, (byte)'A', 0x00, 0x00];

        Assert.Throws<InvalidDataException>(() => LznpDecoder.Unpack(WithHeader(5, stream)));
    }

    [Fact]
    public void ReferenceBeforeStartIsAnError()
    {
        byte[] stream = [0b0000_0001, 0xFF];

        Assert.Throws<InvalidDataException>(() => LznpDecoder.Unpack(stream));
    }

    [Fact]
    public void TruncatedStreamIsAnError()
    {
        byte[] stream = [0b0000_0000, (byte)'A'];

        Assert.Throws<InvalidDataException>(() => LznpDecoder.Unpack(stream));
    }
}
