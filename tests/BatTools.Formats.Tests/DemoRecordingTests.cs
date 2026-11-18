using System.Buffers.Binary;
using BatTools.Formats.Demos;
using Xunit;

namespace BatTools.Formats.Tests;

public class DemoRecordingTests
{
    private static byte[] Synthetic()
    {
        var data = new byte[DemoRecording.FileSize];
        for (var i = 0; i < DemoRecording.EntryCount; i++)
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 4), 0xFFFF); // unused: {0xFFFF, 0}
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 28);              // leading run
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), 0xFFF7);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), 10);
        return data;
    }

    [Fact]
    public void CountsUsedEntriesAndFrames()
    {
        var demo = DemoRecording.Read(Synthetic());

        Assert.Equal(2, demo.UsedEntries);
        Assert.Equal(38, demo.TotalFrames);
        Assert.Equal(new DemoEntry(0xFFF7, 10), demo.Entries[1]);
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, DemoRecording.Read(data).Write());
    }

    [Fact]
    public void RejectsAWrongSize() =>
        Assert.Throws<InvalidDataException>(() => DemoRecording.Read(new byte[1000]));

    [Theory]
    [InlineData("DEMO1.BIN", true)]
    [InlineData("demo12.bin", true)]
    [InlineData("DEMO1E.BIN", true)]
    [InlineData("DEMO.BIN", false)]
    [InlineData("XA00.XA", false)]
    public void RecognisesTheName(string name, bool expected) =>
        Assert.Equal(expected, DemoRecording.IsDemoName(name));
}
