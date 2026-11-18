using System.Collections.ObjectModel;
using System.Text;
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

/// <summary>One animation that fits the skeleton of the selected mesh (same number of tracks).</summary>
public sealed record AnimationItem(ModelAnimation Animation)
{
    public string Title => $"{Animation.Id}  {Animation.Frames,3} frames {Animation.Keys,3} keys";
}

/// <summary>
/// Viewer for <c>FORM MODL</c>: the meshes (<c>M</c> / <c>O</c> chunks) drawn by the software rasteriser, flat shaded and / or as
/// wireframe, turned with the sliders, textured when the sprite table of the mesh's texture set was found. A mesh with a skeleton
/// (<c>S</c>) and skin (<c>W</c>) of the same number can be posed with any animation (<c>N</c>) that fits it, one key at a time;
/// the bones are drawn over it and the skin weights can be shown as colours.
/// </summary>
public sealed partial class ModelViewerViewModel : ViewerViewModel
{
    public const int ImageWidth = 640;
    public const int ImageHeight = 480;

    private readonly ModelForm _form;
    private readonly ModelTextureSet? _textures;
    private readonly SineTable _sine;
    private readonly Dictionary<char, ModelTextures> _renderTextures = [];
    private readonly Dictionary<ModelMesh, uint[]> _weightColours = [];
    private ModelSkeleton? _skeleton;
    private ModelSkin? _skin;
    private bool _updating;

    public ModelViewerViewModel(TreeNodeViewModel node, ModelForm form, int formSize, ModelTextureSet? textures = null)
    {
        _form = form;
        _textures = textures;
        _sine = textures?.Sine ?? SineTable.Computed;
        HasTextures = textures?.HasAny == true;
        _textured = HasTextures;
        TextureNotes = textures is null
            ? ""
            : string.Join('\n', textures.Sets.Values.Select(s => s.Note).Append(textures.ExeNote ?? "").Where(n => n.Length > 0));
        Title = node.Path;
        Summary = $"FORM MODL · {form.Meshes.Count} meshes · {form.Skeletons.Count} skeletons (S) · {form.Skins.Count} skins (W) · " +
                  $"{form.Animations.Count} animations (N) · {formSize} bytes";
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

    /// <summary>Animations that fit the skeleton of the selected mesh.</summary>
    public ObservableCollection<AnimationItem> Animations { get; } = [];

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

    /// <summary>The selected mesh has a skeleton and a skin.</summary>
    [ObservableProperty]
    private bool _hasSkeleton;

    /// <summary>Apply the selected animation key (off = the mesh as stored, the T pose).</summary>
    [ObservableProperty]
    private bool _showPose = true;

    [ObservableProperty]
    private bool _showSkeleton = true;

    /// <summary>Colour the vertices by the bone that moves them; blended vertices mix the two bones' colours by the weight.</summary>
    [ObservableProperty]
    private bool _showWeights;

    [ObservableProperty]
    private AnimationItem? _selectedAnimation;

    [ObservableProperty]
    private double _keyIndex;

    [ObservableProperty]
    private double _keyMaximum;

    [ObservableProperty]
    private string _keyText = "";

    [ObservableProperty]
    private string _boneInfo = "";

    [ObservableProperty]
    private PixelImage? _image;

    [ObservableProperty]
    private string _details = "";

    partial void OnSelectedModelChanged(ModelItem? value)
    {
        _skeleton = value is null ? null : _form.SkeletonOf(value.Mesh);
        _skin = value is null ? null : _form.SkinOf(value.Mesh);
        HasSkeleton = _skeleton is not null && _skin is not null;

        _updating = true;
        Animations.Clear();
        if (HasSkeleton)
            foreach (var animation in _form.Animations.Where(a => a.Tracks.Count == _skeleton!.TrackCount))
                Animations.Add(new AnimationItem(animation));
        SelectedAnimation = Animations.FirstOrDefault();
        KeyIndex = 0;
        KeyMaximum = Math.Max(0, (SelectedAnimation?.Animation.Keys ?? 1) - 1);
        BoneInfo = HasSkeleton ? DescribeBones(_skeleton!, _skin!, value!.Mesh) : "";
        _updating = false;
        Render();
    }

    partial void OnSelectedAnimationChanged(AnimationItem? value)
    {
        if (_updating)
            return;
        _updating = true;
        KeyMaximum = Math.Max(0, (value?.Animation.Keys ?? 1) - 1);
        KeyIndex = Math.Min(KeyIndex, KeyMaximum);
        _updating = false;
        Render();
    }

    partial void OnKeyIndexChanged(double value) => RenderUnlessUpdating();
    partial void OnYawChanged(double value) => Render();
    partial void OnPitchChanged(double value) => Render();
    partial void OnZoomFactorChanged(double value) => Render();
    partial void OnSolidChanged(bool value) => Render();
    partial void OnEdgesChanged(bool value) => Render();
    partial void OnCullBackfacesChanged(bool value) => Render();
    partial void OnShowUndrawnChanged(bool value) => Render();
    partial void OnTexturedChanged(bool value) => Render();
    partial void OnShowPoseChanged(bool value) => Render();
    partial void OnShowSkeletonChanged(bool value) => Render();
    partial void OnShowWeightsChanged(bool value) => Render();

    private void RenderUnlessUpdating()
    {
        if (!_updating)
            Render();
    }

    private void Render()
    {
        if (_updating)
            return;
        if (SelectedModel?.Mesh is not { } mesh)
        {
            Image = null;
            Details = "";
            return;
        }

        var overlay = BuildOverlay(mesh, out var poseNote);
        var settings = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor, Solid, Edges || !Solid, CullBackfaces, ShowUndrawn, Textured);
        Image = new PixelImage(ImageWidth, ImageHeight, ModelRasterizer.Render(mesh, settings, ImageWidth, ImageHeight, TexturesOf(mesh), overlay));
        Details = Describe(mesh) + poseNote;
    }

