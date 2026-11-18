using BatTools.Formats.Pictures;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>One entry of the photo list.</summary>
public sealed record PhotoItem(CluePhoto Photo)
{
    public string Title => Photo.ChunkId;
    public PixelImage Image { get; } = new(Photo.Picture.Width, Photo.Picture.Height, Photo.Picture.Pixels);
}

/// <summary>Viewer for a <c>GFXC</c> form: the clue photographs <c>G000..</c> as a list and the selected one enlarged.</summary>
public sealed partial class PhotoSetViewerViewModel : ViewerViewModel
{
    public PhotoSetViewerViewModel(TreeNodeViewModel node, IReadOnlyList<CluePhoto> photos, int formSize)
    {
        Title = node.Path;
        Summary = $"Clue photographs · {photos.Count} chunks · {formSize} bytes packed · photo n belongs to map n of the ZOOM form";
        Photos = photos.Select(p => new PhotoItem(p)).ToList();
        SelectedPhoto = Photos.FirstOrDefault();
        _image = SelectedPhoto?.Image;
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<PhotoItem> Photos { get; }
    public static IReadOnlyList<int> Zooms { get; } = [2, 4, 6, 8];

    [ObservableProperty]
    private PhotoItem? _selectedPhoto;

    [ObservableProperty]
    private PixelImage? _image;

    [ObservableProperty]
    private int _zoom = 6;

    partial void OnSelectedPhotoChanged(PhotoItem? value) => Image = value?.Image;
}
