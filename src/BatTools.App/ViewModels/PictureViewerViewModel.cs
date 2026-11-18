using BatTools.Formats.Pictures;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for single pictures: LZNP loading screens, language banners, <c>WARN</c> / <c>SOON</c>, Batcomputer maps.</summary>
public sealed partial class PictureViewerViewModel : ViewerViewModel
{
    public PictureViewerViewModel(TreeNodeViewModel node, DecodedPicture picture, int packedSize, string? summary = null)
    {
        Title = node.Path;
        Summary = summary ?? $"LZNP · {packedSize} bytes packed";
        Info = $"{picture.Description} · {picture.Width}x{picture.Height}";
        Image = new PixelImage(picture.Width, picture.Height, picture.Pixels);
    }

    public string Title { get; }
    public string Summary { get; }
    public string Info { get; }
    public PixelImage Image { get; }
    public static IReadOnlyList<int> Zooms { get; } = [1, 2];

    [ObservableProperty]
    private int _zoom = 1;
}
