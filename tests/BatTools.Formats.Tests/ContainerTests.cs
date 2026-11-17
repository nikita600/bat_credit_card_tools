using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Containers;
using BatTools.Formats.Disc;
using Xunit;

namespace BatTools.Formats.Tests;

public class CueSheetTests
{
    [Fact]
    public void FindsTheDataTrackInAMultiFileSheet()
    {
        var cue = CueSheet.Parse("""
            FILE "Game (Track 1).bin" BINARY
              TRACK 01 MODE2/2352
                INDEX 01 00:00:00
            FILE "Game (Track 2).bin" BINARY
              TRACK 02 AUDIO
                INDEX 01 00:02:00
            """);

        Assert.Equal(2, cue.Tracks.Count);
        Assert.Equal(new CueTrack(1, "MODE2/2352", "Game (Track 1).bin"), cue.FirstDataTrack);
        Assert.Equal("AUDIO", cue.Tracks[1].Mode);
    }
}

public class McdArchiveTests
{
    [Fact]
    public void ReadsUsedSlotsOnly()
    {
        var directory = new byte[McdArchive.SectorSize];
        WriteSlot(directory, 0x3C, sectors: 1, start: 0x106, "TEST");
        WriteSlot(directory, 0x4E, sectors: 0x92, start: 0x32, "ABCD");

        var entries = McdArchive.ReadDirectory(directory);

        Assert.Collection(entries,
            e => (e.Slot, e.Sectors, e.StartSector, e.Name, e.Offset, e.Length).ShouldBe((0x3C, (ushort)1, (ushort)0x106, "TEST", 0x83000L, 0x800L)),
            e => Assert.Equal(("ABCD", 0x92 * 0x800L), (e.Name, e.Length)));
    }

    [Fact]
    public void ShowsNonPrintableNameBytesEscaped()
    {
        var directory = new byte[McdArchive.SectorSize];
        WriteSlot(directory, 0, 1, 1, "AB\u0001C");
        Assert.Equal(@"AB\x01C", McdArchive.ReadDirectory(directory)[0].Name);
    }

    [Fact]
    public void RejectsAShortDirectory() =>
        Assert.Throws<InvalidDataException>(() => McdArchive.ReadDirectory(new byte[100]));

    private static void WriteSlot(byte[] directory, int slot, ushort sectors, ushort start, string name)
    {
        var at = slot * McdArchive.EntrySize;
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(at), sectors);
        BinaryPrimitives.WriteUInt16LittleEndian(directory.AsSpan(at + 2), start);
        Encoding.ASCII.GetBytes(name).CopyTo(directory, at + 4);
    }
}

public class IffFormTests
{
    [Fact]
    public void WalksChunksWithPadding()
    {
        var form = BuildForm("TEST", ("AAAA", new byte[3]), ("BBBB", new byte[4]));

        var parsed = IffForm.Read(form);

        Assert.Equal("TEST", parsed.SubType);
        Assert.Equal(form.Length - 8, parsed.Size);
        Assert.Equal([new IffChunk("AAAA", 12, 3), new IffChunk("BBBB", 12 + 8 + 4, 4)], parsed.Chunks);
    }

    [Fact]
    public void IgnoresSectorPaddingAfterTheForm()
    {
        var form = BuildForm("TEST", ("AAAA", new byte[2]));
        var padded = new byte[0x800];
        form.CopyTo(padded, 0);

        Assert.Single(IffForm.Read(padded).Chunks);
    }

    [Fact]
    public void ReportsAChunkPastTheEnd()
    {
        var form = BuildForm("TEST", ("AAAA", new byte[4]));
        BinaryPrimitives.WriteInt32BigEndian(form.AsSpan(16), 100);

        var error = Assert.Throws<InvalidDataException>(() => IffForm.Read(form));
        Assert.Contains("0xC", error.Message);
    }

