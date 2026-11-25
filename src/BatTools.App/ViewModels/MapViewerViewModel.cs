using System.Numerics;
using System.Text;
using Avalonia;
using BatTools.App.Services;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.Text;
using BatTools.Rendering;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BatTools.App.ViewModels;

/// <summary>
/// Viewer for a map piece <c>MAP0</c> (a piece of the city or of a building interior). Two views: the geometry (vertices and render
/// commands) drawn by the software rasteriser, textured from the tile pages (<c>*_TPAGE.MCD</c>) of the piece's texture keys and
/// turned with the mouse like a model; and the 64 x 64 cells seen from above (x to the right, z down), coloured by a chosen byte of the
/// cell record. Lighting is not applied (the game tints polygons with the light colours of the piece), so surfaces are flat shaded.
/// </summary>
public sealed partial class MapViewerViewModel : ViewerViewModel, IDisposable
{
    public const int ImageWidth = 800;
    public const int ImageHeight = 600;

    private readonly MapPiece _map;
    private readonly MapTextureSet? _textures;
    private readonly IReadOnlyList<ModelPrimitive> _primitives;
    private readonly Dictionary<MapTextureSource, ModelTextures> _renderTextures = [];
    private readonly IReadOnlyDictionary<string, MapSpawnModels>? _spawnModels;
    private readonly Dictionary<string, SpriteAtlas> _spawnAtlases = new(StringComparer.OrdinalIgnoreCase);

    private readonly FrameRenderer _frames;
    private readonly LocalisedText? _pickupNames;

    public MapViewerViewModel(TreeNodeViewModel node, MapPiece map, int fileSize, ViewOptions options, MapTextureSet? textures = null,
        IReadOnlyDictionary<string, MapSpawnModels>? spawnModels = null, LocalisedText? pickupNames = null)
    {
        _frames = new FrameRenderer(ImageWidth, ImageHeight, image => Image3D = image);
        Options = options;
        Options.PropertyChanged += OnOptionsChanged;
        _map = map;
        _pickupNames = pickupNames;
        Spawns = ReadSpawns(map, pickupNames);
        _textures = textures;
        _spawnModels = spawnModels;
        _primitives = map.ResolvedPrimitives(textures?.HandlerFlags);
        Title = node.Path;
        Summary = $"Map piece · 64 x 64 cells of 512 units · MAP0 chunk {map.ChunkSize} bytes · file {fileSize} bytes";
        Details = Describe(map);
        TextureNotes = textures is null ? "" : string.Join('\n', textures.Sources.Select(s => s.Note).Append(textures.ExeNote ?? "").Where(n => n.Length > 0));
        Sources = textures?.Sources ?? [];
        HasTextures = Sources.Any(s => s.Pages.Any(p => p is { Count: > 0 }));
        _selectedSource = Sources.FirstOrDefault();
        _image = Render();
        _selectedScript = Scripts.FirstOrDefault();
        _scriptListing = "";
        OnSelectedScriptChanged(_selectedScript);
        (_fit, _minHeight, _maxHeight) = FrameOf(map.MeshVertices);
        if (_fit.Length == 0 && Spawns.Count > 0)
        {
            const short half = MapPiece.PieceSize / 2;
            _fit = [new ModelVertex(-half, 0, -half), new ModelVertex(half - 1, 0, half - 1)];
        }
        Render3D();
    }

    public void Dispose()
    {
        Options.PropertyChanged -= OnOptionsChanged;
        _frames.Stop();
    }

    private readonly ModelVertex[] _fit;
    private readonly short _minHeight, _maxHeight;

    /// <summary>
    /// Frame of the piece: single stray vertices far from the rest (a few polygons of a piece float far outside it) would shrink the view,
    /// so the frame is the 0.5 % .. 99.5 % range of every axis. Also returns the height range for the clip slider.
    /// </summary>
    private static (ModelVertex[] Fit, short Min, short Max) FrameOf(IReadOnlyList<ModelVertex> vertices)
    {
        if (vertices.Count == 0)
            return ([], 0, 0);
        static short Pick(short[] sorted, double fraction) => sorted[Math.Clamp((int)(fraction * (sorted.Length - 1)), 0, sorted.Length - 1)];
        var x = vertices.Select(v => v.X).Order().ToArray();
        var y = vertices.Select(v => v.Y).Order().ToArray();
        var z = vertices.Select(v => v.Z).Order().ToArray();
        var low = new ModelVertex(Pick(x, 0.005), Pick(y, 0.005), Pick(z, 0.005));
        var high = new ModelVertex(Pick(x, 0.995), Pick(y, 0.995), Pick(z, 0.995));
        return ([low, high], low.Y, high.Y);
    }

