using System.Buffers.Binary;
using BatTools.Formats.Compression;
using BatTools.Formats.Containers;
using BatTools.Formats.Textures;

namespace BatTools.Formats.Pictures;

/// <summary>One photo of a <c>GFXC</c> form: chunk name (<c>G000</c>), decoded 80 x 60 picture.</summary>
public sealed record CluePhoto(string ChunkId, DecodedPicture Picture);

/// <summary>
/// Pictures of the Batcomputer (see <c>docs/file_formats/batcomputer_pictures.md</c> in the research repo):
/// <c>FORM ZOOM</c> = map of a clue location, 300 tiles of 32 x 32 pixels, 20 tiles per row, 15 rows (640 x 480);
/// <c>FORM GFXC</c> = clue photographs, 80 x 60 pixels with a 256 colour palette. Every chunk is a headerless LZNP stream.
/// </summary>
public static class BatcomputerPictures
{
    public const int TileSize = 32;
    public const int TilesPerRow = 20;
    public const int TileRows = 15;
    public const int TileCount = TilesPerRow * TileRows;
    public const int TileBytes = TileSize * TileSize * 2;
    public const int MapWidth = TilesPerRow * TileSize;
    public const int MapHeight = TileRows * TileSize;

    public const int PhotoWidth = 80;
    public const int PhotoHeight = 60;
    public const int PhotoPaletteOffset = 4;
    public const int PhotoPixelOffset = 0x204;
    public const int PhotoBytes = PhotoPixelOffset + PhotoWidth * PhotoHeight;

    public static bool IsZoomForm(ReadOnlySpan<byte> header) => HasSubType(header, "ZOOM"u8);

    public static bool IsPhotoForm(ReadOnlySpan<byte> header) => HasSubType(header, "GFXC"u8);

    private static bool HasSubType(ReadOnlySpan<byte> data, ReadOnlySpan<byte> subType) =>
        data.Length >= IffForm.HeaderSize && IffForm.IsForm(data) && data.Slice(8, 4).SequenceEqual(subType);

    /// <summary>
    /// Builds the 640 x 480 map from the tile chunks <c>0000..0299</c>. A tile that is missing stays black.
    /// Throws <see cref="InvalidDataException"/> for another subtype, a bad chunk name or a tile that is not 2048 bytes.
    /// </summary>
    public static DecodedPicture ReadMap(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != "ZOOM")
            throw new InvalidDataException($"ZOOM: form subtype at offset 0x8 is '{form.SubType}', expected 'ZOOM'.");

        var pixels = new uint[MapWidth * MapHeight];
        Array.Fill(pixels, 0xFF000000u);
        var tiles = 0;
        foreach (var chunk in form.Chunks)
        {
            if (!int.TryParse(chunk.Id, System.Globalization.NumberStyles.None, null, out var index) || index >= TileCount)
                throw new InvalidDataException($"ZOOM: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X} is not a tile number below {TileCount}.");
            var tile = LznpDecoder.Unpack(data.Slice(chunk.DataOffset, chunk.Size));
            if (tile.Length != TileBytes)
                throw new InvalidDataException($"ZOOM: tile '{chunk.Id}' unpacks to 0x{tile.Length:X} bytes, expected 0x{TileBytes:X}.");
            var left = index % TilesPerRow * TileSize;
            var top = index / TilesPerRow * TileSize;
            for (var y = 0; y < TileSize; y++)
                for (var x = 0; x < TileSize; x++)
                    pixels[(top + y) * MapWidth + left + x] =
                        TextureDecoder.ToOpaqueArgb(BinaryPrimitives.ReadUInt16LittleEndian(tile.AsSpan((y * TileSize + x) * 2)));
            tiles++;
        }
        return new DecodedPicture(MapWidth, MapHeight, pixels, $"map of a clue location, {tiles} of {TileCount} tiles of 32x32");
    }

    /// <summary>Decodes the photos <c>G000..</c> of a <c>GFXC</c> form, in file order.</summary>
    public static IReadOnlyList<CluePhoto> ReadPhotos(ReadOnlySpan<byte> data)
    {
        var form = IffForm.Read(data);
        if (form.SubType != "GFXC")
            throw new InvalidDataException($"GFXC: form subtype at offset 0x8 is '{form.SubType}', expected 'GFXC'.");

        var photos = new List<CluePhoto>();
        foreach (var chunk in form.Chunks)
        {
            if (chunk.Id[0] != 'G' || !int.TryParse(chunk.Id.AsSpan(1), System.Globalization.NumberStyles.None, null, out _))
                throw new InvalidDataException($"GFXC: chunk '{chunk.Id}' at offset 0x{chunk.Offset:X} is not named 'G' and a number.");
            var raw = LznpDecoder.Unpack(data.Slice(chunk.DataOffset, chunk.Size));
            photos.Add(new CluePhoto(chunk.Id, DecodePhoto(raw, chunk.Id)));
        }
        return photos;
    }

    /// <summary>One unpacked photo: u32 palette count, 256 x BGR555, then 80 x 60 palette indices.</summary>
    public static DecodedPicture DecodePhoto(ReadOnlySpan<byte> raw, string chunkId = "G???")
    {
        if (raw.Length != PhotoBytes)
            throw new InvalidDataException($"GFXC: photo '{chunkId}' unpacks to 0x{raw.Length:X} bytes, expected 0x{PhotoBytes:X}.");
        var palette = new uint[256];
        for (var i = 0; i < palette.Length; i++)
            palette[i] = TextureDecoder.ToOpaqueArgb(BinaryPrimitives.ReadUInt16LittleEndian(raw[(PhotoPaletteOffset + i * 2)..]));
        var pixels = new uint[PhotoWidth * PhotoHeight];
        for (var i = 0; i < pixels.Length; i++)
            pixels[i] = palette[raw[PhotoPixelOffset + i]];
        return new DecodedPicture(PhotoWidth, PhotoHeight, pixels, "clue photo, 8-bit with a 256 colour palette");
    }
}
