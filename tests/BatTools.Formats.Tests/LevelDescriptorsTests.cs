using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Levels;
using Xunit;

namespace BatTools.Formats.Tests;

public class LevelDescriptorsTests
{
    private static byte[] Form(string subType, params (string Id, byte[] Data)[] chunks)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes(subType));
        foreach (var (id, data) in chunks)
        {
            body.AddRange(Encoding.ASCII.GetBytes(id));
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            body.AddRange(size);
            body.AddRange(data);
            if ((data.Length & 1) != 0)
                body.Add(0);
        }
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        file.AddRange(total);
        file.AddRange(body);
        return file.ToArray();
    }

    private static byte[] Record(Action<Span<byte>> fill)
    {
        var record = new byte[LevelRecord.Size];
        fill(record);
        return record;
    }

    private static byte[] Synthetic() => Form("LEVL",
        ("LD00", Record(r =>
        {
            BinaryPrimitives.WriteUInt32LittleEndian(r, 0x38);
            BinaryPrimitives.WriteUInt32LittleEndian(r[0x04..], 40);
            BinaryPrimitives.WriteUInt16LittleEndian(r[0x0C..], 1024);
            BinaryPrimitives.WriteUInt32LittleEndian(r[0x2C..], 15);
            BinaryPrimitives.WriteUInt16LittleEndian(r[0xCC..], 17944);
            BinaryPrimitives.WriteUInt16LittleEndian(r[0x4C..], 256);
            BinaryPrimitives.WriteUInt16LittleEndian(r[0x50..], 8);
            BinaryPrimitives.WriteUInt16LittleEndian(r[0x52..], 0xFF);
            // view table: (29, 11), (88, 11), (-390, 11), then zero
            short[] pairs = [29, 11, 88, 11, -390, 11];
            for (var i = 0; i < pairs.Length; i++)
                BinaryPrimitives.WriteInt16LittleEndian(r[(0xD4 + i * 2)..], pairs[i]);
        })),
        ("LD01", Record(r => BinaryPrimitives.WriteUInt16LittleEndian(r[0x46..], 0x2001))));

    [Fact]
    public void ReadsLevelsAndFields()
    {
        var levels = LevelDescriptors.Read(Synthetic()).Levels;

        Assert.Equal([0, 1], levels.Select(l => l.Level));
        Assert.Equal(0x38u, levels[0].Flags);
        Assert.Equal(40u, levels[0].StartX);
        Assert.Equal(1024, levels[0].StartYaw);
        Assert.Equal(15u, levels[0].MainFile);
        Assert.Equal(17944, levels[0].FogNear);
        Assert.Equal(new LevelTextureRecord(256, 0, 8, 0xFF), levels[0].TextureRecord(0));
        Assert.Equal(0x2001, levels[1].Music);
    }

    [Fact]
    public void ViewTableEndsAtTheNegativeAngle()
    {
        var table = LevelDescriptors.Read(Synthetic()).Levels[0].ViewTable();

        Assert.Equal([new ViewPair(29, 11), new ViewPair(88, 11), new ViewPair(-390, 11)], table);
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, LevelDescriptors.Read(data).Write());
    }

    [Fact]
    public void RecognisesTheSubTypeAndRejectsOtherForms()
    {
        Assert.True(LevelDescriptors.IsLevelForm(Synthetic()));
        Assert.False(LevelDescriptors.IsLevelForm(Form("_GFX")));
        Assert.Throws<InvalidDataException>(() => LevelDescriptors.Read(Form("_GFX")));
    }

    [Fact]
    public void RejectsAChunkOfTheWrongSize() =>
        Assert.Throws<InvalidDataException>(() => LevelDescriptors.Read(Form("LEVL", ("LD00", new byte[10]))));
}
