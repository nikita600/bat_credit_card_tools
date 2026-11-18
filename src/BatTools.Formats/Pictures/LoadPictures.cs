using System.Buffers.Binary;
using BatTools.Formats.Compression;
using BatTools.Formats.Textures;

namespace BatTools.Formats.Pictures;

/// <summary>A decoded direct-colour picture: <c>0xAARRGGBB</c>, row-major.</summary>
public sealed record DecodedPicture(int Width, int Height, uint[] Pixels, string Description);

/// <summary>
/// Full-screen pictures stored as LZNP blobs (see <c>docs/file_formats/lznp.md</c> in the research repo): loading screens
/// and language banners are raw 15-bit pixels (unpacked size tells which), <c>WARN</c> / <c>SOON</c> are 16 bit TIMs.
/// </summary>
public static class LoadPictures
{
    public const int ScreenSize = 640 * 240 * 2;
    public const int BannerSize = 640 * 100 * 2;
    public const int WarnSize = 327_700;
    public const int SoonSize = 153_620;

    private const int TimMagic = 0x10;
    private const int TimFlags16Bit = 2;
    private const int TimHeaderSize = 8;
    private const int TimBlockHeaderSize = 12;

    /// <summary>True for an LZNP header whose unpacked size is one of the known picture sizes (the first 8 bytes are enough).</summary>
    public static bool IsPackedPicture(ReadOnlySpan<byte> header)
    {
        if (!LznpDecoder.HasHeader(header))
            return false;
        return BinaryPrimitives.ReadInt32BigEndian(header[4..]) is ScreenSize or BannerSize or WarnSize or SoonSize;
    }

    /// <summary>Unpacks and decodes a picture blob. Throws <see cref="InvalidDataException"/> when it is not a known picture.</summary>
    public static DecodedPicture Read(ReadOnlySpan<byte> packed)
    {
        if (!LznpDecoder.HasHeader(packed))
            throw new InvalidDataException("Picture: no 'LZNP' header at offset 0x0.");
        return Decode(LznpDecoder.Unpack(packed));
    }

    /// <summary>Decodes unpacked bytes by their size.</summary>
    public static DecodedPicture Decode(ReadOnlySpan<byte> unpacked) => unpacked.Length switch
    {
        ScreenSize => DecodeRaw(unpacked, 640, 240, "loading screen, raw 15-bit 640x240"),
        BannerSize => DecodeRaw(unpacked, 640, 100, "language banner, raw 15-bit 640x100"),
        WarnSize or SoonSize => DecodeTim(unpacked),
        _ => throw new InvalidDataException($"Picture: unpacked size 0x{unpacked.Length:X} is not a known picture size."),
    };

    private static DecodedPicture DecodeRaw(ReadOnlySpan<byte> data, int width, int height, string description)
    {
        var pixels = new uint[width * height];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = TextureDecoder.ToOpaqueArgb(BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]));
        return new DecodedPicture(width, height, pixels, description);
    }

    /// <summary>A 16 bit direct-colour TIM without a CLUT: magic, flags, then the pixel block {u32 bytes, u16 x, y, w, h}.</summary>
    private static DecodedPicture DecodeTim(ReadOnlySpan<byte> data)
    {
        var magic = BinaryPrimitives.ReadInt32LittleEndian(data);
        var flags = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        if (magic != TimMagic || flags != TimFlags16Bit)
            throw new InvalidDataException($"TIM: expected magic 0x10 and flags 2 at offset 0x0, found 0x{magic:X} and 0x{flags:X}.");

        var block = data[TimHeaderSize..];
        var blockBytes = BinaryPrimitives.ReadInt32LittleEndian(block);
        var x = BinaryPrimitives.ReadUInt16LittleEndian(block[4..]);
        var y = BinaryPrimitives.ReadUInt16LittleEndian(block[6..]);
        var width = BinaryPrimitives.ReadUInt16LittleEndian(block[8..]);
        var height = BinaryPrimitives.ReadUInt16LittleEndian(block[10..]);
        var pixelBytes = width * height * 2;
        if (width == 0 || height == 0 || blockBytes != TimBlockHeaderSize + pixelBytes ||
            TimHeaderSize + blockBytes > data.Length)
            throw new InvalidDataException(
                $"TIM: pixel block 0x{blockBytes:X} bytes for {width}x{height} at offset 0x{TimHeaderSize:X} does not fit the data (0x{data.Length:X} bytes).");

        return DecodeRaw(data[(TimHeaderSize + TimBlockHeaderSize)..], width, height,
            $"TIM, 16 bit {width}x{height} at VRAM ({x}, {y})");
    }
}
