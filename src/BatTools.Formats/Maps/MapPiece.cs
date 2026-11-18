using System.Buffers.Binary;
using BatTools.Formats.Containers;

namespace BatTools.Formats.Maps;

/// <summary>
/// One 8 byte cell record of the cell table (see <c>docs/file_formats/maps_and_levels.md</c> in the research repo).
/// <see cref="Raw"/> keeps all bytes, also byte 6 for which no reader was found.
/// </summary>
public sealed class MapCell(byte[] raw)
{
    public const int Size = 8;

    public byte[] Raw { get; } = raw;

    /// <summary>Camera mode: 0x40 default, 0 behind the player, 0x41..0x58 special views, 1..0x3F a group of fixed views, 0xFF anywhere.</summary>
    public byte Camera => Raw[0];

    /// <summary>Zone / path node number, 0xFF = none.</summary>
    public byte Zone => Raw[1];

    public byte Flags => Raw[2];

    /// <summary>Ground / collision kind: low 5 bits the type, top 3 bits the direction (0x20 = solid).</summary>
    public byte Kind => Raw[3];

    /// <summary>Floor height in units of 32 (a lift number with flag bit 2, which never occurs in the files).</summary>
    public byte Floor => Raw[4];

    /// <summary>Ceiling height in units of 32, 0 = none.</summary>
    public byte Ceiling => Raw[5];

    public byte Unknown6 => Raw[6];

    /// <summary>Script trigger zone, 0 = none.</summary>
    public byte ScriptZone => Raw[7];
}

/// <summary>A texture key of the map header: bit 15 = 4-bit variant, low 15 bits name the tile page; <see cref="Extra"/> is the MBX record count.</summary>
public readonly record struct MapTextureKey(ushort Key, ushort Extra)
{
    public bool IsUsed => Key != 0xFFFF;
    public bool Is4Bit => (Key & 0x8000) != 0;
    public int PageNumber => Key & 0x7FFF;
}

/// <summary>
/// A map piece <c>FORM 0000</c> with a <c>MAP0</c> chunk: header (0x84 bytes), tables and the 64 x 64 cell table
/// (see <c>docs/file_formats/maps_and_levels.md</c>). The source bytes are kept, so <see cref="Write"/> reproduces the file;
/// only the cell records are parsed so far, the other tables are left as they are.
/// </summary>
public sealed class MapPiece
{
    public const string SubType = "0000";
    public const string ChunkId = "MAP0";
    public const int HeaderSize = 0x84;
    public const int GridSide = 64;
    public const int CellTableSize = GridSide * GridSide * MapCell.Size;

    private readonly byte[] _source;
    private readonly int _chunkStart;

    private MapPiece(byte[] source, int chunkStart, int chunkSize, IReadOnlyList<MapCell> cells)
    {
        _source = source;
        _chunkStart = chunkStart;
        ChunkSize = chunkSize;
        Cells = cells;
    }

    /// <summary>Size of the <c>MAP0</c> payload.</summary>
    public int ChunkSize { get; }

    /// <summary>The 4096 cells, index <c>row * 64 + column</c> (column = x / 512, row = z / 512).</summary>
    public IReadOnlyList<MapCell> Cells { get; }

    public MapCell Cell(int column, int row) => Cells[row * GridSide + column];

    // Header counts (all u16, little endian).
    public int Vertices => U16(0x4C);
    public int Primitives => U16(0x4E);
    public int PathNodes => U16(0x54);
    public int Lights => U16(0x56);
    public int Enemies => U16(0x58);
    public int Pickups => U16(0x5A);
    public int Objects => U16(0x5C);
    public int Lifts => U16(0x60);
    public int TextureAnimations => U16(0x62);
    public int InteractionClasses => U16(0x64);
    public int Scripts => U16(0x66);
    public int ColourQuads => U16(0x68);

    /// <summary>Length of the body copied by the loader.</summary>
    public long BodyLength => U32(0x48);

    /// <summary>The six texture keys <c>{u16 key, u16 extra}</c> at <c>H+0x6C</c>, unused ones included.</summary>
    public IReadOnlyList<MapTextureKey> TextureKeys =>
        Enumerable.Range(0, 6).Select(i => new MapTextureKey((ushort)U16(0x6C + i * 4), (ushort)U16(0x6C + i * 4 + 2))).ToList();

    /// <summary>True for <c>FORM</c> with the subtype <c>0000</c> whose first chunk is <c>MAP0</c> (the first 16 bytes are enough).</summary>
    public static bool IsMapForm(ReadOnlySpan<byte> header) =>
        header.Length >= 16 && IffForm.IsForm(header) && header.Slice(8, 4).SequenceEqual("0000"u8) &&
        header.Slice(12, 4).SequenceEqual("MAP0"u8);

    public static MapPiece Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"MAP0: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");
        var chunk = form.Chunks.FirstOrDefault(c => c.Id == ChunkId)
            ?? throw new InvalidDataException("MAP0: the form has no 'MAP0' chunk.");
        if (chunk.Size < HeaderSize)
            throw new InvalidDataException($"MAP0: chunk of {chunk.Size} bytes is shorter than the 0x{HeaderSize:X} byte header.");

        var payload = data.Slice(chunk.DataOffset, chunk.Size);
        var body = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        if (body != HeaderSize)
            throw new InvalidDataException($"MAP0: body offset at H+0x00 is 0x{body:X}, expected 0x{HeaderSize:X}.");
        var cellsOffset = BinaryPrimitives.ReadUInt32LittleEndian(payload[0x10..]);
        if (BinaryPrimitives.ReadUInt16LittleEndian(payload[0x50..]) != GridSide ||
            BinaryPrimitives.ReadUInt16LittleEndian(payload[0x52..]) != GridSide)
            throw new InvalidDataException($"MAP0: grid size at H+0x50 is not {GridSide} x {GridSide}.");
        if (cellsOffset + (long)CellTableSize > chunk.Size)
            throw new InvalidDataException($"MAP0: cell table at H+0x{cellsOffset:X} runs past the chunk ({chunk.Size} bytes).");

        var cells = new MapCell[GridSide * GridSide];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new MapCell(payload.Slice((int)cellsOffset + i * MapCell.Size, MapCell.Size).ToArray());
        return new MapPiece(data.ToArray(), chunk.DataOffset, chunk.Size, cells);
    }

    /// <summary>The file with the (possibly edited) cell bytes; equals the input of <see cref="Read"/> when nothing changed.</summary>
    public byte[] Write()
    {
        var result = (byte[])_source.Clone();
        var cellsOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(_chunkStart + 0x10));
        for (var i = 0; i < Cells.Count; i++)
            Cells[i].Raw.CopyTo(result, _chunkStart + cellsOffset + i * MapCell.Size);
        return result;
    }

    private int U16(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(_source.AsSpan(_chunkStart + offset));
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(_source.AsSpan(_chunkStart + offset));
}