    /// <summary>The tile page archives that can supply the textures of this piece (exteriors: one per day).</summary>
    public IReadOnlyList<MapTextureSource> Sources { get; }

    public bool HasTextures { get; }
    public bool HasSeveralSources => Sources.Count > 1;
    public string TextureNotes { get; }
    public bool HasTextureNotes => TextureNotes.Length > 0;

    [ObservableProperty]
    private MapTextureSource? _selectedSource;

    [ObservableProperty]
    private PixelImage? _image3D;

    [ObservableProperty]
    private double _yaw = 30;

    [ObservableProperty]
    private double _pitch = 35;

    [ObservableProperty]
    private double _zoomFactor = 1;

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
    private bool Textured => Options.Textured && (HasTextures || _spawnModels is { Count: > 0 });

    /// <summary>Height clip, 1 = everything; lower values hide polygons that lie wholly above (ceilings and roofs of interiors).</summary>
    [ObservableProperty]
    private double _clipHeight = 1;

    partial void OnClipHeightChanged(double value) => Render3D();
    partial void OnSelectedSourceChanged(MapTextureSource? value) => Render3D();
    partial void OnYawChanged(double value) => RenderView();
    partial void OnPitchChanged(double value) => RenderView();
    partial void OnZoomFactorChanged(double value) => RenderView();
    partial void OnPanXChanged(double value) => RenderView();
    partial void OnPanYChanged(double value) => RenderView();

    /// <summary>A change of the viewpoint only: the bitmap path draws again, the GL view turns its uniforms without any work here.</summary>
    private void RenderView()
    {
        if (!UseOpenGl)
            Render3D();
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
                Render3D();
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

    /// <summary>Asks the worker for a new 3D picture with the current settings (the newest request wins; see <see cref="FrameRenderer"/>).</summary>
    private void Render3D()
    {
        var settings = new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor, Solid, Edges || !Solid, CullBackfaces, ShowUndrawn, Textured,
            (float)PanX, (float)PanY, ClipHeight >= 0.999 ? null : _minHeight + (float)ClipHeight * (_maxHeight - _minHeight));
        var textures = TexturesOf(SelectedSource);
        var (markers, parts) = VisibleSpawns(settings.ClipAbove);
        var overlay = new ModelOverlay(Fit: _fit, Markers: markers, Parts: parts);
        var vertices = _map.MeshVertices;
        var primitives = _primitives;
        if (UseOpenGl)
        {
            // The GL view draws from the scene; the viewpoint is bound to it separately.
            SpriteAtlas? atlas = null;
            if (Textured && parts.Count > 0 && CurrentSpawnModels is { } models && !_spawnAtlases.TryGetValue(SpawnSource, out atlas))
            {
                atlas = SpriteAtlas.PackTextures(models.Parts.OfType<ModelPart>().Select(p => p.Textures).Prepend(textures));
                _spawnAtlases[SpawnSource] = atlas;
            }
            var scene = _sceneBuilder.Build(vertices, primitives, settings, textures, overlay, atlas);
            Scene = scene;
            SceneStamp = scene.Version;
            UpdateFlyScene(scene);
            return;
        }
        _frames.Request((buffers, pixels) => ModelRasterizer.Render(vertices, primitives, settings, ImageWidth, ImageHeight, textures, overlay, buffers, pixels));
    }

    public sealed record SpawnItem(int Index, bool IsEnemy, string Title, string Detail, ModelVertex? Position)
    {
        public string Coordinates => Position is { } p ? $"X {p.X}   Y {p.Y}   Z {p.Z}" : "Outside this map piece";
    }

