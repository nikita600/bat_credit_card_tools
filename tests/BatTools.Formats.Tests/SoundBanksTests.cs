using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Sound;
using Xunit;

namespace BatTools.Formats.Tests;

public class SoundBanksTests
{
    private static byte[] Bank(int count, int sampleSize, Action<int, Span<byte>>? fill = null)
    {
        var payload = new byte[8 + count * SoundEntry.Size + sampleSize];
        BinaryPrimitives.WriteInt32LittleEndian(payload, count);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), sampleSize);
        for (var i = 0; i < count; i++)
            fill?.Invoke(i, payload.AsSpan(8 + i * SoundEntry.Size, SoundEntry.Size));
        return payload;
    }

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

    private static byte[] Synthetic() => Form("SFX0",
        ("X000", Bank(2, 64, (i, e) =>
        {
            BinaryPrimitives.WriteUInt32LittleEndian(e[0x08..], (uint)(16 * i));
            BinaryPrimitives.WriteUInt32LittleEndian(e[0x10..], 3608);
            BinaryPrimitives.WriteUInt32LittleEndian(e[0x14..], 1024);
        })),
        ("X010", Bank(1, 32, (_, e) => BinaryPrimitives.WriteUInt32LittleEndian(e[0x08..], 99))));

    [Fact]
    public void ReadsBanksAndEntries()
    {
        var banks = SoundBanks.Read(Synthetic()).Banks;

        Assert.Equal([0, 10], banks.Select(b => b.FirstSound));
        Assert.Equal(2, banks[0].Entries.Count);
        Assert.Equal(10, banks[1].Entries[0].Number);
        Assert.Equal(16u, banks[0].Entries[1].SampleOffset);
        Assert.Equal((3608u, 1024u), (banks[0].Entries[0].Volume, banks[0].Entries[0].Pitch));
        Assert.Equal(64, banks[0].SampleSize);
    }

    [Fact]
    public void CountsEntriesOutsideTheSamples()
    {
        var banks = SoundBanks.Read(Synthetic()).Banks;

        Assert.Equal(0, banks[0].EntriesOutsideSamples);
        Assert.Equal(1, banks[1].EntriesOutsideSamples); // offset 99 >= size 32
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, SoundBanks.Read(data).Write());
    }

    [Fact]
    public void RejectsAChunkWhoseSizeDoesNotAddUp()
    {
        var payload = Bank(1, 16);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), 17);

        Assert.Throws<InvalidDataException>(() => SoundBanks.Read(Form("SFX0", ("X000", payload))));
    }

    [Fact]
    public void RecognisesTheSubType()
    {
        Assert.True(SoundBanks.IsSoundForm(Synthetic()));
        Assert.False(SoundBanks.IsSoundForm(Form("_GFX")));
    }
}
