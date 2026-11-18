using BatTools.Formats.Pictures;
using BatTools.Formats.Textures;

namespace BatTools.App.Services;

/// <summary>
/// A type of asset shown as a root of the Assets tab. <paramref name="Matches"/> decides from the first
/// <see cref="AssetCatalogBuilder.HeaderSize"/> bytes of a disc file or MCD sub file (shorter for tiny files).
/// </summary>
public sealed record AssetKind(string Name, string Description, AssetKind.HeaderTest Matches)
{
    public delegate bool HeaderTest(ReadOnlySpan<byte> header);
}

/// <summary>The asset types the Assets tab groups by, in display order. Add a format here once it has a reader.</summary>
public static class AssetKinds
{
    public static IReadOnlyList<AssetKind> All { get; } =
    [
        new("Textures", "Texture pages: FORM _GFX (B / T / C chunks)", TexturePageSet.IsTextureForm),
        new("Pictures", "LZNP pictures: loading screens, language banners, WARN / SOON", LoadPictures.IsPackedPicture),
    ];
}
