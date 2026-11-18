using BatTools.App.Services;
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
/// wireframe, turned with the sliders, textured when the sprite table of the mesh's texture set was found. Skeleton and
/// animation are not shown yet.
/// </summary>
public sealed partial class ModelViewerViewModel : ViewerViewModel
{
    public const int ImageWidth = 640;
    public const int ImageHeight = 480;

    private readonly ModelTextureSet? _textures;
    private readonly Dictionary<char, ModelTextures> _renderTextures = [];

    public ModelViewerViewModel(TreeNodeViewModel node, ModelForm form, int formSize, ModelTextureSet? textures = null)
    {
        _textures = textures;
        HasTextures = textures?.HasAny == true;
        _textured = HasTextures;
        TextureNotes = textures is null
            ? ""
            : string.Join('\n', textures.Sets.Values.Select(s => s.Note).Append(textures.ExeNote ?? "").Where(n => n.Length > 0));
        Title = node.Path;
        Summary = $"FORM MODL · {form.Meshes.Count} meshes · {form.Skeletons} skeletons (S) · {form.Skins} skins (W) · " +
                  $"{form.Animations} animations (N) · {formSize} bytes";
        Models = form.Meshes.Select(m => new ModelItem(m)).ToList();
        SelectedModel = Models.FirstOrDefault();
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<ModelItem> Models { get; }

    /// <summary>True when at least one texture set was found for the models of this form.</summary>
    public bool HasTextures { get; }

    /// <summary>One line per texture set: which sub file it came from, or why there is none.</summary>
    public string TextureNotes { get; }
    public bool HasTextureNotes => TextureNotes.Length > 0;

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
    private bool _textured;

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
    partial void OnTexturedChanged(bool value) => Render();

    private void Render()
    {
        if (SelectedModel?.Mesh is not { } mesh)
        {
            Image = null;
            Details = "";
            return;
        }
        var settings = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor, Solid, Edges || !Solid, CullBackfaces, ShowUndrawn, Textured);
        Image = new PixelImage(ImageWidth, ImageHeight, ModelRasterizer.Render(mesh, settings, ImageWidth, ImageHeight, TexturesOf(mesh)));
        Details = Describe(mesh);
    }

    private ModelTextures? TexturesOf(ModelMesh mesh)
    {
        var set = char.ToLowerInvariant(mesh.TextureSet);
        if (_textures is null || !_textures.Sets.TryGetValue(set, out var source) || source.Sprites.Count == 0)
            return null;
        if (!_renderTextures.TryGetValue(set, out var textures))
            _renderTextures[set] = textures = new ModelTextures(source.Sprites, _textures.UvFlags);
        return textures;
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
