using System.Buffers.Binary;
using BatTools.Formats.Containers;
using BatTools.Formats.Models;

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

    /// <summary>Sub file name of the tile page in <c>*_TPAGE.MCD</c>: <c>"00"</c> and two upper case hex digits (<c>Map_Textures_Setup</c>).</summary>
    public string PageName => "00" + (PageNumber & 0xFF).ToString("X2");
}

/// <summary>
/// A map piece <c>FORM 0000</c> with a <c>MAP0</c> chunk: header (0x84 bytes), tables and the 64 x 64 cell table
/// (see <c>docs/file_formats/maps_and_levels.md</c>). The source bytes are kept, so <see cref="Write"/> reproduces the file;
/// The cell records, geometry, scripts, enemies, pickups and texture animation records are parsed.
/// </summary>
public sealed class MapPiece
{
    public const string SubType = "0000";
    public const string ChunkId = "MAP0";
    public const int HeaderSize = 0x84;
    public const int GridSide = 64;
    public const int CellSize = 512;
    public const int PieceSize = GridSide * CellSize;
    public const int CellTableSize = GridSide * GridSide * MapCell.Size;

    private readonly byte[] _source;
    private readonly int _chunkStart;

    private MapPiece(byte[] source, int chunkStart, int chunkSize, IReadOnlyList<MapCell> cells,
        IReadOnlyList<ModelVertex> meshVertices, IReadOnlyList<ModelPrimitive> meshPrimitives, IReadOnlyList<ushort> animationUv,
        IReadOnlyList<MapScript> scriptTable, IReadOnlyList<MapEnemy> enemyTable, IReadOnlyList<MapPickup> pickupTable,
        IReadOnlyList<MapObject> objectTable, IReadOnlyList<MapLift> liftTable)
    {
        _source = source;
        _chunkStart = chunkStart;
        ChunkSize = chunkSize;
        Cells = cells;
        MeshVertices = meshVertices;
        MeshPrimitives = meshPrimitives;
        AnimationUv = animationUv;
        ScriptTable = scriptTable;
        EnemyTable = enemyTable;
        PickupTable = pickupTable;
        ObjectTable = objectTable;
        LiftTable = liftTable;
    }

    /// <summary>The scripts of the script section (<c>H+0x38</c>, body relative), in file order; <see cref="Scripts"/> of them.</summary>
    public IReadOnlyList<MapScript> ScriptTable { get; }

    public IReadOnlyList<MapEnemy> EnemyTable { get; }
    public IReadOnlyList<MapPickup> PickupTable { get; }
    public IReadOnlyList<MapObject> ObjectTable { get; }
    public IReadOnlyList<MapLift> LiftTable { get; }

    /// <summary>
    /// The vertices in the layout of a model: the pairs at <c>H+0x04</c> are <c>(x, y)</c> (y is the vertical axis, 0..~9000) and the
    /// array at <c>H+0x08</c> is <c>z</c> (the research document calls it "heights"; its range equals that of x, about +-16384, so it is
    /// the second ground axis). x and z are relative to the middle of the piece.
    /// </summary>
    public IReadOnlyList<ModelVertex> MeshVertices { get; }

    /// <summary>The 12-byte render commands of <c>H+0x0C</c> in file order (many short lists; the last record is a never drawn terminator).</summary>
    public IReadOnlyList<ModelPrimitive> MeshPrimitives { get; }

    /// <summary>
    /// The <c>cur</c> field (+6) of every texture animation record (<c>H+0x40</c>): the uv reference a polygon with the handler flag
    /// <c>0x1000</c> uses instead of its own (<c>Render_GetUv</c>); equal to <c>base</c> in all files.
    /// </summary>
    public IReadOnlyList<ushort> AnimationUv { get; }

    /// <summary>Size of the <c>MAP0</c> payload.</summary>
    public int ChunkSize { get; }

    /// <summary>The 4096 cells, index <c>row * 64 + column</c> (column = x / 512, row = z / 512).</summary>
    public IReadOnlyList<MapCell> Cells { get; }

