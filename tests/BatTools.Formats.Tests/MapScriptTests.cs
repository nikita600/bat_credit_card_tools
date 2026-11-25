using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Containers;
using BatTools.Formats.Maps;
using Xunit;

namespace BatTools.Formats.Tests;

public class MapScriptTests
{
    private const int PayloadStart = 20; // "FORM", size, "0000", "MAP0", size

    private static ScriptCommand C(byte opcode, byte a = 0, byte b = 0, byte c = 0) => new(opcode, a, b, c);

    [Theory]
    [InlineData(0x09, null)]
    [InlineData(0x0A, 2)]
    [InlineData(0x0B, 2)]
    [InlineData(0x0C, 2)]
    [InlineData(0x0D, 2)]
    [InlineData(0x0E, 2)]
    [InlineData(0x0F, 2)]
    [InlineData(0x10, null)]
    [InlineData(0x7D, null)]
    public void LinksOnlyCommandsThatAddressALocalPickup(byte opcode, int? expectedIndex)
    {
        Assert.Equal(expectedIndex, MapScriptDisassembler.PickupRecordIndex(C(opcode, 2, 1)));
    }

    /// <summary>A MAP0 form whose script section (two scripts) sits behind the cell table.</summary>
    private static byte[] MapWithScripts()
    {
        var payload = new byte[0x84 + MapPiece.CellTableSize];
        BinaryPrimitives.WriteUInt32LittleEndian(payload, 0x84);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x10), 0x84);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x50), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x52), 64);
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(0x66), 2);
        var section = new List<byte>();
        void Script(params byte[][] commands)
        {
            section.AddRange(BitConverter.GetBytes((ushort)commands.Length));
            section.AddRange(new byte[2]);
            foreach (var command in commands)
                section.AddRange(command);
        }
        Script([0x44, 5, 0, 0], [0x5B, 9, 0, 0]);
        Script([0x50, 20, 0, 0]);
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x38), (uint)(payload.Length - 0x84)); // body relative
        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0x3C), (uint)(payload.Length - 0x84 + section.Count));
        payload = [.. payload, .. section];

        var size = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(size, payload.Length);
        var body = new List<byte>(Encoding.ASCII.GetBytes("0000MAP0"));
        body.AddRange(size);
        body.AddRange(payload);
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        file.AddRange(total);
        file.AddRange(body);
        return [.. file];
    }

    [Fact]
    public void ReadsTheScriptSection()
    {
        var piece = MapPiece.Read(MapWithScripts());

        Assert.Equal(2, piece.ScriptTable.Count);
        Assert.Equal(C(0x5B, 9), piece.ScriptTable[0].Commands[1]);
        Assert.Equal(C(0x50, 20), piece.ScriptTable[1].Commands.Single());
        Assert.Equal(piece.LightsOffset, piece.ScriptsOffset + (4 + 2 * 4) + (4 + 4));
    }

    [Fact]
    public void ARunawayScriptIsRejected()
    {
        var data = MapWithScripts();
        // The first script claims 60000 commands.
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(PayloadStart + 0x84 + MapPiece.CellTableSize), 60000);

        Assert.Throws<InvalidDataException>(() => MapPiece.Read(data));
    }

    [Theory]
    [InlineData(0x44, 5, 0, 0, "Set Flag(5)")]
    [InlineData(0x50, 20, 0, 0, "Wait (20 * 1/10sec)")]
    [InlineData(0x32, 3, 2, 7, "Wait until Var(3) > 7")]
    [InlineData(0x33, 3, 1, 7, "Terminate if Var(3) <> 7")]
    [InlineData(0x3B, 3, 3, 4, "Terminate if Var(3) < Var(4)")]
    [InlineData(0x34, 12, 1, 0, "Wait until Flag(12) = SET")]
    [InlineData(0x35, 12, 0, 0, "Terminate if Flag(12) = CLEAR")]
    [InlineData(0x37, 1, 2, 9, "if Var(1) = 2, goto line 9")]
    [InlineData(0x39, 8, 4, 0, "if Flag(8) = SET, goto line 4")]
    [InlineData(0x5E, 255, 0, 0, "Loop (forever) {")]
    [InlineData(0x5E, 3, 0, 0, "Loop (3) {")]
    [InlineData(0x19, 1, 2, 3, "Damage object 1, behaviour 2, -3 Hit pts")]
    [InlineData(0x62, 4, 0, 0, "Terminate unless the player stands in a cell with script zone 4")]
    public void DescribesCommands(byte opcode, byte a, byte b, byte c, string expected)
    {
        Assert.Equal(expected, MapScriptDisassembler.Describe(C(opcode, a, b, c)));
    }

    [Fact]
    public void UnusedNonZeroArgumentsAreKept()
    {
        Assert.Equal("Set Flag(5) ; b=2", MapScriptDisassembler.Describe(C(0x44, 5, 2, 0)));
    }

    [Theory]
    [InlineData(0x07)]
    [InlineData(0x26)]
    [InlineData(0x49)]
    [InlineData(0x82)]
    [InlineData(0xFF)]
    public void IllegalOpcodesAreListedAsData(byte opcode)
    {
        Assert.False(MapScriptDisassembler.IsKnown(opcode));
        Assert.StartsWith($".db 0x{opcode:X2}", MapScriptDisassembler.Describe(C(opcode)));
    }

    [Fact]
    public void ListingNestsLoopsAndMarksJumpTargets()
    {
        var script = new MapScript(0, 0, [C(0x5E, 2), C(0x44, 1), C(0x5F), C(0x39, 1, 0), C(0x50, 5)]);

        var lines = MapScriptDisassembler.Listing(script);

        Assert.Equal([0, 1, 0, 0, 0], lines.Select(l => l.Indent));
        Assert.Equal([true, false, false, false, false], lines.Select(l => l.IsTarget));
        Assert.Equal("44 01 00 00", lines[1].Bytes);
    }

    [Fact]
    public void JumpsPastTheEndAreExplained()
    {
        var script = new MapScript(0, 0, [C(0x39, 1, 2), C(0x39, 1, 3), C(0x39, 1, 9)]);

        var lines = MapScriptDisassembler.Listing(script);

        Assert.DoesNotContain("end", lines[0].Text);
        Assert.EndsWith("; = end of the script", lines[1].Text);
        Assert.EndsWith("; past the end: never taken", lines[2].Text);
    }

    [Fact]
    public void AnUnmatchedEndLoopDoesNotGoNegative()
    {
        var lines = MapScriptDisassembler.Listing(new MapScript(0, 0, [C(0x5F), C(0x50, 1)]));

        Assert.All(lines, l => Assert.Equal(0, l.Indent));
    }
}

