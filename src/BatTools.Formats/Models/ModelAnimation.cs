using System.Buffers.Binary;
using System.Globalization;

namespace BatTools.Formats.Models;

/// <summary>A key list record: the frame of a key and its three event bytes (0 = none).</summary>
public readonly record struct AnimationKey(byte Frame, byte Event0, byte Event1, byte Event2)
{
    /// <summary>The non-zero event bytes.</summary>
    public IEnumerable<byte> Events => new[] { Event0, Event1, Event2 }.Where(e => e != 0);
}

/// <summary>What the game does with an event byte of a key (<c>func_8002847C</c>, "Event bytes" in <c>models.md</c>).</summary>
public static class AnimationEvents
{
    public static string Describe(byte e) => e switch
    {
        _ when (e & 0xF0) == 0x90 => $"set event bit {e & 0xF}",
        _ when (e & 0xF0) == 0xB0 => $"clear event bit {e & 0xF}",
        0x41 => "set actor flag 0x400",
        0x42 => "clear actor flag 0x400",
        0x15 => "set actor flag 0x08",
        0x1D => "set actor flag 0x08 and a timer",
        0x1E => "set actor flag 0x40",
        0xFC => "global mode 1",
        0xFD => "global mode 2",
        0xFE => "call func_8009B030, set actor flag 0x100",
        (byte)'C' => "'C': contact frame marker [guess]",
        _ => $"event slot value 0x{e:X2}",
    };
}

/// <summary>
/// The two keys around a frame and the frames they sit on: <c>r1, r2, r3, r4</c> of <c>func_800286A4</c>. <see cref="From"/> equals
/// <see cref="To"/> when there is nothing to blend (a chunk without key list, or a frame past the last key).
/// </summary>
public readonly record struct KeySegment(int From, int To, int FromFrame, int ToFrame)
{
    /// <summary>Blend weight of the <see cref="To"/> pose in 1/4096 at <paramref name="frame"/>, as <c>func_8002880C</c> computes it.</summary>
    public int Weight(int frame) =>
        From == To || frame <= FromFrame ? 0 : frame >= ToFrame ? 4096 : 4096 / (ToFrame - FromFrame + 1) * (frame - FromFrame);
}

/// <summary>One track: <c>s16 stride, u16 base, u16 scale, u8 samples[keys]</c>; translation tracks read s16 values from +2 instead.</summary>
/// <param name="Offset">Offset of the track inside the chunk.</param>
/// <param name="Length">Bytes up to the next track (the stride; the last track runs to the chunk end).</param>
public readonly record struct AnimationTrack(int Offset, int Length, ushort Base, ushort Scale);

/// <summary>
/// An <c>N&lt;nnn&gt;</c> animation chunk (see "Animation chunk" in <c>models.md</c>): header, optional key list, then a chain of tracks
/// that the skeleton's bone commands consume in order. The id number is the animation id, not a model number.
/// The source bytes are kept, so <see cref="Write"/> reproduces the chunk.
/// </summary>
public sealed class ModelAnimation
{
    public const int HeaderSize = 0x10;

    private readonly byte[] _source;

    private ModelAnimation(string id, byte[] source, ushort[] motion, int frames, int keys, int speed, IReadOnlyList<AnimationKey> keyList,
        IReadOnlyList<AnimationTrack> tracks, string? problem)
    {
        Problem = problem;
        Id = id;
        _source = source;
        Motion = motion;
        Frames = frames;
        Keys = keys;
        Speed = speed;
        KeyList = keyList;
        Tracks = tracks;
    }

    public string Id { get; }

