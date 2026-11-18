using BatTools.Formats.Models;
using BatTools.Rendering;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>One entry of the model list.</summary>
public sealed record ModelItem(ModelMesh Mesh)
{
    public string Title => $"{Mesh.Id}  {Mesh.Vertices.Count,4} v {Mesh.Primitives.Count,4} p";
}

/// <summary>
/// Viewer for <c>FORM MODL</c>: the meshes (<c>M</c> / <c>O</c> chunks) drawn by the software rasteriser, flat shaded and / or as
/// wireframe, turned with the sliders. Textures, skeleton and animation are not shown yet.
/// </summary>
public sealed partial class ModelViewerViewModel : ViewerViewModel
{
    public const int ImageWidth = 640;
    public const int ImageHeight = 480;

    public ModelViewerViewModel(TreeNodeViewModel node, ModelForm form, int formSize)
    {
        Title = node.Path;
        Summary = $"FORM MODL · {form.Meshes.Count} meshes · {form.Skeletons} skeletons (S) · {form.Skins} skins (W) · " +
                  $"{form.Animations} animations (N) · {formSize} bytes";
        Models = form.Meshes.Select(m => new ModelItem(m)).ToList();
        SelectedModel = Models.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<ModelItem> Models { get; }

    [ObservableProperty]
    private ModelItem? _selectedModel;

    [ObservableProperty]
    private double _yaw = 30;

    [ObservableProperty]
    private double _pitch = 15;

    [ObservableProperty]
    private double _zoomFactor = 1;

    [ObservableProperty]
    private bool _solid = true;

    [ObservableProperty]
    private bool _edges;

    [ObservableProperty]
    private bool _cullBackfaces;

    [ObservableProperty]
    private bool _showUndrawn;

    [ObservableProperty]
    private PixelImage? _image;

    [ObservableProperty]
    private string _details = "";

    partial void OnSelectedModelChanged(ModelItem? value) => Render();
    partial void OnYawChanged(double value) => Render();
    partial void OnPitchChanged(double value) => Render();
    partial void OnZoomFactorChanged(double value) => Render();
    partial void OnSolidChanged(bool value) => Render();
    partial void OnEdgesChanged(bool value) => Render();
    partial void OnCullBackfacesChanged(bool value) => Render();
    partial void OnShowUndrawnChanged(bool value) => Render();

    private void Render()
    {
        if (SelectedModel?.Mesh is not { } mesh)
        {
            Image = null;
            Details = "";
            return;
        }
        var settings = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor, Solid, Edges || !Solid, CullBackfaces, ShowUndrawn);
        Image = new PixelImage(ImageWidth, ImageHeight, ModelRasterizer.Render(mesh, settings, ImageWidth, ImageHeight));
        Details = Describe(mesh);
    }

    private static string Describe(ModelMesh m)
    {
        var bounds = string.Join(", ", m.Bounds);
        var text = $"{m.Id}{(m.IsBig ? " (big: bounds scaled by 14 on load)" : "")} · {m.ChunkSize} bytes\n" +
                   $"texture set '{m.TextureSet}' · flag nibble 0x{m.FlagNibble:X}\n" +
                   $"{m.Vertices.Count} vertices · {m.Primitives.Count} primitives " +
                   $"({m.Count(PrimitiveShape.Quad)} quads, {m.Count(PrimitiveShape.Triangle)} triangles, {m.Count(PrimitiveShape.None)} not drawn)\n" +
                   $"bounds {bounds}\n";
        if (m.AttachmentPoints.Count > 0)
            text += $"attachment vertices {string.Join(" ", m.AttachmentPoints)}\n";
        return text;
    }
}
