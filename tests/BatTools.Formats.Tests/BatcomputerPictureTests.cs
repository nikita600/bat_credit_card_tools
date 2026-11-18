using System.Buffers.Binary;
using System.Text;
using BatTools.Formats.Pictures;
using Xunit;

namespace BatTools.Formats.Tests;

public class BatcomputerPictureTests
{
    /// <summary>
    /// A headerless LZNP stream of literals only (control byte 0 = eight literals) for data whose length is a multiple of 8,
    /// ended by the marker: control byte 1 (first flag = reference), then {0, 0} = distance 0.
    /// </summary>
    private static byte[] Pack(byte[] data)
    {
        var output = new List<byte>();
        for (var i = 0; i < data.Length; i += 8)
        {
            output.Add(0x00);
            output.AddRange(data.AsSpan(i, 8).ToArray());
        }
        output.AddRange(new byte[] { 0x01, 0x00, 0x00 });
        return output.ToArray();
    }

    private static byte[] Form(string subType, params (string Id, byte[] Data)[] chunks)
    {
        var body = new List<byte>(Encoding.ASCII.GetBytes(subType));
        foreach (var (id, data) in chunks)
        {
            body.AddRange(Encoding.ASCII.GetBytes(id));
            var size = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
            body.AddRange(size);
            body.AddRange(data);
            if ((data.Length & 1) != 0)
                body.Add(0);
        }
        var file = new List<byte>(Encoding.ASCII.GetBytes("FORM"));
        var total = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(total, body.Count);
        file.AddRange(total);
        file.AddRange(body);
        return file.ToArray();
    }

    [Fact]
    public void DecodesAPhotoThroughItsPalette()
    {
        var raw = new byte[BatcomputerPictures.PhotoBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4 + 2 * 7), 0x001F); // palette entry 7 = red
        raw[BatcomputerPictures.PhotoPixelOffset + 1] = 7;

        var picture = BatcomputerPictures.DecodePhoto(raw);

        Assert.Equal((80, 60), (picture.Width, picture.Height));
        Assert.Equal(0xFF000000u, picture.Pixels[0]);
        Assert.Equal(0xFFFF0000u, picture.Pixels[1]);
    }

    [Fact]
    public void RejectsAPhotoOfTheWrongSize() =>
        Assert.Throws<InvalidDataException>(() => BatcomputerPictures.DecodePhoto(new byte[100]));

    [Fact]
    public void RecognisesTheSubTypes()
    {
        Assert.True(BatcomputerPictures.IsZoomForm(Form("ZOOM")));
        Assert.False(BatcomputerPictures.IsZoomForm(Form("GFXC")));
        Assert.True(BatcomputerPictures.IsPhotoForm(Form("GFXC")));
        Assert.False(BatcomputerPictures.IsPhotoForm(Form("_GFX")));
    }

    [Fact]
    public void PlacesTilesRowMajor()
    {
        var tile = new byte[BatcomputerPictures.TileBytes];
        BinaryPrimitives.WriteUInt16LittleEndian(tile, 0x7C00); // first pixel blue
        // Tile 21 = column 1, row 1.
        var map = BatcomputerPictures.ReadMap(Form("ZOOM", ("0021", Pack(tile))));

        Assert.Equal((640, 480), (map.Width, map.Height));
        Assert.Equal(0xFF0000FFu, map.Pixels[32 * 640 + 32]);
        Assert.Equal(0xFF000000u, map.Pixels[0]); // missing tile stays black
    }

    [Fact]
    public void RejectsABadTileChunkName() =>
        Assert.Throws<InvalidDataException>(() => BatcomputerPictures.ReadMap(Form("ZOOM", ("0300", new byte[2]))));

    [Fact]
    public void RejectsAnotherSubType() =>
        Assert.Throws<InvalidDataException>(() => BatcomputerPictures.ReadPhotos(Form("ZOOM")));
}