    /// <summary>Animation id from the chunk id (decimal).</summary>
    public int Number => int.Parse(Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The four big endian halfwords at 0x0: two angles of the ground speed, an attack timing in frames, and an unused 0.</summary>
    public IReadOnlyList<ushort> Motion { get; }

    public int Frames { get; }

    /// <summary>Number of keys; each track holds one sample per key.</summary>
    public int Keys { get; }

    public int Speed { get; }

    /// <summary>Empty when <c>Keys == Frames</c> (then key <c>k</c> is frame <c>k</c>).</summary>
    public IReadOnlyList<AnimationKey> KeyList { get; }

    /// <summary>Empty when <see cref="Problem"/> is set.</summary>
    public IReadOnlyList<AnimationTrack> Tracks { get; }

    /// <summary>
    /// Why the track chain could not be read, null when it can. On the NTSC-U disc 10 of the 1769 chunks do not follow the layout
    /// (extra bytes in front of the first track; the game's own track walk would not work on them, so they are probably unused).
    /// They are kept as raw bytes and have no tracks.
    /// </summary>
    public string? Problem { get; }

    public int ChunkSize => _source.Length;

    /// <summary>
    /// The keys to pose and blend at <paramref name="frame"/>: the last key at or before it and the first one after it (the game looks
    /// for the first key whose frame is greater). Without a key list every frame is a key. On the disc the first key is at frame 0 and
    /// the last at <see cref="Frames"/>, so a frame below <see cref="Frames"/> always has a next key.
    /// </summary>
    public KeySegment SegmentAt(int frame)
    {
        if (KeyList.Count == 0)
        {
            var key = Math.Clamp(frame, 0, Math.Max(Keys - 1, 0));
            return new KeySegment(key, key, key, key);
        }
        var next = 0;
        while (next < KeyList.Count && KeyList[next].Frame <= frame)
            next++;
        if (next == 0)
            return new KeySegment(0, 0, KeyList[0].Frame, KeyList[0].Frame);
        if (next == KeyList.Count)
            return new KeySegment(next - 1, next - 1, KeyList[next - 1].Frame, KeyList[next - 1].Frame);
        return new KeySegment(next - 1, next, KeyList[next - 1].Frame, KeyList[next].Frame);
    }

    /// <summary>Frame of key <paramref name="key"/>.</summary>
    public int FrameOf(int key) => KeyList.Count == 0 ? key : KeyList[key].Frame;

    public static ModelAnimation Read(string id, ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
            throw new InvalidDataException($"{id}: 0x{data.Length:X} bytes, shorter than the 0x{HeaderSize:X} byte header.");
        var motion = new ushort[4];
        for (var i = 0; i < 4; i++)
            motion[i] = BinaryPrimitives.ReadUInt16BigEndian(data[(i * 2)..]);
        int frames = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        int keys = BinaryPrimitives.ReadUInt16LittleEndian(data[0xA..]);
        int speed = BinaryPrimitives.ReadUInt16LittleEndian(data[0xC..]);
        int trackCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0xE..]);

        var position = HeaderSize;
        var keyList = new List<AnimationKey>();
        if (keys != frames)
        {
            if (position + keys * 4 > data.Length)
                throw new InvalidDataException($"{id}: key list of {keys} records at 0x{position:X} runs past the chunk end (0x{data.Length:X}).");
            for (var k = 0; k < keys; k++)
                keyList.Add(new AnimationKey(data[position + k * 4], data[position + k * 4 + 1], data[position + k * 4 + 2], data[position + k * 4 + 3]));
            position += keys * 4;
        }

        var tracks = new List<AnimationTrack>(trackCount);
        var problem = ReadTracks(id, data, position, trackCount, tracks);
        if (problem is not null)
            tracks.Clear();
        return new ModelAnimation(id, data.ToArray(), motion, frames, keys, speed, keyList, tracks, problem);
    }

    /// <summary>
    /// Walks the chain <c>position += stride</c>. A track needs at least 4 bytes (a translation track of one key); the stride of
    /// the last track is 0 and it runs to the chunk end. Returns the first problem found, null when the chain is sound.
    /// </summary>
    private static string? ReadTracks(string id, ReadOnlySpan<byte> data, int position, int trackCount, List<AnimationTrack> tracks)
    {
        for (var t = 0; t < trackCount; t++)
        {
            if (position + 6 > data.Length)
                return $"track {t} at 0x{position:X} runs past the chunk end (0x{data.Length:X})";
            int stride = BinaryPrimitives.ReadInt16LittleEndian(data[position..]);
            var last = t == trackCount - 1;
            if (!last && stride < 4)
                return $"track {t} at 0x{position:X} has stride {stride}";
            var length = last ? data.Length - position : stride;
            if (position + length > data.Length)
                return $"track {t} at 0x{position:X} with stride {stride} runs past the chunk end (0x{data.Length:X})";
            tracks.Add(new AnimationTrack(position, length,
                BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 2)..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(position + 4)..])));
            position += length;
        }
        return null;
    }

    /// <summary>The chunk bytes; equals the input of <see cref="Read"/> (nothing is editable yet).</summary>
    public byte[] Write() => (byte[])_source.Clone();

    /// <summary><c>base + (sample * scale &gt;&gt; 8)</c> of track <paramref name="track"/> at <paramref name="key"/> (<c>TRACK_SUM</c>); 0 past the track.</summary>
    public int Sum(int track, int key)
    {
        var t = Tracks[track];
        if (6 + key >= t.Length)
            return 0;
        return t.Base + ((_source[t.Offset + 6 + key] * t.Scale) >> 8);
    }

    /// <summary>The 12-bit angle of a sample (<c>TRACK_ANGLE</c>): the 16-bit sum shifted right by 4.</summary>
    public int Angle(int track, int key) => (Sum(track, key) & 0xFFFF) >> 4;

    /// <summary>The signed angle of the three-angle command 9: <c>(s16)sum &gt;&gt; 4</c>.</summary>
    public int SignedAngle(int track, int key) => (short)Sum(track, key) >> 4;

    /// <summary>A translation value (<c>TRACK_MOVE</c>): the s16 at <c>+2 + 2 * key</c> shifted left by 6; 0 past the track.</summary>
    public int Move(int track, int key)
    {
        var t = Tracks[track];
        var at = 2 + 2 * key;
        if (at + 2 > t.Length)
            return 0;
        return BinaryPrimitives.ReadInt16LittleEndian(_source.AsSpan(t.Offset + at)) << 6;
    }
}