    /// <summary>Posed vertices, skin colours and bone lines for the current settings; null when none of them is wanted or possible.</summary>
    private ModelOverlay? BuildOverlay(ModelMesh mesh, out string note)
    {
        note = "";
        if (!HasSkeleton || _skeleton is null || _skin is null)
            return null;

        var key = (int)Math.Round(KeyIndex);
        SkeletonPose? pose = null;
        var animation = SelectedAnimation?.Animation;
        if (animation is not null && animation.Keys > 0)
        {
            KeyText = $"key {key + 1} of {animation.Keys} · frame {animation.FrameOf(key)} of {animation.Frames}";
            if (ShowPose || ShowSkeleton)
            {
                try
                {
                    pose = SkeletonPose.Compute(_skeleton, animation, Math.Clamp(key, 0, animation.Keys - 1), _sine);
                }
                catch (InvalidDataException exception)
                {
                    note = $"pose: {exception.Message}\n";
                }
            }
        }
        else
        {
            KeyText = "no animation fits this skeleton";
        }

        IReadOnlyList<ModelVertex>? vertices = null;
        if (ShowPose && pose is not null)
            vertices = pose.Apply(mesh.Vertices, _skin);

        IReadOnlyList<SkeletonLine>? lines = null;
        if (ShowSkeleton)
            lines = BoneLines(ShowPose && pose is not null ? pose.Joints : RestJoints(_skeleton));

        var colours = ShowWeights ? WeightColours(mesh) : null;
        return vertices is null && colours is null && lines is null ? null : new ModelOverlay(vertices, colours, lines);
    }

    private List<SkeletonLine> BoneLines(IReadOnlyList<(int X, int Y, int Z)> joints)
    {
        const uint orange = 0xFFFFA020;
        return _skeleton!.Bones.Skip(1).Select(b => new SkeletonLine(joints[b.Parent], joints[b.Index], orange)).ToList();
    }

