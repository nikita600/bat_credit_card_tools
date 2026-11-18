using BatTools.Formats.Enemies;
using Xunit;

namespace BatTools.Formats.Tests;

public class EnemyTypeFileTests
{
    private static byte[] Synthetic()
    {
        var data = new byte[10240];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)(i * 7);
        return data;
    }

    [Fact]
    public void TablesAreContiguousAndEndAtTheAnimationArray()
    {
        var last = EnemyTypeFile.Tables[^1];

        Assert.Equal(12, EnemyTypeFile.Tables.Count);
        Assert.Equal(0x1D, EnemyTypeFile.Tables[0].Id);
        Assert.Equal(0x0C, EnemyTypeFile.Tables[1].Offset);
        Assert.Equal(0x84, last.Offset);
        Assert.Equal(EnemyTypeRecord.AnimationOffset, last.Offset + last.Pairs * 2);
        Assert.Equal(EnemyTypeFile.RecordSize, EnemyTypeRecord.AnimationOffset + EnemyTypeRecord.AnimationCount * 2);
    }

    [Fact]
    public void ReadsChoicesAndAnimations()
    {
        var data = new byte[10240];
        var record = EnemyTypeFile.RecordSize * 2;
        data[record + 0x0C] = 51;
        data[record + 0x0D] = 1;
        data[record + 0x8C + 4] = 0xFF; // slot 2 = -1
        data[record + 0x8C + 5] = 0xFF;

        var type = EnemyTypeFile.Read(data).Records[2];

        Assert.Equal(new ActionChoice(51, 1), type.Choices(EnemyTypeFile.Tables[1]).First());
        Assert.Equal(-1, type.Animation(2));
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, EnemyTypeFile.Read(data).Write());
    }

    [Fact]
    public void RejectsAShortFile() =>
        Assert.Throws<InvalidDataException>(() => EnemyTypeFile.Read(new byte[EnemyTypeFile.MinimumSize - 1]));
}
