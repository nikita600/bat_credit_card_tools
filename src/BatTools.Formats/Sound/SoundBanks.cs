using System.Buffers.Binary;
using BatTools.Formats.Containers;

namespace BatTools.Formats.Sound;

/// <summary>
/// One 0x38 byte entry of a sound bank (<c>SfxEntry</c>, see <c>docs/file_formats/text_and_sound.md</c> in the research repo):
/// 14 little-endian words. <see cref="Raw"/> keeps all bytes.
/// </summary>
public sealed class SoundEntry(int number, int dataOffset, byte[] raw)
{
    public const int Size = 0x38;
    public const int WordCount = 14;

    /// <summary>Sound number: the first sound of the bank plus the entry index.</summary>
    public int Number { get; } = number;

    /// <summary>Offset of the entry inside the file.</summary>
    public int DataOffset { get; } = dataOffset;

    public byte[] Raw { get; } = raw;

    public uint Priority => Word(0);
    public uint Length => Word(1);

    /// <summary>Start of the sample inside the bank's sample block.</summary>
    public uint SampleOffset => Word(2);

    /// <summary>Bit 0 re-trigger, bit 1 fixed length, bit 2 endless.</summary>
    public uint Flags => Word(3);

    public uint Volume => Word(4);
    public uint Pitch => Word(5);
    public uint AttackRate => Word(6);
    public uint AttackMode => Word(7);
    public uint DecayRate => Word(8);
    public uint SustainRate => Word(9);
    public uint SustainMode => Word(10);
    public uint SustainLevel => Word(11);
    public uint ReleaseRate => Word(12);
    public uint ReleaseMode => Word(13);

    private uint Word(int index) => BinaryPrimitives.ReadUInt32LittleEndian(Raw.AsSpan(index * 4));
}

/// <summary>One chunk <c>X&lt;nnn&gt;</c>: a bank of <see cref="Entries"/> sounds numbered from <see cref="FirstSound"/>.</summary>
public sealed class SoundBank(string chunkId, int firstSound, int sampleSize, int sampleOffset, IReadOnlyList<SoundEntry> entries)
{
    public string ChunkId { get; } = chunkId;
    public int FirstSound { get; } = firstSound;

    /// <summary>Bytes of SPU ADPCM sample data.</summary>
    public int SampleSize { get; } = sampleSize;

    /// <summary>Offset of the sample data inside the file.</summary>
    public int SampleOffset { get; } = sampleOffset;

    public IReadOnlyList<SoundEntry> Entries { get; } = entries;

    /// <summary>Entries whose sample start lies outside the sample block (none on the disc).</summary>
    public int EntriesOutsideSamples => Entries.Count(e => e.SampleOffset >= SampleSize);
}

/// <summary>
/// A <c>FORM SFX0</c>: sound banks as chunks <c>X000</c>.. with {u32 count, u32 size, count x 0x38 entries, samples}.
/// The source bytes are kept, so <see cref="Write"/> reproduces the form.
/// </summary>
public sealed class SoundBanks
{
    public const string SubType = "SFX0";
    private const int HeaderSize = 8;

    private readonly byte[] _source;

    private SoundBanks(byte[] source, IReadOnlyList<SoundBank> banks)
    {
        _source = source;
        Banks = banks;
    }

    public IReadOnlyList<SoundBank> Banks { get; }

    public static bool IsSoundForm(ReadOnlySpan<byte> header) =>
        header.Length >= IffForm.HeaderSize && IffForm.IsForm(header) && header.Slice(8, 4).SequenceEqual("SFX0"u8);

    public static SoundBanks Read(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != SubType)
            throw new InvalidDataException($"SFX0: form subtype at offset 0x8 is '{form.SubType}', expected '{SubType}'.");

        var banks = new List<SoundBank>();
        foreach (var chunk in form.Chunks)
        {
            if (chunk.Id[0] != 'X' || !int.TryParse(chunk.Id.AsSpan(1), System.Globalization.NumberStyles.None, null, out var first))
                throw new InvalidDataException($"SFX0: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X} is not named 'X' and a number.");
            if (chunk.Size < HeaderSize)
                throw new InvalidDataException($"SFX0: chunk '{chunk.Id}' is too short ({chunk.Size} bytes).");

            var payload = data.Slice(chunk.DataOffset, chunk.Size);
            var count = BinaryPrimitives.ReadInt32LittleEndian(payload);
            var size = BinaryPrimitives.ReadInt32LittleEndian(payload[4..]);
            if (count < 0 || size < 0 || HeaderSize + (long)count * SoundEntry.Size + size != chunk.Size)
                throw new InvalidDataException(
                    $"SFX0: chunk '{chunk.Id}': 8 + {count} x 0x38 + {size} does not equal the chunk size {chunk.Size}.");

            var entries = new SoundEntry[count];
            for (var i = 0; i < count; i++)
            {
                var offset = chunk.DataOffset + HeaderSize + i * SoundEntry.Size;
                entries[i] = new SoundEntry(first + i, offset, data.Slice(offset, SoundEntry.Size).ToArray());
            }
            banks.Add(new SoundBank(chunk.Id, first, size, chunk.DataOffset + HeaderSize + count * SoundEntry.Size, entries));
        }
        return new SoundBanks(data.ToArray(), banks);
    }

    /// <summary>The form with the (possibly edited) entry bytes; equals the input of <see cref="Read"/> when nothing changed.</summary>
    public byte[] Write()
    {
        var result = (byte[])_source.Clone();
        foreach (var entry in Banks.SelectMany(b => b.Entries))
            entry.Raw.CopyTo(result, entry.DataOffset);
        return result;
    }
}
