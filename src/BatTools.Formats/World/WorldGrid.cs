using System.Buffers.Binary;
using BatTools.Formats.Compression;

namespace BatTools.Formats.World;

/// <summary>
/// The world grid <c>CMAP</c>: 128 x 128 cell words, index <c>x + (z &lt;&lt; 7)</c> (see <c>docs/file_formats/world_grid.md</c>
/// in the research repo). Words are kept as they are, so a write reproduces the file; the accessors split the bit fields.
/// </summary>
public sealed class WorldGrid
{
    public const string FileName = "CMAP";
    public const int Side = 128;
    public const int CellCount = Side * Side;
    public const int FileSize = CellCount * 4;

    /// <summary>The last cell holds the ASCII text <c>FOOT</c>, a footer marker, not a real cell.</summary>
    public const uint FooterWord = 0x544F4F46;

    private WorldGrid(uint[] words) => Words = words;

    /// <summary>All 16384 cell words, the footer included.</summary>
    public uint[] Words { get; }

    public static bool IsWorldGridName(string name) => name.Equals(FileName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a raw <c>CMAP</c> or an LZNP-packed one (the spare copy in <c>INGAME.MCD</c>).</summary>
    public static WorldGrid Read(ReadOnlySpan<byte> data)
    {
        if (LznpDecoder.HasHeader(data))
            data = LznpDecoder.Unpack(data);
        if (data.Length != FileSize)
            throw new InvalidDataException($"CMAP: {data.Length} bytes, expected {FileSize}.");
        var words = new uint[CellCount];
        for (var i = 0; i < CellCount; i++)
            words[i] = BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]);
        return new WorldGrid(words);
    }

    public byte[] Write()
    {
        var result = new byte[FileSize];
        for (var i = 0; i < CellCount; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), Words[i]);
        return result;
    }

    public static bool IsFooter(int index, uint word) => index == CellCount - 1 && word == FooterWord;

    /// <summary>Bits 0-3: run time object number, <c>0xF</c> = none (always so in the files, 6 in the footer).</summary>
    public static int ObjectNumber(uint word) => (int)(word & 0xF);

    /// <summary>Bits 4-15: tile id, 0 = no piece. Low 8 bits are the piece number, the high 4 bits the group.</summary>
    public static int TileId(uint word) => (int)((word >> 4) & 0xFFF);

    public static int Group(uint word) => TileId(word) >> 8;

    /// <summary>Bits 16-19: open sides, bit 0 west, 1 east, 2 north, 3 south.</summary>
    public static int SideMask(uint word) => (int)((word >> 16) & 0xF);

    /// <summary>Bits 22-27: minimap sprite number.</summary>
    public static int MinimapSymbol(uint word) => (int)((word >> 22) & 0x3F);

    /// <summary>Bits 28-31: entry of the <c>TINT</c> table.</summary>
    public static int ColourIndex(uint word) => (int)(word >> 28);

    /// <summary>True for a cell with a piece (not the footer).</summary>
    public bool HasPiece(int index) => !IsFooter(index, Words[index]) && TileId(Words[index]) != 0;

    /// <summary>Every cell that holds a piece, row by row.</summary>
    public IEnumerable<PlacedPiece> Pieces()
    {
        for (var i = 0; i < CellCount; i++)
            if (HasPiece(i))
                yield return new PlacedPiece(i % Side, i / Side, TileId(Words[i]));
    }

    /// <summary>Sub file name of a tile id in a <c>*_CHUNK.MCD</c>: <c>"00"</c> + the low 8 bits as two hex digits.</summary>
    public static string PieceName(int tileId) => "00" + (tileId & 0xFF).ToString("X2");
}

/// <summary>A piece on the world grid: column (x) and row (z) of its cell and its 12-bit tile id.</summary>
public readonly record struct PlacedPiece(int Column, int Row, int TileId)
{
    /// <summary>Edge of a piece in world units: 64 cells of 512.</summary>
    public const int Size = 32768;
}

/// <summary>
/// Which chunk file holds the pieces of a tile group. The group (<c>tile id &gt;&gt; 8</c>) selects one of the six chunk files of the
/// level through the table at 0x800234D8 of the game (<c>{0, 1, 0, 0, 2, 3, 4, 5}</c>, see <c>world_grid.md</c> and <c>level_data.md</c>
/// in the research repo). The exterior (level 0) lists <c>EA, EC, EI, EP, ER, ES</c>; every other level has a single chunk file.
/// </summary>
public static class ChunkGroups
{
    /// <summary>The six exterior chunk files in the order of the level descriptor (<c>LD+0x14</c>).</summary>
    public static IReadOnlyList<string> ExteriorFiles { get; } = ["EA_CHUNK.MCD", "EC_CHUNK.MCD", "EI_CHUNK.MCD", "EP_CHUNK.MCD", "ER_CHUNK.MCD", "ES_CHUNK.MCD"];

    private static readonly int[] GroupToFile = [0, 1, 0, 0, 2, 3, 4, 5];

    /// <summary>Index of the chunk file (0..5) for a group, -1 for a group the table of the research repo does not cover (8..15).</summary>
    public static int FileIndex(int group) => (uint)group < GroupToFile.Length ? GroupToFile[group] : -1;
}