    public IReadOnlyList<SpawnItem> Spawns { get; }
    public bool HasSpawns => Spawns.Count > 0;
    public string SpawnSummary => $"Spawns ({_map.Enemies} enemies, {_map.Pickups} pickups)";
    public bool CanFocusSpawn => SelectedSpawn?.Position is not null;
    private string SpawnSource => SelectedSource?.Archive ?? "";
    private MapSpawnModels? CurrentSpawnModels => _spawnModels?.GetValueOrDefault(SpawnSource);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFocusSpawn))]
    private SpawnItem? _selectedSpawn;

    [ObservableProperty]
    private int _mapTabIndex;

    public sealed record ReferenceLink(string Text, IRelayCommand Follow);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPickupScriptLinks))]
    private IReadOnlyList<ReferenceLink> _pickupScriptLinks = [];

    public bool HasPickupScriptLinks => PickupScriptLinks.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScriptPickupLinks))]
    private IReadOnlyList<ReferenceLink> _scriptPickupLinks = [];

    public bool HasScriptPickupLinks => ScriptPickupLinks.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasScriptRewards))]
    private string _scriptRewards = "";

    public bool HasScriptRewards => ScriptRewards.Length > 0;

    [ObservableProperty]
    private bool _showEnemies = true;

    [ObservableProperty]
    private bool _showPickups = true;

    [ObservableProperty]
    private bool _showSpawnModels = true;

    partial void OnSelectedSpawnChanged(SpawnItem? value)
    {
        PickupScriptLinks = value is { IsEnemy: false } spawn ? FindPickupScriptLinks(spawn.Index - _map.Enemies) : [];
        Render3D();
    }

    private IReadOnlyList<ReferenceLink> FindPickupScriptLinks(int pickupIndex)
    {
        var links = new List<ReferenceLink>();
        var pickup = _map.PickupTable[pickupIndex];
        if (pickup.CollectionScript is { } onCollect && onCollect < AllScripts.Count &&
            AllScripts[onCollect] is { Script.Commands.Count: > 0 } collection)
            links.Add(new ReferenceLink($"On collection → {collection.Title}", new RelayCommand(() => FollowScript(collection))));

        foreach (var script in AllScripts)
        for (var line = 0; line < script.Script.Commands.Count; line++)
        {
            var command = script.Script.Commands[line];
            if (MapScriptDisassembler.PickupRecordIndex(command) == pickupIndex)
                links.Add(new ReferenceLink($"{script.Title}, line {line} · {MapScriptDisassembler.Describe(command)}",
                    new RelayCommand(() => FollowScript(script))));
        }
        return links;
    }

    private void FollowScript(ScriptItem script)
    {
        SelectedScript = script;
        MapTabIndex = 2;
    }

    private void FollowPickup(SpawnItem spawn)
    {
        SelectedSpawn = spawn;
        MapTabIndex = 0;
    }
    partial void OnShowEnemiesChanged(bool value) => Render3D();
    partial void OnShowPickupsChanged(bool value) => Render3D();
    partial void OnShowSpawnModelsChanged(bool value) => Render3D();

    private static IReadOnlyList<SpawnItem> ReadSpawns(MapPiece map, LocalisedText? pickupNames)
    {
        var spawns = new List<SpawnItem>(map.Enemies + map.Pickups);
        foreach (var enemy in map.EnemyTable)
            spawns.Add(new SpawnItem(spawns.Count, true, $"Enemy #{enemy.Index} · Type {enemy.Type}",
                $"Model {enemy.Model} · {(enemy.Enabled ? "Enabled" : "Inactive by default")}", map.SpawnPosition(enemy)));
        foreach (var pickup in map.PickupTable)
        {
            var (name, effect) = PickupDescription.Describe(pickup, pickupNames);
            spawns.Add(new SpawnItem(spawns.Count, false, $"Pickup #{pickup.Index} ? {name}",
                $"{effect} ? {PickupDescription.SpawnStatus(pickup)} ? {PickupDescription.Behaviour(pickup)} ? Kind 0x{pickup.Kind:X2} ? Model {pickup.Model} ? Amount {pickup.Amount}",
                map.SpawnPosition(pickup)));
        }
        return spawns;
    }

    private (List<ModelMarker> Markers, List<ModelPart> Parts) VisibleSpawns(float? clipAbove)
    {
        var markers = new List<ModelMarker>(Spawns.Count);
        var parts = new List<ModelPart>(Spawns.Count);
        var models = ShowSpawnModels ? CurrentSpawnModels : null;
        ModelMarker? selected = null;
        foreach (var spawn in Spawns)
        {
            if (!(spawn.IsEnemy ? ShowEnemies : ShowPickups) || spawn.Position is not { } p || p.Y > clipAbove)
                continue;
            var part = models?.Parts[spawn.Index];
            if (part is not null)
                parts.Add(part);
            if (ReferenceEquals(spawn, SelectedSpawn))
                selected = new ModelMarker(p, 0xFFFFFFFF);
            else if (part is null)
                markers.Add(new ModelMarker(p, spawn.IsEnemy ? 0xFFFF6868 : 0xFF4BE0B6));
        }
        if (selected is { } marker)
            markers.Add(marker);
        return (markers, parts);
    }

    [RelayCommand]
    private void FocusSpawn(Rect viewport)
    {
        if (SelectedSpawn is not { Position: { } p } spawn)
            return;
        if (spawn.IsEnemy)
            ShowEnemies = true;
        else
            ShowPickups = true;
        if (ClipHeight < 0.999 && p.Y > _minHeight + ClipHeight * (_maxHeight - _minHeight))
            ClipHeight = 1;
        var target = new Vector3(p.X, p.Y, p.Z);
        var modelSize = 0f;
        if (ShowSpawnModels && CurrentSpawnModels?.Parts[spawn.Index] is { } part)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var vertex in part.Vertices)
            {
                var point = new Vector3(vertex.X, vertex.Y, vertex.Z);
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            target = (min + max) / 2;
            modelSize = (max - min).Length();
        }

        if (UseOpenGl && FlyMode)
        {
            var distance = modelSize > 0 ? Math.Clamp(modelSize * 2f, 650f, 4000f) : 1800f;
            FlyCamera.Position = target - FlyCamera.Forward * distance;
            CameraStamp++;
            return;
        }
        if (_fit.Length == 0)
            return;
        var width = UseOpenGl ? (float)viewport.Width : ImageWidth;
        var height = UseOpenGl ? (float)viewport.Height : ImageHeight;
        if (width < 2 || height < 2)
            return;
        var low = new Vector3(_fit[0].X, _fit[0].Y, _fit[0].Z);
        var high = new Vector3(_fit[1].X, _fit[1].Y, _fit[1].Z);
        ZoomFactor = modelSize > 0 ? Math.Clamp((high - low).Length() / modelSize * 0.25f, 2, 80) : 2;
        var camera = new ModelCamera(new ModelViewSettings((float)Yaw, (float)Pitch, (float)ZoomFactor),
            low, high, 1, width, height);
        var projected = camera.Project(target.X, target.Y, target.Z);
        PanX = width / 2 - projected.X;
        PanY = height / 2 - projected.Y;
    }

    /// <summary>The render-side textures of a source: uv table 0..5 = texture key 0..5 of the piece; the uv flags come from the EXE (null = 0).</summary>
    private ModelTextures? TexturesOf(MapTextureSource? source)
    {
        if (source is null)
            return null;
        if (!_renderTextures.TryGetValue(source, out var textures))
        {
            IReadOnlyList<SpriteTexture?> Table(int k) => source.Pages[k] ?? [];
            textures = new ModelTextures(Table(0), _textures?.UvFlags, Enumerable.Range(1, 5).Select(Table).ToList());
            _renderTextures[source] = textures;
        }
        return textures;
    }

    public string Title { get; }
    public string Summary { get; }
    public string Details { get; }

    /// <summary>One row of the script list.</summary>
    public sealed record ScriptItem(MapScript Script)
    {
        public string Title => $"Script {Script.Index}";
        public string Detail => Script.Commands.Count == 0 ? "empty" : $"{Script.Commands.Count} cmd";
    }

    private IReadOnlyList<ScriptItem>? _allScripts;

    private IReadOnlyList<ScriptItem> AllScripts => _allScripts ??= _map.ScriptTable.Select(s => new ScriptItem(s)).ToList();

    public string ScriptSummary => $"{_map.ScriptTable.Count} scripts, {_map.ScriptTable.Sum(s => s.Commands.Count)} commands, " +
                                   $"{_map.ScriptTable.Count(s => s.Commands.Count > 0)} not empty";

    /// <summary>The scripts shown in the list (empty ones can be hidden).</summary>
    public IReadOnlyList<ScriptItem> Scripts => HideEmptyScripts ? AllScripts.Where(s => s.Script.Commands.Count > 0).ToList() : AllScripts;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Scripts))]
    private bool _hideEmptyScripts = true;

    [ObservableProperty]
    private ScriptItem? _selectedScript;

    [ObservableProperty]
    private string _scriptListing = "";

    partial void OnHideEmptyScriptsChanged(bool value)
    {
        if (SelectedScript is not null && !Scripts.Contains(SelectedScript))
            SelectedScript = Scripts.FirstOrDefault();
    }

    partial void OnSelectedScriptChanged(ScriptItem? value)
    {
        var links = new List<ReferenceLink>();
        var rewards = new List<string>();
        if (value is null)
        {
            ScriptListing = "";
            ScriptPickupLinks = links;
            ScriptRewards = "";
            return;
        }
        foreach (var pickup in _map.PickupTable)
        {
            if (pickup.CollectionScript != value.Script.Index || value.Script.Commands.Count == 0)
                continue;
            var spawn = Spawns[_map.Enemies + pickup.Index];
            links.Add(new ReferenceLink($"Started on collection of {spawn.Title}", new RelayCommand(() => FollowPickup(spawn))));
        }
        for (var line = 0; line < value.Script.Commands.Count; line++)
        {
            var command = value.Script.Commands[line];
            if (MapScriptDisassembler.PickupRecordIndex(command) is { } index && index < _map.Pickups)
            {
                var spawn = Spawns[_map.Enemies + index];
                links.Add(new ReferenceLink($"Line {line} → {spawn.Title}", new RelayCommand(() => FollowPickup(spawn))));
            }
            if (command.Opcode == 0x7D)
            {
                var (name, effect) = PickupDescription.Describe(command.A, command.B, _pickupNames);
                rewards.Add($"Line {line} · Direct reward: {name} · {effect}");
            }
        }
        ScriptPickupLinks = links;
        ScriptRewards = string.Join('\n', rewards);
        var text = new StringBuilder();
        text.AppendLine($"Script {value.Script.Index}: {value.Script.Commands.Count} commands");
        text.AppendLine("'>' marks a line that a goto line jumps to; line numbers count from 0.");
        text.AppendLine();
        text.Append(MapScriptDisassembler.ListingText(value.Script));
        ScriptListing = text.ToString();
    }

    public static IReadOnlyList<string> Modes { get; } =
        ["Kind (byte 3)", "Floor height", "Ceiling height", "Camera mode", "Zone (byte 1)", "Script zone (byte 7)", "Byte 6"];

    public static IReadOnlyList<int> Zooms { get; } = [4, 8, 12];

    [ObservableProperty]
    private string _mode = Modes[0];

    [ObservableProperty]
    private int _zoom = 8;

    [ObservableProperty]
    private PixelImage _image;

    public string Legend => "Labels are only distinct colours; heights are grey (units of 32, black = 0). Solid cells (kind 0x20) are not marked separately.";

    partial void OnModeChanged(string value) => Image = Render();

    private PixelImage Render()
    {
        var pixels = new uint[MapPiece.GridSide * MapPiece.GridSide];
        for (var i = 0; i < pixels.Length; i++)
        {
            var cell = _map.Cells[i];
            pixels[i] = Mode switch
            {
                "Floor height" => LabelColours.Grey(cell.Floor),
                "Ceiling height" => LabelColours.Grey(cell.Ceiling),
                "Camera mode" => LabelColours.Colour(cell.Camera),
                "Zone (byte 1)" => LabelColours.Colour(cell.Zone),
                "Script zone (byte 7)" => LabelColours.Colour(cell.ScriptZone),
                "Byte 6" => LabelColours.Colour(cell.Unknown6),
                _ => LabelColours.Colour(cell.Kind),
            };
        }
        return new PixelImage(MapPiece.GridSide, MapPiece.GridSide, pixels);
    }

    private static string Describe(MapPiece m)
    {
        var text = new StringBuilder();
        text.AppendLine("Header counts");
        text.AppendLine($"  vertices          {m.Vertices}");
        text.AppendLine($"  primitives        {m.Primitives}");
        text.AppendLine($"  path nodes        {m.PathNodes}");
        text.AppendLine($"  lights            {m.Lights}");
        text.AppendLine($"  enemies           {m.Enemies}");
        text.AppendLine($"  pickups           {m.Pickups}");
        text.AppendLine($"  3D objects        {m.Objects}");
        text.AppendLine($"  lifts             {m.Lifts}");
        text.AppendLine($"  texture anims     {m.TextureAnimations}");
        text.AppendLine($"  interaction cls.  {m.InteractionClasses}");
        text.AppendLine($"  scripts           {m.Scripts}");
        text.AppendLine($"  colour quads      {m.ColourQuads}");
        text.AppendLine($"  body length       0x{m.BodyLength:X}");
        text.AppendLine();
        text.AppendLine("Texture keys (tile page of *_TPAGE.MCD, MBX records)");
        var keys = m.TextureKeys;
        for (var i = 0; i < keys.Count; i++)
        {
            text.AppendLine(keys[i].IsUsed
                ? $"  {i}: page 00{keys[i].PageNumber & 0xFF:X2}, {(keys[i].Is4Bit ? 4 : 8)}-bit, {keys[i].Extra} records"
                : $"  {i}: unused");
        }
        return text.ToString();
    }
}
