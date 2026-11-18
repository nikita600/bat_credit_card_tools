using System.Buffers.Binary;
using BatTools.Formats.Pictures;
using Xunit;

namespace BatTools.Formats.Tests;

public class LoadPictureTests
{
    private static byte[] Raw(int size, ushort first)
    {
        var data = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(data, first);
        return data;
    }

    [Fact]
    public void DecodesALoadingScreenAsOpaqueBgr555()
    {
        var picture = LoadPictures.Decode(Raw(LoadPictures.ScreenSize, 0x001F)); // red

        Assert.Equal((640, 240), (picture.Width, picture.Height));
        Assert.Equal(0xFFFF0000u, picture.Pixels[0]);
        Assert.Equal(0xFF000000u, picture.Pixels[1]); // raw 0 is black, not transparent
    }

    [Fact]
    public void DecodesABanner()
    {
        var picture = LoadPictures.Decode(Raw(LoadPictures.BannerSize, 0x7C00)); // blue

        Assert.Equal((640, 100), (picture.Width, picture.Height));
        Assert.Equal(0xFF0000FFu, picture.Pixels[0]);
    }

    [Fact]
    public void DecodesA16BitTim()
    {
        const int width = 320, height = 240;
        var data = new byte[LoadPictures.SoonSize];
        BinaryPrimitives.WriteInt32LittleEndian(data, 0x10);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 12 + width * height * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), width);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), 0x03E0); // green

        var picture = LoadPictures.Decode(data);

        Assert.Equal((width, height), (picture.Width, picture.Height));
        Assert.Equal(0xFF00FF00u, picture.Pixels[0]);
    }

    [Fact]
    public void RejectsAnUnknownSize()
    {
        Assert.Throws<InvalidDataException>(() => LoadPictures.Decode(new byte[100]));
    }

    [Fact]
    public void RecognisesPackedPicturesByTheHeaderSize()
    {
        byte[] header = [(byte)'L', (byte)'Z', (byte)'N', (byte)'P', 0, 0x04, 0xB0, 0x00]; // 0x04B000 = 307200
        byte[] cmap = [(byte)'L', (byte)'Z', (byte)'N', (byte)'P', 0, 1, 0, 0];

        Assert.True(LoadPictures.IsPackedPicture(header));
        Assert.False(LoadPictures.IsPackedPicture(cmap));
    }
}
