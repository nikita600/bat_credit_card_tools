using System.Buffers.Binary;
using BatTools.Formats.Clues;
using Xunit;

namespace BatTools.Formats.Tests;

public class ClueFileTests
{
    private static byte[] Record(uint tag, Action<Span<byte>> fill)
    {
        var record = new byte[ClueRecord.Size];
        BinaryPrimitives.WriteUInt32LittleEndian(record, tag);
        fill(record.AsSpan(4));
        return record;
    }

    private static byte[] Synthetic()
    {
        var parts = new List<byte[]>
        {
            // Event 0: left page photo (7), mode 1, right page map (6), kind 3.
            Record(0, d =>
            {
                BinaryPrimitives.WriteUInt16LittleEndian(d, (ushort)(7 | 1 << 3 | 6 << 6 | 3 << 9));
                d[0x05] = 0xFF;
                d[0x06] = 4;
                d[0x08] = 4;
            }),
            // Group 2 with members 5 and 9, flags 0x10.
            Record(0x10002, d =>
            {
                d[0x02] = 5;
                d[0x04] = 9;
                d[0x06] = 0xFF;
                d[0x08] = 0xFF;
                BinaryPrimitives.WriteUInt16LittleEndian(d[0x0A..], 0x10);
            }),
            // Position 1.
            Record(0x20001, d =>
            {
                d[0] = 10;
                d[1] = 20;
                BinaryPrimitives.WriteUInt16LittleEndian(d[2..], 300);
            }),
            new byte[] { 0xFF, 0xFF, 0xFF, 0xFF },
            new byte[] { 1, 2, 3, 4, 5 }, // leftover bytes after the end marker
        };
        return parts.SelectMany(p => p).ToArray();
    }

    [Fact]
    public void ClassifiesRecordsByTheTag()
    {
        var file = ClueFile.Read(Synthetic());

        Assert.Equal([ClueRecordKind.Event, ClueRecordKind.Group, ClueRecordKind.Position], file.Records.Select(r => r.Kind));
        Assert.Equal(2, file.Records[1].Index);
    }

    [Fact]
    public void ReadsEventGroupAndPositionFields()
    {
        var records = ClueFile.Read(Synthetic()).Records;
        var ev = records[0];

        Assert.Equal((7, 1, 6, 3), (ev.LeftPage, ev.Mode, ev.RightPage, ev.EventKind));
        Assert.Equal((4, 4, 0xFF), (ev.LeftArg, ev.RightArg, (int)ev.Group));
        Assert.Equal([5, 9, 0xFF, 0xFF], records[1].Members.Select(m => (int)m));
        Assert.Equal(0x10, records[1].GroupFlags);
        Assert.Equal((10, 20, 300), (records[2].X, records[2].Y, (int)records[2].W));
    }

    [Fact]
    public void WriteReproducesTheBytesIncludingTheTail()
    {
        var data = Synthetic();

        var file = ClueFile.Read(data);

        Assert.Equal([1, 2, 3, 4, 5], file.Tail);
        Assert.Equal(data, file.Write());
    }

    [Fact]
    public void RejectsAFileWithoutEndTag() =>
        Assert.Throws<InvalidDataException>(() => ClueFile.Read(new byte[ClueRecord.Size]));

    [Theory]
    [InlineData("CLU1", true)]
    [InlineData("clu3", true)]
    [InlineData("CLUE", false)]
    [InlineData("CLU12", false)]
    public void RecognisesTheName(string name, bool expected) =>
        Assert.Equal(expected, ClueFile.IsClueName(name));
}