    /// <summary>
    /// <see cref="MeshPrimitives"/> with the uv reference of every polygon whose handler has the flag <c>0x1000</c> replaced by the
    /// <c>cur</c> field of the texture animation record it names (<c>Render_GetUv</c>). A number past the animation table is a data
    /// error of the disc (one polygon in <c>ID_CHUNK.MCD</c>) and keeps its plain uv reference, as the research document advises.
    /// </summary>
    /// <param name="handlerFlags">Flags of the render command table per handler number (from the EXE); null = no resolving.</param>
    public IReadOnlyList<ModelPrimitive> ResolvedPrimitives(IReadOnlyList<int>? handlerFlags)
    {
        if (handlerFlags is null || AnimationUv.Count == 0)
            return MeshPrimitives;
        var result = new ModelPrimitive[MeshPrimitives.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var p = MeshPrimitives[i];
            var handler = p.EffectiveHandler;
            result[i] = handler < handlerFlags.Count && (handlerFlags[handler] & 0x1000) != 0 && p.Uv < AnimationUv.Count
                ? p with { Uv = AnimationUv[p.Uv] }
                : p;
        }
        return result;
    }

    public MapCell Cell(int column, int row) => Cells[row * GridSide + column];

    /// <summary>The enemy starts in the middle of its cell. Coordinates match the map mesh.</summary>
    public ModelVertex? SpawnPosition(MapEnemy enemy) =>
        SpawnPosition((enemy.X & -CellSize) + CellSize / 2, (enemy.Z & -CellSize) + CellSize / 2, false);

    /// <summary>The pickup keeps its stored x/z offsets. Coordinates match the map mesh.</summary>
    public ModelVertex? SpawnPosition(MapPickup pickup) => SpawnPosition(pickup.X, pickup.Z, pickup.UnderCeiling);

    public ModelVertex? SpawnPosition(MapObject item)
    {
        int x = item.X, z = item.Z;
        if ((uint)x >= PieceSize || (uint)z >= PieceSize)
            return null;
        if ((item.Flags & 1) != 0 && item.Kind != 0x68)
        {
            x = (x & -CellSize) + CellSize / 2;
            z = (z & -CellSize) + CellSize / 2;
        }

        if (item.Kind is 0x59 or 0x65)
            return new ModelVertex((short)(x - PieceSize / 2), (short)(item.ModelByte << 5), (short)(z - PieceSize / 2));
        if ((item.Flags & 0x40) == 0 || item.Kind == 0x68)
            return SpawnPosition(x, z, false);

        var cell = Cell(x / CellSize, z / CellSize);
        return cell.Ceiling == 0 || (cell.Flags & 8) != 0 ? null
            : new ModelVertex((short)(x - PieceSize / 2), (short)(cell.Ceiling * 32), (short)(z - PieceSize / 2));
    }

    public ModelVertex? SpawnPosition(MapLift lift) =>
        lift.X >= PieceSize || lift.Z >= PieceSize ? null
            : new ModelVertex((short)(lift.X - PieceSize / 2), (short)lift.StartHeight, (short)(lift.Z - PieceSize / 2));

    private ModelVertex? SpawnPosition(int x, int z, bool underCeiling)
    {
        if ((uint)x >= PieceSize || (uint)z >= PieceSize)
            return null;
        var cell = Cell(x / CellSize, z / CellSize);
        var y = underCeiling && cell.Ceiling != 0 && (cell.Flags & 8) == 0
            ? cell.Ceiling * 32 - 0x500
            : StaticFloorHeight(cell, x % CellSize, z % CellSize);
        return new ModelVertex((short)(x - PieceSize / 2), (short)y, (short)(z - PieceSize / 2));
    }

    // Fixed terrain from GetMessageVerticalOffset. Dynamic heights depend on the running level.
    private static int StaticFloorHeight(MapCell cell, int x, int z)
    {
        if ((cell.Flags & 4) != 0)
            return 0;
        var offset = cell.Kind switch
        {
            0x0D => z <= 0x100 ? 0x100 : 0x80,
            0x8D => z <= 0x100 ? 0x80 : 0x100,
            0x4D => x <= 0x100 ? 0x80 : 0x100,
            0xCD => x <= 0x100 ? 0x100 : 0x80,
            0x0E => (4 - z / 128) * 128,
            0x8E => (1 + z / 128) * 128,
            0x4E => (1 + x / 128) * 128,
            0xCE => (4 - x / 128) * 128,
            0x0F => (4 - z / 128) * 256,
            0x8F => (1 + z / 128) * 256,
            0x4F => (1 + x / 128) * 256,
            0xCF => (4 - x / 128) * 256,
            0x05 or 0x07 => -z,
            0x85 or 0x87 => z - 511,
            0x45 or 0x47 => x - 511,
            0xC5 or 0xC7 => -x,
            0x04 or 0x08 => -(z / 2),
            0x84 or 0x88 => -((511 - z) / 2),
            0x44 or 0x48 => -((511 - x) / 2),
            0xC4 or 0xC8 => -(x / 2),
            _ => 0,
        };
        return cell.Floor * 32 + offset;
    }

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

