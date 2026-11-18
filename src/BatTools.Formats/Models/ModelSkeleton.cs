using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace BatTools.Formats.Models;

/// <summary>
/// One bone of a skeleton (see "Skeleton S chunk" in <c>models.md</c>). Bone 0 is the root: it has no parent, no matrices in the file
/// (<see cref="Local"/> and <see cref="After"/> are the identity) and its commands live in the chunk header.
/// </summary>
/// <param name="Index">Bone number, 0 = root.</param>
/// <param name="Name">Name from the string list behind the bones (bone 1 gets the first), null when the list is shorter.</param>
/// <param name="Parent">Index of the parent bone, -1 for the root. The file stores <c>parent - 1</c> (the game reads <c>bones[stored + 1]</c>).</param>
/// <param name="Commands">Bone commands 0-10, each consumes the next track(s) of an animation chunk.</param>
/// <param name="Local">Matrix applied after the parent's matrix (+0x08).</param>
/// <param name="After">Matrix applied after the commands (+0x28).</param>
/// <param name="Axis">Axis of command 6 (+0x48, three s16).</param>
public sealed record SkeletonBone(
    int Index, string? Name, int Parent, IReadOnlyList<byte> Commands, FixedMatrix Local, FixedMatrix After, IReadOnlyList<short> Axis)
{
    /// <summary>Tracks the commands consume: 3 for the commands 7-10 (translation and rotation triples), 1 for every other.</summary>
    public int TrackCount => Commands.Sum(c => c is >= 7 and <= 10 ? 3 : 1);
}

/// <summary>
/// An <c>S&lt;nnn&gt;</c> chunk: bone records of 0x50 bytes (bone 0 is the header), then the bone names as zero-terminated strings
/// (found on the disc: all 148 chunks, e.g. <c>lhipjoint lfemur ltibia lfoot ... rfingers</c>). The source bytes are kept, so
/// <see cref="Write"/> reproduces the chunk.
/// </summary>
public sealed class ModelSkeleton
{
    public const int BoneSize = 0x50;
    public const int MaxBones = 0x20;

    private readonly byte[] _source;

    private ModelSkeleton(string id, byte[] source, IReadOnlyList<SkeletonBone> bones, IReadOnlyList<string> names)
    {
        Id = id;
        _source = source;
        Bones = bones;
        Names = names;
    }

    public string Id { get; }

    /// <summary>Model number from the id (decimal): the skeleton belongs to the mesh and skin with the same number.</summary>
    public int Number => int.Parse(Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>All bones, root first. <c>Bones.Count == count + 1</c> with <c>count</c> from the header.</summary>
    public IReadOnlyList<SkeletonBone> Bones { get; }

    /// <summary>The name strings that follow the bone records (names of bones 1, 2, ...).</summary>
    public IReadOnlyList<string> Names { get; }

    public int ChunkSize => _source.Length;

    /// <summary>Tracks an animation must have to pose this skeleton (67 or 84 on the disc).</summary>
    public int TrackCount => Bones.Sum(b => b.TrackCount);

    public static ModelSkeleton Read(string id, ReadOnlySpan<byte> data)
    {
        if (data.Length < BoneSize)
            throw new InvalidDataException($"{id}: 0x{data.Length:X} bytes, shorter than the 0x{BoneSize:X} byte header.");
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (count >= MaxBones)
            throw new InvalidDataException($"{id}: bone count {count} at 0x4 is not below 0x{MaxBones:X}.");
        var recordsEnd = BoneSize * (count + 1);
        if (recordsEnd > data.Length)
            throw new InvalidDataException($"{id}: {count} bones at 0x4 need 0x{recordsEnd:X} bytes, chunk has 0x{data.Length:X}.");

        var names = ReadNames(data[recordsEnd..]);
        var bones = new List<SkeletonBone>(count + 1);
        for (var i = 0; i <= count; i++)
        {
            var record = data.Slice(BoneSize * i, BoneSize);
            var axis = new short[3];
            for (var k = 0; k < 3; k++)
                axis[k] = BinaryPrimitives.ReadInt16LittleEndian(record[(0x48 + k * 2)..]);
            string? name = i > 0 && i - 1 < names.Count ? names[i - 1] : null;

            if (i == 0)
            {
                var ncmd = record[8];
                if (9 + ncmd > BoneSize)
                    throw new InvalidDataException($"{id}: root has {ncmd} commands at 0x8, they do not fit the header.");
                bones.Add(new SkeletonBone(0, name, -1, record.Slice(9, ncmd).ToArray(), FixedMatrix.Identity, FixedMatrix.Identity, axis));
                continue;
            }

            var parent = BinaryPrimitives.ReadInt16LittleEndian(record) + 1;
            if (parent < 0 || parent >= i)
                throw new InvalidDataException($"{id}: bone {i} names parent {parent - 1} at 0x{BoneSize * i:X}, which is not an earlier bone.");
            var commands = record[3];
            if (commands > 4)
                throw new InvalidDataException($"{id}: bone {i} has {commands} commands at 0x{BoneSize * i + 3:X}, at most 4 fit.");
            bones.Add(new SkeletonBone(i, name, parent, record.Slice(4, commands).ToArray(),
                FixedMatrix.Read(record[0x08..]), FixedMatrix.Read(record[0x28..]), axis));
        }
        return new ModelSkeleton(id, data.ToArray(), bones, names);
    }

    /// <summary>The chunk bytes; equals the input of <see cref="Read"/> (nothing is editable yet).</summary>
    public byte[] Write() => (byte[])_source.Clone();

    private static List<string> ReadNames(ReadOnlySpan<byte> tail)
    {
        var names = new List<string>();
        var start = 0;
        for (var i = 0; i < tail.Length; i++)
        {
            if (tail[i] != 0)
                continue;
            if (i > start)
                names.Add(Encoding.ASCII.GetString(tail[start..i]));
            start = i + 1;
        }
        return names;
    }
}
