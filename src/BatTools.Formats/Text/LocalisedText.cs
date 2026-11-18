using System.Text;
using System.Text.RegularExpressions;
using BatTools.Formats.Compression;

namespace BatTools.Formats.Text;

/// <summary>
/// A localisation text sub file <c>&lt;LANG&gt;&lt;kind&gt;</c> (see <c>docs/file_formats/text_and_sound.md</c> in the research repo):
/// strings ended by <c>0x00</c>, no offset table; an empty string (two zero bytes in a row, or the zero padding) ends the file.
/// Bytes are glyph numbers of the game font, not characters; they are kept as bytes.
/// </summary>
public sealed partial class LocalisedText
{
    private LocalisedText(string language, char kind, IReadOnlyList<byte[]> strings, bool lastUnterminated, bool hasEndMarker, byte[] tail)
    {
        Language = language;
        Kind = kind;
        Strings = strings;
        _lastUnterminated = lastUnterminated;
        _hasEndMarker = hasEndMarker;
        Tail = tail;
    }

    private readonly bool _lastUnterminated;
    private readonly bool _hasEndMarker;

    /// <summary>The first three characters of the sub file name, e.g. <c>ENG</c>.</summary>
    public string Language { get; }

    /// <summary>The fourth character: a digit in district archives and <c>CLUE.MCD</c>, <c>E</c> / <c>F</c> in <c>FRONTEND.MCD</c>, <c>G</c> in <c>INGAME.MCD</c>.</summary>
    public char Kind { get; }

    /// <summary>The strings without their terminating zero byte.</summary>
    public IReadOnlyList<byte[]> Strings { get; }

    /// <summary>Bytes after the empty string that ends the file (zero padding of the sector).</summary>
    public byte[] Tail { get; }

    /// <summary>
    /// True for a text sub file name: one of the seven language prefixes and a kind character. Packed files with the same
    /// names (the loading pictures of <c>D?_LOAD.MCD</c>) start with an LZNP header and are excluded through <paramref name="header"/>.
    /// </summary>
    public static bool IsTextFile(string name, ReadOnlySpan<byte> header) =>
        NamePattern().IsMatch(name) && !LznpDecoder.HasHeader(header);

    public static LocalisedText Read(string name, ReadOnlySpan<byte> data)
    {
        var match = NamePattern().Match(name);
        if (!match.Success)
            throw new InvalidDataException($"Text: '{name}' is not a text sub file name (<LANG><kind>).");

        var strings = new List<byte[]>();
        var position = 0;
        var lastUnterminated = false;
        var hasEndMarker = false;
        while (position < data.Length)
        {
            var length = data[position..].IndexOf((byte)0);
            if (length < 0)
            {
                strings.Add(data[position..].ToArray());
                position = data.Length;
                lastUnterminated = true;
                break;
            }
            if (length == 0)
            {
                hasEndMarker = true; // the zero after the previous string's terminator: an empty string ends the file
                position++;
                break;
            }
            strings.Add(data.Slice(position, length).ToArray());
            position += length + 1;
        }
        return new LocalisedText(match.Groups[1].Value.ToUpperInvariant(), char.ToUpperInvariant(match.Groups[2].Value[0]),
            strings, lastUnterminated, hasEndMarker, data[position..].ToArray());
    }

    /// <summary>Serialises the strings, the end marker and the tail; equals the bytes given to <see cref="Read"/>.</summary>
    public byte[] Write()
    {
        var result = new List<byte>();
        for (var i = 0; i < Strings.Count; i++)
        {
            result.AddRange(Strings[i]);
            if (!(_lastUnterminated && i == Strings.Count - 1))
                result.Add(0);
        }
        if (_hasEndMarker)
            result.Add(0);
        result.AddRange(Tail);
        return result.ToArray();
    }

    /// <summary>
    /// A readable form of a string for a viewer: printable ASCII as it is, <c>\n</c> and <c>\t</c> for the control codes,
    /// every other byte as <c>&lt;XX&gt;</c> (a glyph number; the font has no encoding table).
    /// </summary>
    public static string Display(ReadOnlySpan<byte> text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var b in text)
        {
            switch (b)
            {
                case 0x0A:
                    result.Append("\\n");
                    break;
                case 0x09:
                    result.Append("\\t");
                    break;
                case >= 0x20 and < 0x7F:
                    result.Append((char)b);
                    break;
                default:
                    result.Append('<').Append(b.ToString("X2")).Append('>');
                    break;
            }
        }
        return result.ToString();
    }

    [GeneratedRegex(@"^(ENG|GER|SPA|ITA|FRE|AME|JAP)([0-9EFG])$", RegexOptions.IgnoreCase)]
    private static partial Regex NamePattern();
}
