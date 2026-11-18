using System.Buffers.Binary;
using System.Globalization;

namespace BatTools.Formats.Models;

/// <summary>A vertex that a bone blends in (<c>{u16 vertex, u16 weight}</c>); <c>weight &gt;&gt; 4</c> is the share of the bone's own transform in 1/4096.</summary>
public readonly record struct SkinBlend(ushort Vertex, ushort Weight)
{
    public double Share => (Weight >> 4) / 4096.0;
}

/// <summary>One bone record of a skin chunk (8 bytes + 4 per blended vertex).</summary>
/// <param name="Count">Vertices that belong rigidly to this bone: <c>First .. First + Count - 1</c>.</param>
/// <param name="Index">Bone number field (0, 1, 2, ...), not read by the game.</param>
/// <param name="First">First vertex of the run (0xFFFF in an empty record).</param>
/// <param name="Blended">Vertices transformed a second time by this bone's matrix and mixed with the first result.</param>
public sealed record SkinBone(int Count, int Index, int First, IReadOnlyList<SkinBlend> Blended);

/// <summary>
/// A <c>W&lt;nnn&gt;</c> ("WEI") chunk: which vertices of the mesh with the same number follow which bone. Record <c>k</c> uses the
/// matrix of skeleton bone <c>k + 1</c> (the root has no vertices). The source bytes are kept, so <see cref="Write"/> reproduces the chunk.
/// </summary>
public sealed class ModelSkin
{
    public const int HeaderSize = 8;
    private static readonly byte[] Magic = [(byte)'W', (byte)'E', (byte)'I', 0x05, 0x00];

    private readonly byte[] _source;

    private ModelSkin(string id, byte[] source, IReadOnlyList<SkinBone> bones)
    {
        Id = id;
        _source = source;
        Bones = bones;
    }

    public string Id { get; }

    public int Number => int.Parse(Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);

    public IReadOnlyList<SkinBone> Bones { get; }

    public int ChunkSize => _source.Length;

    public static ModelSkin Read(string id, ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"{id}: 0x{data.Length:X} bytes, shorter than the 0x{HeaderSize:X} byte header.");
        if (!data[..Magic.Length].SequenceEqual(Magic))
            throw new InvalidDataException($"{id}: magic at 0x0 is not 'WEI' 05 00 (the game does not read it, all 148 chunks on the disc have it).");
        int boneCount = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);

        var bones = new List<SkinBone>(boneCount);
        var position = HeaderSize;
        for (var i = 0; i < boneCount; i++)
        {
            if (position + 8 > data.Length)
                throw new InvalidDataException($"{id}: bone record {i} at 0x{position:X} runs past the chunk end (0x{data.Length:X}).");
            int count = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
            int blends = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 2)..]);
            int index = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 4)..]);
            int first = BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 6)..]);
            var end = position + 8 + blends * 4;
            if (end > data.Length)
                throw new InvalidDataException($"{id}: bone record {i} at 0x{position:X} has {blends} blended vertices and runs past the chunk end (0x{data.Length:X}).");
            var blended = new SkinBlend[blends];
            for (var k = 0; k < blends; k++)
                blended[k] = new SkinBlend(
                    BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 8 + k * 4)..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 10 + k * 4)..]));
            bones.Add(new SkinBone(count, index, first, blended));
            position = end;
        }
        if (position != data.Length)
            throw new InvalidDataException($"{id}: the {boneCount} bone records end at 0x{position:X}, the chunk at 0x{data.Length:X}.");
        return new ModelSkin(id, data.ToArray(), bones);
    }

    /// <summary>The chunk bytes; equals the input of <see cref="Read"/> (nothing is editable yet).</summary>
    public byte[] Write() => (byte[])_source.Clone();

    /// <summary>
    /// For each of <paramref name="vertexCount"/> vertices the skin record whose run contains it, -1 when no run does.
    /// Throws when runs overlap or point past the vertex list (the research notes say they partition the vertices).
    /// </summary>
    public int[] OwnerOfVertices(int vertexCount)
    {
        var owner = new int[vertexCount];
        Array.Fill(owner, -1);
        for (var b = 0; b < Bones.Count; b++)
        {
            var bone = Bones[b];
            if (bone.Count == 0)
                continue; // an empty record: its first vertex is 0xFFFF
            if (bone.First + bone.Count > vertexCount)
                throw new InvalidDataException($"{Id}: bone record {b} covers vertices {bone.First}..{bone.First + bone.Count - 1}, the mesh has {vertexCount}.");
            for (var v = bone.First; v < bone.First + bone.Count; v++)
            {
                if (owner[v] >= 0)
                    throw new InvalidDataException($"{Id}: vertex {v} belongs to bone records {owner[v]} and {b}.");
                owner[v] = b;
            }
        }
        return owner;
    }
}
