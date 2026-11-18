using System.Buffers.Binary;
using System.Globalization;
using BatTools.Formats.Containers;

namespace BatTools.Formats.Models;

/// <summary>What a primitive record draws, from its handler number (see "Primitive records" in <c>models.md</c>).</summary>
public enum PrimitiveShape
{
    /// <summary>Textured quad: vertices <c>v[0..3]</c>.</summary>
    Quad,

    /// <summary>Textured triangle: vertices <c>v[0..2]</c>.</summary>
    Triangle,

    /// <summary>Handler 0x1A (draws nothing) or one that is never called (0x11, 0x1C).</summary>
    None,
}

/// <summary>One 12-byte render command of a model (<c>Core_Render</c>). All fields are kept as stored.</summary>
public readonly record struct ModelPrimitive(ushort V0, ushort V1, ushort V2, ushort V3, ushort Uv, byte Op, byte Handler)
{
    public const int Size = 12;

    /// <summary>Bit 7 of <see cref="Op"/>: the last command of the list.</summary>
    public bool IsLast => (Op & 0x80) != 0;

    /// <summary>Low 7 bits of <see cref="Op"/>: colour index handed to the handler.</summary>
    public int ColourIndex => Op & 0x7F;

    /// <summary>uv table page, <c>uv &gt;&gt; 13</c> (models use page 0).</summary>
    public int UvPage => Uv >> 13;

    /// <summary>Record number in the uv table, <c>uv &amp; 0x1FFF</c>.</summary>
    public int UvIndex => Uv & 0x1FFF;

    /// <summary>Bit 15 of <c>v[3]</c> switches the colour source to the global table; it is masked off before the vertex lookup.</summary>
    public int Vertex3 => V3 & 0x7FFF;

    /// <summary>Handler entry actually used: numbers of 0x71 and more are drawn as entry 0x2C.</summary>
    public int EffectiveHandler => Handler >= 0x71 ? 0x2C : Handler;

    public PrimitiveShape Shape => ShapeOf(EffectiveHandler);

    /// <summary>Odd entries 0x01-0x0F, 0x31-0x3B and 0x47-0x5D are triangles; 0x1A, 0x11 and 0x1C draw nothing; the rest are quads.</summary>
    public static PrimitiveShape ShapeOf(int handler)
    {
        if (handler is 0x1A or 0x11 or 0x1C)
            return PrimitiveShape.None;
        var odd = (handler & 1) != 0;
        if (odd && (handler is <= 0x0F or (>= 0x31 and <= 0x3B) or (>= 0x47 and <= 0x5D)))
            return PrimitiveShape.Triangle;
        return PrimitiveShape.Quad;
    }
}

/// <summary>A model vertex in the units of the file (s16 each).</summary>
public readonly record struct ModelVertex(short X, short Y, short Z);

/// <summary>
/// An <c>M&lt;nnn&gt;</c> or <c>O&lt;nnn&gt;</c> chunk: header, primitive records, vertices and attachment points
/// (see <c>docs/file_formats/models.md</c> in the research repo). The source bytes are kept, so <see cref="Write"/> reproduces
/// the chunk, including the header fields without a known meaning.
/// </summary>
public sealed class ModelMesh
{
    public const int HeaderSize = 0x14;

    private readonly byte[] _source;

    private ModelMesh(string id, byte[] source, int flagNibble, byte texture, short[] bounds,
        IReadOnlyList<ModelPrimitive> primitives, IReadOnlyList<ModelVertex> vertices, IReadOnlyList<ushort> points)
    {
        Id = id;
        _source = source;
        FlagNibble = flagNibble;
        TextureSet = (char)texture;
        Bounds = bounds;
        Primitives = primitives;
        Vertices = vertices;
        AttachmentPoints = points;
    }

    /// <summary>Chunk id, e.g. <c>M012</c>.</summary>
    public string Id { get; }

