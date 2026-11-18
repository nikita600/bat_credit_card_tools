using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using BatTools.App.Services;
using BatTools.Formats.Models;
using BatTools.Rendering;
using BatTools.Rendering.Gltf;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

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
/// (<c>S</c>) and skin (<c>W</c>) of the same number can be posed and played with any animation (<c>N</c>) that fits it: frames are
/// blended between the keys as the game does, the bones are drawn over the model and the skin weights can be shown as colours.
/// </summary>
public sealed partial class ModelViewerViewModel : ViewerViewModel, IDisposable
{
    /// <summary>The animation <c>speed</c> field is in 8.8 frames per second (7680 = 30 frames per second): the game adds <c>speed / 20</c> per 1/20 s tick.</summary>
    private const double SpeedUnit = 256.0;

    private CancellationTokenSource? _playback;
    private double _time;
    private bool _advancing;

    public const int ImageWidth = 640;
    public const int ImageHeight = 480;

    private readonly ModelForm _form;
    private readonly ModelTextureSet? _textures;
    private readonly SineTable _sine;
    private readonly Dictionary<char, ModelTextures> _renderTextures = [];
    private readonly Dictionary<ModelMesh, uint[]> _weightColours = [];
    private readonly Dictionary<(ModelMesh, ModelAnimation, bool), ModelVertex[]> _fits = [];
    private readonly FrameRenderer _frames;
    private ModelSkeleton? _skeleton;
    private ModelSkin? _skin;
    private bool _updating;