    /// <summary>Body relative offset of the script section (<c>H+0x38</c>).</summary>
    public long ScriptsOffset => U32(0x38);

    /// <summary>Body relative offset of the light records (<c>H+0x3C</c>), where the script section ends.</summary>
    public long LightsOffset => U32(0x3C);

    /// <summary>Initial light colours, packed as RGB with a tint flag in the high byte.</summary>
    public uint[] ReadInitialLightColours()
    {
        const int size = 20;
        var offset = HeaderSize + LightsOffset;
        if (offset + Lights * size > ChunkSize)
            return [];

        var result = new uint[Lights];
        for (var i = 0; i < result.Length; i++)
        {
            var record = _source.AsSpan(_chunkStart + (int)offset + i * size, size);
            var mode = record[16] & 0x7F;
            var powered = BinaryPrimitives.ReadUInt16LittleEndian(record[18..]) >= 0x80;
            // Initial SwitchOnMapLight / SwitchOffMapLight state before the first frame update.
            var useA = powered
                ? mode == 6 || (mode == 0 || mode == 7) && BinaryPrimitives.ReadInt16LittleEndian(record[12..]) != 0
                : mode < 8 && (mode != 0 || BinaryPrimitives.ReadInt16LittleEndian(record[10..]) == 0);
            var at = useA ? 0 : 4;
            var tint = (record[17] & (useA ? 0x40 : 0x80)) != 0;
            result[i] = (uint)(record[at] | record[at + 1] << 8 | record[at + 2] << 16) |
                (tint ? 0xFF000000u : 0u);
        }
        return result;
    }

    /// <summary>One byte per command vertex in each indexed Gouraud colour record.</summary>
    public ReadOnlyMemory<byte> ColourQuadIndices
    {
        get
        {
            var offset = HeaderSize + (long)U32(0x44);
            var size = ColourQuads * 4;
            return offset + size <= ChunkSize ? _source.AsMemory(_chunkStart + (int)offset, size) : default;
        }
    }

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

        var vertices = ReadVertices(payload);
        var primitives = ReadPrimitives(payload);
        var animationUv = ReadAnimationUv(payload);
        var scriptTable = ReadScripts(payload);

