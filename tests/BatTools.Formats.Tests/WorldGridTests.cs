using System.Buffers.Binary;
using BatTools.Formats.World;
using Xunit;

namespace BatTools.Formats.Tests;

public class WorldGridTests
{
    private static byte[] Synthetic()
    {
        var data = new byte[WorldGrid.FileSize];
        for (var i = 0; i < WorldGrid.CellCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), 0xF);
        // Tile 0x105 (group 1, piece 5), sides east+west, symbol 14, colour 11 at (3, 2).
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((3 + (2 << 7)) * 4), 0xB0000000u | 14u << 22 | 3u << 16 | 0x105u << 4 | 0xF);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((WorldGrid.CellCount - 1) * 4), WorldGrid.FooterWord);
        return data;
    }

    [Fact]
    public void SplitsTheCellWord()
    {
        var grid = WorldGrid.Read(Synthetic());
        var word = grid.Words[3 + (2 << 7)];

        Assert.Equal(0x105, WorldGrid.TileId(word));
        Assert.Equal(1, WorldGrid.Group(word));
        Assert.Equal(3, WorldGrid.SideMask(word));
        Assert.Equal(14, WorldGrid.MinimapSymbol(word));
        Assert.Equal(11, WorldGrid.ColourIndex(word));
        Assert.Equal(0xF, WorldGrid.ObjectNumber(word));
    }

    [Fact]
    public void FooterIsNotAPiece()
    {
        var grid = WorldGrid.Read(Synthetic());

        Assert.True(WorldGrid.IsFooter(WorldGrid.CellCount - 1, grid.Words[^1]));
        Assert.False(grid.HasPiece(WorldGrid.CellCount - 1));
        Assert.True(grid.HasPiece(3 + (2 << 7)));
        Assert.False(grid.HasPiece(0));
    }

    [Fact]
    public void WriteReproducesTheBytes()
    {
        var data = Synthetic();

        Assert.Equal(data, WorldGrid.Read(data).Write());
    }

    [Fact]
    public void RejectsAWrongSize() =>
        Assert.Throws<InvalidDataException>(() => WorldGrid.Read(new byte[100]));
}