    /// <summary>Joints of the stored (T) pose: the <c>Local</c> matrices hold the bind positions; the root sits at the mean of its children.</summary>
    private static (int X, int Y, int Z)[] RestJoints(ModelSkeleton skeleton)
    {
        var joints = new (int X, int Y, int Z)[skeleton.Bones.Count];
        for (var i = 1; i < joints.Length; i++)
            joints[i] = skeleton.Bones[i].Local.Origin;
        var children = skeleton.Bones.Where(b => b.Parent == 0).ToList();
        if (children.Count > 0)
            joints[0] = ((int)children.Average(b => joints[b.Index].X), (int)children.Average(b => joints[b.Index].Y), (int)children.Average(b => joints[b.Index].Z));
        return joints;
    }

    /// <summary>One colour per vertex: the colour of its bone's skin record, blended vertices mixed with the blending bone's colour by the weight.</summary>
    private uint[] WeightColours(ModelMesh mesh)
    {
        if (_weightColours.TryGetValue(mesh, out var cached))
            return cached;
        var skin = _skin!;
        var owner = skin.OwnerOfVertices(mesh.Vertices.Count);
        var colours = new uint[mesh.Vertices.Count];
        for (var v = 0; v < colours.Length; v++)
            colours[v] = owner[v] >= 0 ? BoneColour(owner[v]) : 0xFF808080;
        for (var b = 0; b < skin.Bones.Count; b++)
        foreach (var blend in skin.Bones[b].Blended)
        {
            if (blend.Vertex >= colours.Length)
                continue;
            colours[blend.Vertex] = Mix(colours[blend.Vertex], BoneColour(b), blend.Share);
        }
        return _weightColours[mesh] = colours;
    }

    private static uint BoneColour(int record)
    {
        // Golden angle steps keep neighbouring records apart in hue.
        var hue = record * 137.508 % 360;
        double c = 0.7, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = 0.28;
        var (r, g, b) = hue switch
        {
            < 60 => (c, x, 0.0),
            < 120 => (x, c, 0.0),
            < 180 => (0.0, c, x),
            < 240 => (0.0, x, c),
            < 300 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return 0xFF000000u | (uint)((r + m) * 255) << 16 | (uint)((g + m) * 255) << 8 | (uint)((b + m) * 255);
    }

    private static uint Mix(uint from, uint to, double share)
    {
        uint Channel(int shift) => (uint)Math.Round(((from >> shift) & 0xFF) * (1 - share) + ((to >> shift) & 0xFF) * share);
        return 0xFF000000u | Channel(16) << 16 | Channel(8) << 8 | Channel(0);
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

    private static string DescribeBones(ModelSkeleton skeleton, ModelSkin skin, ModelMesh mesh)
    {
        var text = new StringBuilder();
        var blended = skin.Bones.Sum(b => b.Blended.Count);
        text.AppendLine($"{skeleton.Id}: {skeleton.Bones.Count} bones, {skeleton.TrackCount} tracks · {skin.Id}: {skin.Bones.Count} records, {blended} blended vertices of {mesh.Vertices.Count}");
        text.AppendLine("bone name          parent commands  vertices blends");
        foreach (var bone in skeleton.Bones)
        {
            var record = bone.Index >= 1 && bone.Index - 1 < skin.Bones.Count ? skin.Bones[bone.Index - 1] : null;
            text.AppendLine(
                $"{bone.Index,4} {bone.Name ?? (bone.Index == 0 ? "(root)" : ""),-12} {(bone.Parent < 0 ? "-" : bone.Parent.ToString()),6} " +
                $"{string.Join(",", bone.Commands),-9} {(record is null ? "" : record.Count.ToString()),8} {(record is null ? "" : record.Blended.Count.ToString()),6}");
        }
        return text.ToString();
    }
}