        var cells = new MapCell[GridSide * GridSide];
        for (var i = 0; i < cells.Length; i++)
            cells[i] = new MapCell(payload.Slice((int)cellsOffset + i * MapCell.Size, MapCell.Size).ToArray());
        var source = data.ToArray();
        var chunkBytes = source.AsMemory(chunk.DataOffset, chunk.Size);
        var enemies = ReadBodyRecords(chunkBytes, 0x24, 0x58, MapEnemy.Size, "enemy", static (i, r) => new MapEnemy(i, r));
        var pickups = ReadBodyRecords(chunkBytes, 0x28, 0x5A, MapPickup.Size, "pickup", static (i, r) => new MapPickup(i, r));
        var objects = ReadBodyRecords(chunkBytes, 0x2C, 0x5C, MapObject.Size, "3D object", static (i, r) => new MapObject(i, r));
        var lifts = ReadBodyRecords(chunkBytes, 0x30, 0x60, MapLift.Size, "lift", static (i, r) => new MapLift(i, r));
        return new MapPiece(source, chunk.DataOffset, chunk.Size, cells, vertices, primitives, animationUv, scriptTable, enemies, pickups, objects, lifts);
    }

    private static T[] ReadBodyRecords<T>(ReadOnlyMemory<byte> payload, int offsetField, int countField, int size,
        string name, Func<int, ReadOnlyMemory<byte>, T> read)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload.Span[countField..]);
        if (count == 0)
            return [];
        var at = HeaderSize + (long)BinaryPrimitives.ReadUInt32LittleEndian(payload.Span[offsetField..]);
        if (at + count * size > payload.Length)
            throw new InvalidDataException($"MAP0: {count} {name} records at H+0x{at:X} run past the chunk ({payload.Length} bytes).");
        var records = new T[count];
        for (var i = 0; i < count; i++)
            records[i] = read(i, payload.Slice((int)at + i * size, size));
        return records;
    }

    private static ModelVertex[] ReadVertices(ReadOnlySpan<byte> payload)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[0x4C..]);
        if (count == 0)
            return [];
        var xy = (long)BinaryPrimitives.ReadUInt32LittleEndian(payload[0x04..]);
        var z = (long)BinaryPrimitives.ReadUInt32LittleEndian(payload[0x08..]);
        if (xy + count * 4L > payload.Length || z + count * 2L > payload.Length)
            throw new InvalidDataException($"MAP0: {count} vertices at H+0x{xy:X} / H+0x{z:X} run past the chunk ({payload.Length} bytes).");
        var result = new ModelVertex[count];
        for (var i = 0; i < count; i++)
            result[i] = new ModelVertex(
                BinaryPrimitives.ReadInt16LittleEndian(payload[(int)(xy + i * 4L)..]),
                BinaryPrimitives.ReadInt16LittleEndian(payload[(int)(xy + i * 4L + 2)..]),
                BinaryPrimitives.ReadInt16LittleEndian(payload[(int)(z + i * 2L)..]));
        return result;
    }

    private static ModelPrimitive[] ReadPrimitives(ReadOnlySpan<byte> payload)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[0x4E..]);
        if (count == 0)
            return [];
        var at = (long)BinaryPrimitives.ReadUInt32LittleEndian(payload[0x0C..]);
        if (at + count * (long)ModelPrimitive.Size > payload.Length)
            throw new InvalidDataException($"MAP0: {count} primitive records at H+0x{at:X} run past the chunk ({payload.Length} bytes).");
        var result = new ModelPrimitive[count];
        for (var i = 0; i < count; i++)
        {
            var r = payload[(int)(at + i * (long)ModelPrimitive.Size)..];
            result[i] = new ModelPrimitive(
                BinaryPrimitives.ReadUInt16LittleEndian(r), BinaryPrimitives.ReadUInt16LittleEndian(r[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(r[4..]), BinaryPrimitives.ReadUInt16LittleEndian(r[6..]),
                BinaryPrimitives.ReadUInt16LittleEndian(r[8..]), r[10], r[11]);
        }
        return result;
    }

    private static ushort[] ReadAnimationUv(ReadOnlySpan<byte> payload)
    {
        const int recordSize = 12;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[0x62..]);
        if (count == 0)
            return [];
        var at = HeaderSize + (long)BinaryPrimitives.ReadUInt32LittleEndian(payload[0x40..]); // offset relative to the body
        if (at + count * (long)recordSize > payload.Length)
            throw new InvalidDataException($"MAP0: {count} texture animation records at H+0x{at:X} run past the chunk ({payload.Length} bytes).");
        var result = new ushort[count];
        for (var i = 0; i < count; i++)
            result[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload[(int)(at + i * (long)recordSize + 6)..]);
        return result;
    }

    private static MapScript[] ReadScripts(ReadOnlySpan<byte> payload)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload[0x66..]);
        if (count == 0)
            return [];
        var at = HeaderSize + (long)BinaryPrimitives.ReadUInt32LittleEndian(payload[0x38..]); // offset relative to the body
        var result = new MapScript[count];
        for (var i = 0; i < count; i++)
        {
            if (at + 4 > payload.Length)
                throw new InvalidDataException($"MAP0: script {i} header at H+0x{at:X} runs past the chunk ({payload.Length} bytes).");
            var n = BinaryPrimitives.ReadUInt16LittleEndian(payload[(int)at..]);
            var reserved = BinaryPrimitives.ReadUInt16LittleEndian(payload[(int)(at + 2)..]);
            at += 4;
            if (at + n * 4L > payload.Length)
                throw new InvalidDataException($"MAP0: script {i} with {n} commands at H+0x{at:X} runs past the chunk ({payload.Length} bytes).");
            var commands = new ScriptCommand[n];
            for (var k = 0; k < n; k++)
            {
                var r = payload.Slice((int)at + k * 4, 4);
                commands[k] = new ScriptCommand(r[0], r[1], r[2], r[3]);
            }
            at += n * 4L;
            result[i] = new MapScript(i, reserved, commands);
        }
        return result;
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