/// <summary>
/// Opt-in (<c>BAT_DISC_DIR</c> = extracted disc folder): the script section of every map piece of every <c>*_CHUNK.MCD</c> ends where
/// the light records begin, and no command uses an opcode past 0x81.
/// </summary>
public class MapScriptDiscTests
{
    [Fact]
    public void EveryScriptSectionOfTheDiscWalksToTheLightRecords()
    {
        var root = Environment.GetEnvironmentVariable("BAT_DISC_DIR");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var maps = 0;
        var stray = new List<string>();
        var illegal = new SortedDictionary<byte, int>();
        foreach (var file in Directory.EnumerateFiles(root, "*_CHUNK.MCD", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            foreach (var entry in McdArchive.ReadDirectory(bytes))
            {
                var data = bytes.AsSpan((int)entry.Offset, (int)Math.Min(entry.Length, bytes.Length - entry.Offset));
                if (!MapPiece.IsMapForm(data))
                    continue;
                var piece = MapPiece.Read(data);
                maps++;
                var length = piece.ScriptTable.Sum(s => 4L + s.Commands.Count * 4L);
                Assert.True(piece.ScriptsOffset + length == piece.LightsOffset,
                    $"{Path.GetFileName(file)}/{entry.Name}: scripts end at {piece.ScriptsOffset + length:X}, lights at {piece.LightsOffset:X}");
                foreach (var script in piece.ScriptTable)
                {
                    foreach (var command in script.Commands)
                    {
                        if (command.Opcode >= MapScriptDisassembler.OpcodeCount)
                        {
                            // Found on the disc: 17 commands in 17 pieces, all in script 78, all with the arguments 0, 0, 0
                            // and an opcode of 0xDF or 0xFB..0xFE (the game reports an opcode past 0x81 and skips it).
                            if (script.Index != 78 || command.A != 0 || command.B != 0 || command.C != 0)
                                Assert.Fail($"{Path.GetFileName(file)}/{entry.Name}: script {script.Index} {command}");
                            stray.Add($"{entry.Name}:{command.Opcode:X2}");
                        }
                        else if (!MapScriptDisassembler.IsKnown(command.Opcode))
                            illegal[command.Opcode] = illegal.GetValueOrDefault(command.Opcode) + 1;
                    }
                }
            }
        }

        Assert.Equal(683, maps);
        Assert.Equal(17, stray.Count);
        // The "illegal" stub (a no-op) is named by 4 commands of the disc, all opcode 0x49; no other stub opcode occurs.
        Assert.Equal("0x49 x4", string.Join(", ", illegal.Select(p => $"0x{p.Key:X2} x{p.Value}")));
    }
}
