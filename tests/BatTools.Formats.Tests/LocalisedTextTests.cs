using System.Text;
using BatTools.Formats.Text;
using Xunit;

namespace BatTools.Formats.Tests;

public class LocalisedTextTests
{
    private static byte[] Bytes(params object[] parts) =>
        parts.SelectMany(p => p is string s ? Encoding.ASCII.GetBytes(s) : [(byte)(int)p]).ToArray();

    [Fact]
    public void SplitsStringsAndStopsAtTheEmptyString()
    {
        // "Hi" 0, "A\nB" 0, empty (0), padding.
        var data = Bytes("Hi", 0, "A", 0x0A, "B", 0, 0, 0, 0, 0);

        var text = LocalisedText.Read("ENG3", data);

        Assert.Equal(("ENG", '3'), (text.Language, text.Kind));
        Assert.Equal(2, text.Strings.Count);
        Assert.Equal("Hi", Encoding.ASCII.GetString(text.Strings[0]));
        Assert.Equal(3, text.Strings[1].Length);
        Assert.Equal([0, 0, 0], text.Tail);
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void WriteReproducesTheBytes(byte[] data) =>
        Assert.Equal(data, LocalisedText.Read("GERE", data).Write());

    public static TheoryData<byte[]> RoundTripCases() => new()
    {
        Bytes("One", 0, "Two", 0, 0, 0, 0),   // end marker and padding
        Bytes("One", 0, "Two", 0),            // no end marker, every string terminated
        Bytes("One", 0, "Two"),               // last string unterminated
        Bytes(0),                              // an empty file
        Bytes(),                               // no bytes at all
    };

    [Fact]
    public void DisplayEscapesControlCodesAndGlyphBytes() =>
        Assert.Equal("A\\nB\\t|1<85>", LocalisedText.Display(Bytes("A", 0x0A, "B", 0x09, "|1", 0x85)));

    [Theory]
    [InlineData("ENG1", true)]
    [InlineData("jape", true)]
    [InlineData("FREF", true)]
    [InlineData("AMEG", true)]
    [InlineData("ENG", false)]
    [InlineData("ENGX", false)]
    [InlineData("XA00", false)]
    public void RecognisesTheName(string name, bool expected) =>
        Assert.Equal(expected, LocalisedText.IsTextFile(name, []));

    [Fact]
    public void PackedPicturesWithATextNameAreNotText()
    {
        // D?_LOAD.MCD holds LZNP pictures named <LANG>n.
        var header = Bytes("LZNP", 0, 0, 0x4B, 0);

        Assert.False(LocalisedText.IsTextFile("ENG1", header));
    }

    [Fact]
    public void RejectsAWrongName() =>
        Assert.Throws<InvalidDataException>(() => LocalisedText.Read("VCFG", Bytes("x", 0)));
}