    /// <summary>Model number from the id (decimal).</summary>
    public int Number => int.Parse(Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary><c>O</c> chunks have the same layout; the game scales their bounds by 14 on load.</summary>
    public bool IsBig => Id[0] == 'O';

    /// <summary>Bits 12-15 of the first halfword (bits 12-14 go to the model entry flags, no reader known).</summary>
    public int FlagNibble { get; }

    /// <summary>Texture set letter at +0x04 (selects the page of the model).</summary>
    public char TextureSet { get; }

    /// <summary>Six s16 at +0x06: box size X, Y, Z, then <c>(-max x, max y, -max z)</c>.</summary>
    public IReadOnlyList<short> Bounds { get; }

    public IReadOnlyList<ModelPrimitive> Primitives { get; }
    public IReadOnlyList<ModelVertex> Vertices { get; }

    /// <summary>Vertex numbers that mark attachment points (the trailing array of the chunk).</summary>
    public IReadOnlyList<ushort> AttachmentPoints { get; }

    public int ChunkSize => _source.Length;

    /// <summary>Primitives per shape, for the summary line.</summary>
    public int Count(PrimitiveShape shape) => Primitives.Count(p => p.Shape == shape);

    public static ModelMesh Read(string id, ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"{id}: 0x{data.Length:X} bytes, shorter than the 0x{HeaderSize:X} byte header.");
        var first = BinaryPrimitives.ReadUInt16LittleEndian(data);
        var count = first & 0x0FFF;
        var size = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        var points = BinaryPrimitives.ReadUInt16LittleEndian(data[0x12..]);
        var expected = HeaderSize + size * ModelPrimitive.Size + count * 6 + points * 2;
        if (data.Length != expected && data.Length != expected + 2)
            throw new InvalidDataException(
                $"{id}: {count} vertices at 0x0, {size} primitives at 0x2 and {points} points at 0x12 need 0x{expected:X} bytes (plus 0 or 2 padding), chunk has 0x{data.Length:X}.");

        var bounds = new short[6];
        for (var i = 0; i < bounds.Length; i++)
            bounds[i] = BinaryPrimitives.ReadInt16LittleEndian(data[(6 + i * 2)..]);

        var primitives = new ModelPrimitive[size];
        for (var i = 0; i < size; i++)
        {
            var r = data[(HeaderSize + i * ModelPrimitive.Size)..];
            primitives[i] = new ModelPrimitive(
                BinaryPrimitives.ReadUInt16LittleEndian(r), BinaryPrimitives.ReadUInt16LittleEndian(r[2..]),
                BinaryPrimitives.ReadUInt16LittleEndian(r[4..]), BinaryPrimitives.ReadUInt16LittleEndian(r[6..]),
                BinaryPrimitives.ReadUInt16LittleEndian(r[8..]), r[10], r[11]);
        }

        var xyAt = HeaderSize + size * ModelPrimitive.Size;
        var zAt = xyAt + count * 4;
        var vertices = new ModelVertex[count];
        for (var i = 0; i < count; i++)
            vertices[i] = new ModelVertex(
                BinaryPrimitives.ReadInt16LittleEndian(data[(xyAt + i * 4)..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[(xyAt + i * 4 + 2)..]),
                BinaryPrimitives.ReadInt16LittleEndian(data[(zAt + i * 2)..]));

        var pointsAt = zAt + count * 2;
        var attachment = new ushort[points];
        for (var i = 0; i < points; i++)
            attachment[i] = BinaryPrimitives.ReadUInt16LittleEndian(data[(pointsAt + i * 2)..]);

        return new ModelMesh(id, data.ToArray(), first >> 12, data[4], bounds, primitives, vertices, attachment);
    }

    /// <summary>The chunk bytes; equals the input of <see cref="Read"/> (nothing is editable yet).</summary>
    public byte[] Write() => (byte[])_source.Clone();
}

/// <summary>A chunk of a model form that no reader knows (none on the disc), listed only.</summary>
public sealed record ModelOtherChunk(string Id, int Size);

/// <summary>
/// <c>FORM MODL</c>: the meshes (<c>M</c> / <c>O</c> chunks), skeletons (<c>S</c>), skins (<c>W</c>) and animations (<c>N</c>).
/// A skeleton and a skin belong to the mesh with the same number.
/// </summary>
public sealed class ModelForm
{
    public const string SubType = "MODL";

    private ModelForm(IReadOnlyList<ModelMesh> meshes, IReadOnlyList<ModelSkeleton> skeletons, IReadOnlyList<ModelSkin> skins,
        IReadOnlyList<ModelAnimation> animations, IReadOnlyList<ModelOtherChunk> others)
    {
        Meshes = meshes;
        Skeletons = skeletons;
        Skins = skins;
        Animations = animations;
        Others = others;
    }

    public IReadOnlyList<ModelMesh> Meshes { get; }
    public IReadOnlyList<ModelSkeleton> Skeletons { get; }
    public IReadOnlyList<ModelSkin> Skins { get; }
    public IReadOnlyList<ModelAnimation> Animations { get; }
    public IReadOnlyList<ModelOtherChunk> Others { get; }

    public ModelSkeleton? SkeletonOf(ModelMesh mesh) => Skeletons.FirstOrDefault(s => s.Number == mesh.Number);
    public ModelSkin? SkinOf(ModelMesh mesh) => Skins.FirstOrDefault(s => s.Number == mesh.Number);

    public static bool IsModelForm(ReadOnlySpan<byte> data) =>
        data.Length >= IffForm.HeaderSize && IffForm.IsForm(data) && data.Slice(8, 4).SequenceEqual("MODL"u8);

    public static ModelForm Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"MODL: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");
        var meshes = new List<ModelMesh>();
        var skeletons = new List<ModelSkeleton>();
        var skins = new List<ModelSkin>();
        var animations = new List<ModelAnimation>();
        var others = new List<ModelOtherChunk>();
        foreach (var chunk in form.Chunks)
        {
            var numbered = chunk.Id is [_, >= '0' and <= '9', >= '0' and <= '9', >= '0' and <= '9'];
            var body = data.Slice(chunk.DataOffset, chunk.Size);
            try
            {
                switch (numbered ? chunk.Id[0] : ' ')
                {
                    case 'M' or 'O': meshes.Add(ModelMesh.Read(chunk.Id, body)); break;
                    case 'S': skeletons.Add(ModelSkeleton.Read(chunk.Id, body)); break;
                    case 'W': skins.Add(ModelSkin.Read(chunk.Id, body)); break;
                    case 'N': animations.Add(ModelAnimation.Read(chunk.Id, body)); break;
                    default: others.Add(new ModelOtherChunk(chunk.Id, chunk.Size)); break;
                }
            }
            catch (InvalidDataException exception)
            {
                throw new InvalidDataException($"MODL: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X}: {exception.Message}", exception);
            }
        }
        return new ModelForm(meshes, skeletons, skins, animations, others);
    }
}
