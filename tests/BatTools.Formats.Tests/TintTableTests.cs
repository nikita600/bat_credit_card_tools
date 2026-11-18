using BatTools.Formats.World;
using Xunit;

namespace BatTools.Formats.Tests;

public class TintTableTests
{
    private static byte[] Synthetic()
    {
        var data = new byte[2048];
        for (var i = 0; i < TintTable.EntryCount; i++)
        {
            data[i * 4] = 0x80;
            data[i * 4 + 1] = 0x80;
            data[i * 4 + 2] = 0x80;
        }
        data[3 * 4] = 0x60;
        data[3 * 4 + 1] = 0x80;
        data[3 * 4 + 2] = 0xA0;
        data[0x100] = 0x5A; // padding is kept
        return data;
    }

    [Fact]
    public void ReadsColours()
    {
        var table = TintTable.Read(Synthetic());

        Assert.Equal(TintTable.EntryCount, table.Colours.Count);
        Assert.Equal(new TintColour(0x60, 0x80, 0xA0, 0), table.Colours[3]);
        Assert.Equal(new TintColour(0x80, 0x80, 0x80, 0), table.Colours[0]);
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, TintTable.Read(data).Write());
    }

    [Fact]
    public void RejectsAShortFile() =>
        Assert.Throws<InvalidDataException>(() => TintTable.Read(new byte[TintTable.TableSize - 1]));

    [Fact]
    public void RecognisesTheName()
    {
        Assert.True(TintTable.IsTintName("TINT"));
        Assert.False(TintTable.IsTintName("CMAP"));
    }
}