    public ModelViewerViewModel(TreeNodeViewModel node, ModelForm form, int formSize, ViewOptions options, ModelTextureSet? textures = null)
    {
        _frames = new FrameRenderer(ImageWidth, ImageHeight, image => Image = image);
        Options = options;
        Options.PropertyChanged += OnOptionsChanged;
        _form = form;
        _textures = textures;
        _sine = textures?.Sine ?? SineTable.Computed;
        HasTextures = textures?.HasAny == true;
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

    /// <summary>Model shift on the image in pixels, set by dragging with the middle mouse button.</summary>
    [ObservableProperty]
    private double _panX;

    [ObservableProperty]
    private double _panY;

    /// <summary>The shared display settings (View menu).</summary>
    public ViewOptions Options { get; }

    private bool Solid => Options.Solid;
    private bool Edges => Options.Edges;
    private bool CullBackfaces => Options.CullBackfaces;
    private bool ShowUndrawn => Options.ShowUndrawn;
    private bool UseOpenGl => Options.UseOpenGl;
    private bool FlyMode => Options.FlyMode;

    /// <summary>Sprites are used when the option is on and this file has some.</summary>
    private bool Textured => Options.Textured && HasTextures;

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

    /// <summary>Current animation frame (the slider); during playback it follows <c>_time</c>.</summary>
    [ObservableProperty]
    private double _frame;

    [ObservableProperty]
    private double _frameMaximum;

    /// <summary>Frame, the keys around it, the blend weight and the events the last key passed.</summary>
    [ObservableProperty]
    private string _frameText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayText))]
    private bool _isPlaying;

    [ObservableProperty]
    private bool _loop = true;

    [ObservableProperty]
    private double _speedFactor = 1;

    /// <summary>Asks the user where to save (suggested file name, returns the path or null); set by the window that shows the viewer.</summary>
    public Func<string, Task<string?>>? PickSavePath { get; set; }

    [ObservableProperty]
    private string _exportStatus = "";

    /// <summary>
    /// Saves the selected mesh as a binary glTF: sprites in one atlas, and for a skinned mesh the joints, weights and every animation that
    /// fits (all frames, blended as the game does; the root motion setting applies).
    /// </summary>
    [RelayCommand]
    private async Task ExportGltfAsync()
    {
        if (SelectedModel?.Mesh is not { } mesh || PickSavePath is null)
            return;
        var path = await PickSavePath($"{mesh.Id}.glb");
        if (path is null)
            return;
        ExportStatus = "Exporting…";
        var skeleton = _skeleton;
        var skin = _skin;
        var textures = TexturesOf(mesh);
        var animations = Animations.Select(a => a.Animation).ToList();
        var rootMotion = RootMotion;
        var sine = _sine;
        try
        {
            var bytes = await Task.Run(() =>
            {
                var exports = new List<ExportAnimation>();
                if (skeleton is not null && skin is not null)
                    foreach (var animation in animations)
                        exports.Add(new ExportAnimation(animation.Id, animation.Speed / SpeedUnit,
                            Enumerable.Range(0, animation.Frames)
                                .Select(f => (IReadOnlyList<FixedMatrix>)SkeletonPose.AtFrame(skeleton, animation, f, sine, true, rootMotion).Skin).ToList()));
                return GlbExporter.Export(mesh, textures, skeleton, skin, exports, mesh.Id);
            });
            await File.WriteAllBytesAsync(path, bytes);
            ExportStatus = $"Saved {Path.GetFileName(path)}: {bytes.Length / 1024} KB" +
                           (skeleton is not null ? $", {animations.Count} animations (approximate: node transforms cannot hold the game's small shear)" : "");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ExportStatus = $"Export failed: {exception.Message}";
        }
    }

    public static IReadOnlyList<double> SpeedFactors { get; } = [0.25, 0.5, 1, 2];

    /// <summary>Blend the poses of the two keys around the frame (off: the pose of the earlier key).</summary>
    [ObservableProperty]
    private bool _blendKeys = true;

    /// <summary>Keep the root's X / Z translation (off: the model stays in place while it walks).</summary>
    [ObservableProperty]
    private bool _rootMotion;

    public string PlayText => IsPlaying ? "Pause" : "Play";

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
        StopPlayback();
        SelectedAnimation = Animations.FirstOrDefault();
        SetFrame(0, SelectedAnimation?.Animation);
        BoneInfo = HasSkeleton ? DescribeBones(_skeleton!, _skin!, value!.Mesh) : "";
        _updating = false;
        _flyFramed = false; // another model: the fly camera goes in front of it when its scene is built
        Render();
    }

    partial void OnSelectedAnimationChanged(AnimationItem? value)
    {
        if (_updating)
            return;
        StopPlayback();
        _updating = true;
        SetFrame(Math.Min(Frame, FrameLast(value?.Animation)), value?.Animation);
        _updating = false;
        Render();
    }

    /// <summary>Last frame that can be shown: the game stops an animation when its time reaches <c>frames</c>.</summary>
    private static int FrameLast(ModelAnimation? animation) => Math.Max(0, (animation?.Frames ?? 1) - 1);

    private void SetFrame(double frame, ModelAnimation? animation)
    {
        FrameMaximum = FrameLast(animation);
        _advancing = true;
        _time = frame;
        Frame = frame;
        _advancing = false;
    }

    partial void OnFrameChanged(double value)
    {
        if (!_advancing)
            _time = value; // the user moved the slider
        RenderUnlessUpdating();
    }

    partial void OnBlendKeysChanged(bool value) => Render();
    partial void OnRootMotionChanged(bool value) => Render();

    [RelayCommand]
    private void TogglePlay()
    {
        if (IsPlaying)
            StopPlayback();
        else
            StartPlayback();
    }

    private async void StartPlayback()
    {
        var animation = SelectedAnimation?.Animation;
        if (animation is null || animation.Frames < 2 || IsPlaying)
            return;
        var source = new CancellationTokenSource();
        _playback = source;
        IsPlaying = true;
        if (_time >= animation.Frames - 1)
            _time = 0; // started at the end: play from the beginning
        var last = Stopwatch.GetTimestamp();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(16));
        try
        {
            while (await timer.WaitForNextTickAsync(source.Token))
            {
                var now = Stopwatch.GetTimestamp();
                var seconds = Stopwatch.GetElapsedTime(last, now).TotalSeconds;
                last = now;
                _time += seconds * animation.Speed / SpeedUnit * SpeedFactor;
                if (_time >= animation.Frames)
                {
                    if (!Loop)
                    {
                        _time = animation.Frames - 1;
                        PublishTime();
                        break;
                    }
                    _time %= animation.Frames;
                }
                PublishTime();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user, a new model or the viewer being replaced.
        }
        finally
        {
            if (ReferenceEquals(_playback, source))
            {
                _playback = null;
                IsPlaying = false;
            }
            source.Dispose();
        }
    }

    /// <summary>Moves the slider to the whole frame of the playing time (rendering follows when the frame changed).</summary>
    private void PublishTime()
    {
        _advancing = true;
        Frame = Math.Min(Math.Floor(_time), FrameMaximum);
        _advancing = false;
    }

    private void StopPlayback()
    {
        _playback?.Cancel();
        _playback = null;
        IsPlaying = false;
    }

    public void Dispose()
    {
        Options.PropertyChanged -= OnOptionsChanged;
        StopPlayback();
        _frames.Stop();
    }

    partial void OnYawChanged(double value) => RenderView();
    partial void OnPitchChanged(double value) => RenderView();
    partial void OnZoomFactorChanged(double value) => RenderView();
    partial void OnPanXChanged(double value) => RenderView();
    partial void OnPanYChanged(double value) => RenderView();
    partial void OnShowPoseChanged(bool value) => Render();
    partial void OnShowSkeletonChanged(bool value) => Render();
    partial void OnShowWeightsChanged(bool value) => Render();

    /// <summary>A change of the viewpoint only: the bitmap path draws again, the GL view turns its uniforms without any work here.</summary>
    private void RenderView()
    {
        if (!UseOpenGl)
            Render();
    }

    /// <summary>What the GL view draws; the same instance is rebuilt in place, <see cref="SceneStamp"/> tells when.</summary>
    [ObservableProperty]
    private ModelScene? _scene;

    [ObservableProperty]
    private int _sceneStamp;

    private readonly ModelSceneBuilder _sceneBuilder = new();

    /// <summary>The fly camera; the input layer moves it in place and bumps <see cref="CameraStamp"/>.</summary>
    public FlyCamera FlyCamera { get; } = new();

    [ObservableProperty]
    private int _cameraStamp;

    private bool _flyFramed;

    /// <summary>A display setting changed in the View menu: draw again; the fly camera is put in front of the scene when it is switched on.</summary>
    private void OnOptionsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewOptions.FlyMode):
                if (Options.FlyMode)
                    FrameFlyCamera();
                break;
            case nameof(ViewOptions.Solid):
            case nameof(ViewOptions.Edges):
            case nameof(ViewOptions.Textured):
            case nameof(ViewOptions.CullBackfaces):
            case nameof(ViewOptions.ShowUndrawn):
            case nameof(ViewOptions.UseOpenGl):
                Render();
                break;
        }
    }

    /// <summary>Puts the fly camera in front of the scene, looking the way the orbit view looks now.</summary>
    private void FrameFlyCamera()
    {
        if (Scene is not { IsEmpty: false } scene)
            return;
        var orbit = new ModelCamera(new ModelViewSettings((float)Yaw, (float)Pitch, 1), scene.FitMin, scene.FitMax, scene.DepthRadius, 640, 480);
        FlyCamera.Frame(scene.FitMin, scene.FitMax, scene.DepthRadius, orbit.ViewDirection);
        _flyFramed = true;
        CameraStamp++;
    }

    private void UpdateFlyScene(ModelScene scene)
    {
        FlyCamera.UpdateScene((scene.FitMin + scene.FitMax) / 2, scene.DepthRadius);
        if (Options.FlyMode && !_flyFramed)
            FrameFlyCamera(); // the first scene of this file (or a new model): start in front of it
    }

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
            if (UseOpenGl)
            {
                var empty = _sceneBuilder.Build([], [], new ModelViewSettings());
                Scene = empty;
                SceneStamp = empty.Version;
            }
            return;
        }

        // Pose, settings and textures are taken here, on the UI thread; only the rasteriser runs on the worker (the newest request wins).
        var overlay = BuildOverlay(mesh, out var poseNote);
        var settings = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor, Solid, Edges || !Solid, CullBackfaces, ShowUndrawn, Textured, (float)PanX, (float)PanY);
        var textures = TexturesOf(mesh);
        if (UseOpenGl)
        {
            // The GL view draws from the scene; the viewpoint (yaw, pitch, zoom, pan) is bound to it separately.
            var scene = _sceneBuilder.Build(mesh.Vertices, mesh.Primitives, settings, textures, overlay);
            Scene = scene;
            SceneStamp = scene.Version;
            UpdateFlyScene(scene);
        }
        else
        {
            _frames.Request((buffers, pixels) => ModelRasterizer.Render(mesh, settings, ImageWidth, ImageHeight, textures, overlay, buffers, pixels));
        }
        Details = Describe(mesh) + poseNote;
    }

    /// <summary>Posed vertices, skin colours and bone lines for the current settings; null when none of them is wanted or possible.</summary>
    private ModelOverlay? BuildOverlay(ModelMesh mesh, out string note)
    {
        note = "";
        if (!HasSkeleton || _skeleton is null || _skin is null)
            return null;

        var frame = (int)Math.Round(Frame);
        SkeletonPose? pose = null;
        var animation = SelectedAnimation?.Animation;
        if (animation is not null && animation.Keys > 0)
        {
            FrameText = DescribeFrame(animation, frame);
            if (ShowPose || ShowSkeleton)
            {
                try
                {
                    pose = SkeletonPose.AtFrame(_skeleton, animation, Math.Clamp(frame, 0, animation.Frames - 1), _sine, BlendKeys, RootMotion);
                }
                catch (InvalidDataException exception)
                {
                    note = $"pose: {exception.Message}\n";
                }
            }
        }
        else
        {
            FrameText = "no animation fits this skeleton";
        }

        IReadOnlyList<ModelVertex>? vertices = null;
        if (ShowPose && pose is not null)
            vertices = pose.Apply(mesh.Vertices, _skin);

        IReadOnlyList<SkeletonLine>? lines = null;
        if (ShowSkeleton)
            lines = BoneLines(ShowPose && pose is not null ? pose.Joints : RestJoints(_skeleton));

        var colours = ShowWeights ? WeightColours(mesh) : null;
        var fit = ShowPose && animation is not null && pose is not null ? FitOf(mesh, animation) : null;
        return vertices is null && colours is null && lines is null ? null : new ModelOverlay(vertices, colours, lines, fit);
    }

    /// <summary>
    /// The corners of the box around the model in every key pose of the animation, so that playing it does not move or
    /// clip the view. Cached per mesh, animation and root motion setting.
    /// </summary>
    private ModelVertex[] FitOf(ModelMesh mesh, ModelAnimation animation)
    {
        var cacheKey = (mesh, animation, RootMotion);
        if (_fits.TryGetValue(cacheKey, out var cached))
            return cached;

        int minX = int.MaxValue, minY = int.MaxValue, minZ = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue, maxZ = int.MinValue;
        void Add(IEnumerable<ModelVertex> points)
        {
            foreach (var v in points)
            {
                minX = Math.Min(minX, v.X); maxX = Math.Max(maxX, v.X);
                minY = Math.Min(minY, v.Y); maxY = Math.Max(maxY, v.Y);
                minZ = Math.Min(minZ, v.Z); maxZ = Math.Max(maxZ, v.Z);
            }
        }
        try
        {
            for (var key = 0; key < animation.Keys; key++)
                Add(SkeletonPose.Compute(_skeleton!, animation, key, _sine, RootMotion).Apply(mesh.Vertices, _skin!));
        }
        catch (InvalidDataException)
        {
            // Frame on what was collected.
        }
        return _fits[cacheKey] = [new ModelVertex((short)minX, (short)minY, (short)minZ), new ModelVertex((short)maxX, (short)maxY, (short)maxZ)];
    }

    private string DescribeFrame(ModelAnimation animation, int frame)
    {
        var segment = animation.SegmentAt(frame);
        var text = new StringBuilder($"frame {frame} of {animation.Frames} · {animation.Speed / SpeedUnit:0.#} frames/s");
        if (animation.KeyList.Count == 0)
        {
            text.Append(" · every frame is a key");
            return text.ToString();
        }
        text.Append($" · key {segment.From + 1} (frame {segment.FromFrame})");
        if (segment.From != segment.To)
            text.Append($" → {segment.To + 1} (frame {segment.ToFrame}), blend {segment.Weight(frame) * 100 / 4096}%");
        var events = animation.KeyList[segment.From].Events.Select(AnimationEvents.Describe).ToList();
        if (events.Count > 0)
            text.Append($"\nevents of key {segment.From + 1}: {string.Join("; ", events)}");
        return text.ToString();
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
            // A blend from a record before the vertex's own run is overwritten by that run later (the game walks the records in order).
            if (blend.Vertex >= colours.Length || owner[blend.Vertex] < 0 || b < owner[blend.Vertex])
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