    internal static byte[] BuildForm(string subType, params (string Id, byte[] Data)[] chunks)
    {
        var body = new MemoryStream();
        body.Write(Encoding.ASCII.GetBytes(subType));
        foreach (var (id, data) in chunks)
        {
            body.Write(Encoding.ASCII.GetBytes(id));
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            body.Write(size);
            body.Write(data);
            if ((data.Length & 1) != 0)
                body.WriteByte(0);
        }
        var result = new byte[8 + body.Length];
        "FORM"u8.CopyTo(result);
        BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(4), (int)body.Length);
        body.ToArray().CopyTo(result, 8);
        return result;
    }
}

public class DiscImageFilesTests
{
    private const int Raw = 2352;

    [Fact]
    public void ReadsFilesFromASyntheticMode2Image()
    {
        var content = Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray();
        using var files = new DiscImageFiles(new SectorReader(new MemoryStream(BuildImage(content)), Raw, 24));

        Assert.Equal("SYNTH", files.VolumeId);
        Assert.Equal(["TOP.TXT", "SUB/DATA.BIN"], files.EnumeratePaths());
        Assert.Equal(3000, files.GetLength("sub/data.bin"));
        Assert.Equal(content, files.ReadAll("SUB/DATA.BIN").ToArray());
        Assert.Equal(content.AsSpan(2040, 20).ToArray(), files.ReadRange("SUB/DATA.BIN", 2040, 20).ToArray());
        Assert.Equal(10, files.ReadRange("SUB/DATA.BIN", 2990, 100).Length);
        Assert.Equal("hi"u8.ToArray(), files.ReadAll("TOP.TXT").ToArray());
    }

    // Layout: 16 PVD, 17 root dir, 18 SUB dir, 19 TOP.TXT, 20-21 DATA.BIN.
    private static byte[] BuildImage(byte[] content)
    {
        var sectors = new byte[22][];
        for (var i = 0; i < sectors.Length; i++)
            sectors[i] = new byte[2048];

        var pvd = sectors[16];
        pvd[0] = 1;
        "CD001"u8.CopyTo(pvd.AsSpan(1));
        Encoding.ASCII.GetBytes("SYNTH".PadRight(32)).CopyTo(pvd, 40);
        WriteRecord(pvd, 156, "\0", 17, 2048, directory: true);

        var root = sectors[17];
        var at = WriteRecord(root, 0, "\0", 17, 2048, true);
        at = WriteRecord(root, at, "\u0001", 17, 2048, true);
        at = WriteRecord(root, at, "SUB", 18, 2048, true);
        WriteRecord(root, at, "TOP.TXT;1", 19, 2, false);

        var sub = sectors[18];
        at = WriteRecord(sub, 0, "\0", 18, 2048, true);
        at = WriteRecord(sub, at, "\u0001", 17, 2048, true);
        WriteRecord(sub, at, "DATA.BIN;1", 20, content.Length, false);

        "hi"u8.CopyTo(sectors[19]);
        content.AsSpan(0, 2048).CopyTo(sectors[20]);
        content.AsSpan(2048).CopyTo(sectors[21]);

        var image = new byte[sectors.Length * Raw];
        for (var i = 0; i < sectors.Length; i++)
            sectors[i].CopyTo(image, i * Raw + 24);
        return image;
    }

    private static int WriteRecord(byte[] sector, int at, string name, int lba, int length, bool directory)
    {
        var nameBytes = Encoding.ASCII.GetBytes(name);
        var recordLength = 33 + nameBytes.Length + ((nameBytes.Length & 1) == 0 ? 1 : 0);
        sector[at] = (byte)recordLength;
        BinaryPrimitives.WriteInt32LittleEndian(sector.AsSpan(at + 2), lba);
        BinaryPrimitives.WriteInt32LittleEndian(sector.AsSpan(at + 10), length);
        sector[at + 25] = (byte)(directory ? 2 : 0);
        sector[at + 32] = (byte)nameBytes.Length;
        nameBytes.CopyTo(sector, at + 33);
        return at + recordLength;
    }
}

internal static class AssertExtensions
{
    public static void ShouldBe<T>(this T actual, T expected) => Assert.Equal(expected, actual);
}
