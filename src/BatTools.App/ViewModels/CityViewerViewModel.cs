using System.Numerics;
using Avalonia.Threading;
using BatTools.App.Services;
using BatTools.Formats.World;
using BatTools.Rendering;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BatTools.App.ViewModels;

/// <summary>
/// The whole district in 3D: every piece of the world grid at its place (see <see cref="CityModel"/>), drawn by OpenGL with a free
/// camera. A city has up to ~1300 pieces of ~4000 triangles each, so only the pieces within a chosen radius of the camera are drawn;
/// their meshes are built by worker threads, nearest first, and each distinct piece is built (and kept on the GPU) once however many
/// cells show it. There is no software fallback: a city is far too large for the bitmap renderer.
/// </summary>
public sealed partial class CityViewerViewModel : ViewerViewModel, IDisposable
{
    private const float PieceSize = PlacedPiece.Size;
    private const int MapPixelsPerPiece = 8;

    private readonly CancellationTokenSource _stop = new();
    private readonly Lock _loaderGate = new();
    private readonly HashSet<int> _failed = [];
    private CityModel? _model;
    private Vector3 _origin;
    private PlacedPiece[] _placements = [];
    private volatile int _generation;
    private ModelViewSettings _settings;
    private CitySpawnDisplay _spawnDisplay;
    private byte? _spawnMissionProgress;
    private (int Column, int Row)? _lastCell;
    private volatile int[] _wanted = [];
    private volatile HashSet<int> _interest = [];
    private bool _loaderRunning;
    private int _refreshPosted;
    private int _mapMinColumn, _mapMinRow;

    /// <param name="open">Opens the district (runs on a worker thread); returns the model, or null with the reason.</param>
    public CityViewerViewModel(Func<(CityModel? Model, string Reason)> open, ViewOptions options)
    {
        Options = options;
        Options.PropertyChanged += OnOptionsChanged;
        _settings = SettingsOf(options);
        _status = "Reading the tile pages and the world grid…";
        _ = OpenAsync(open);
    }

    /// <summary>The shared display settings (View menu).</summary>
    public ViewOptions Options { get; }

    /// <summary>What the GL view draws.</summary>
    [ObservableProperty]
    private CityScene? _scene;

    /// <summary>Changes whenever the instances or the meshes of the scene changed.</summary>
    [ObservableProperty]
    private int _sceneStamp;

    public FlyCamera FlyCamera { get; } = new();

    [ObservableProperty]
    private int _cameraStamp;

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

    [ObservableProperty]
    private string _status;

    /// <summary>False while the district opens or when it cannot be shown.</summary>
    [ObservableProperty]
    private bool _isReady;

    [ObservableProperty]
    private bool _showEnemies = true;

    [ObservableProperty]
    private bool _showPickups = true;

    [ObservableProperty]
    private bool _showObjects = true;

    [ObservableProperty]
    private bool _showLifts = true;

    [ObservableProperty]
    private bool _showSpawnModels = true;

    [ObservableProperty]
    private bool _showGameFog;

    public bool HasGameFog => _model?.FogRange.Y > 0;

    [ObservableProperty]
    private bool _showSkySprites;

    public bool HasSkySprites => _model?.Sky.Count > 0;

    partial void OnShowSkySpritesChanged(bool value)
    {
        if (Scene is not { } scene)
            return;

        scene.ShowSkySprites = value;
        SceneStamp++;
    }

    partial void OnShowGameFogChanged(bool value)
    {
        if (Scene is not { } scene || _model is not { } model)
            return;

        scene.FogRange = value ? model.FogRange : Vector2.Zero;
        SceneStamp++;
    }

    [ObservableProperty]
    private bool _showSpawnLabels;

    [ObservableProperty]
    private bool _filterByMissionProgress;

    [ObservableProperty]
    private decimal? _missionProgress = 0;

    private byte? ActiveMissionProgress => FilterByMissionProgress
        ? (byte)Math.Clamp(MissionProgress ?? 0, 0, 255)
        : null;

    partial void OnFilterByMissionProgressChanged(bool value) => RefreshSpawnDisplay();

    partial void OnMissionProgressChanged(decimal? value)
    {
        if (FilterByMissionProgress)
            RefreshSpawnDisplay();
    }

    internal IEnumerable<(Vector3 Position, string Caption)> SpawnLabels()
    {
        if (_model is not { } model || Scene is not { } scene)
            yield break;

        var display = VisibleSpawns;
        foreach (var instance in scene.Instances)
        {
            if (instance.Piece.Mesh is null)
                continue;

            foreach (var spawn in model.Spawns(instance.Piece.TileId, ActiveMissionProgress))
            {
                if ((display & spawn.Kind) == 0)
                    continue;

                var marker = spawn.Marker.Position;
                var position = ShowSpawnModels && spawn.Model is not null
                    ? spawn.LabelPosition
                    : new Vector3(marker.X, marker.Y + 16, marker.Z);
                yield return (instance.Offset + position, spawn.Caption);
            }
        }
    }

    private CitySpawnDisplay VisibleSpawns =>
        (ShowEnemies ? CitySpawnDisplay.Enemies : 0) |
        (ShowPickups ? CitySpawnDisplay.Pickups : 0) |
        (ShowObjects ? CitySpawnDisplay.Objects : 0) |
        (ShowLifts ? CitySpawnDisplay.Lifts : 0) |
        (ShowSpawnModels ? CitySpawnDisplay.Models : 0);

    /// <summary>Radius around the camera, in pieces (32768 units), that is drawn.</summary>
    [ObservableProperty]
    private double _drawRadius = 6;

    /// <summary>Largest radius: the whole grid.</summary>
    [ObservableProperty]
    private double _maxRadius = 64;

    /// <summary>Flying speed in units per second (a cell is 512 units, a piece 32768).</summary>
    [ObservableProperty]
    private double _flySpeed = 6000;

    /// <summary>The overview map: the cropped grid and the projected pickup origins.</summary>
    [ObservableProperty]
    private PixelImage? _mapImage;

    /// <summary>Camera position and heading on the map (pixels of <see cref="MapImage"/>, degrees) and the draw radius in pixels.</summary>
    [ObservableProperty]
    private double _mapCameraX;

    [ObservableProperty]
    private double _mapCameraZ;

    [ObservableProperty]
    private double _mapHeading;

    [ObservableProperty]
    private double _mapRadius;

    private void UpdateMap()
    {
        if (_model is null)
            return;
        var camera = FlyCamera.Position;
        MapCameraX = ((camera.X + _origin.X) / PieceSize - _mapMinColumn) * MapPixelsPerPiece;
        MapCameraZ = ((camera.Z + _origin.Z) / PieceSize - _mapMinRow) * MapPixelsPerPiece;
        MapHeading = FlyCamera.Yaw;
        MapRadius = (DrawRadius + 0.5) * MapPixelsPerPiece;
    }

    private void BuildMap()
    {
        if (_model is not { } model || _placements.Length == 0)
            return;
        const int margin = 1;
        _mapMinColumn = _placements.Min(p => p.Column) - margin;
        _mapMinRow = _placements.Min(p => p.Row) - margin;
        int width = (_placements.Max(p => p.Column) + margin + 1 - _mapMinColumn) * MapPixelsPerPiece;
        int height = (_placements.Max(p => p.Row) + margin + 1 - _mapMinRow) * MapPixelsPerPiece;
        var pixels = new uint[width * height];
        Array.Fill(pixels, 0xFF1C1F24u);
        var display = VisibleSpawns;
        foreach (var p in _placements)
        {
            int x = (p.Column - _mapMinColumn) * MapPixelsPerPiece;
            int y = (p.Row - _mapMinRow) * MapPixelsPerPiece;
            for (var row = 0; row < MapPixelsPerPiece; row++)
                pixels.AsSpan((y + row) * width + x, MapPixelsPerPiece).Fill(0xFF7C9CBCu);
            foreach (var spawn in model.Spawns(p.TileId, ActiveMissionProgress))
            {
                if ((display & spawn.Kind) == 0)
                    continue;
                var position = spawn.Marker.Position;
                int dx = (position.X + PlacedPiece.Size / 2) * MapPixelsPerPiece / PlacedPiece.Size;
                int dy = (position.Z + PlacedPiece.Size / 2) * MapPixelsPerPiece / PlacedPiece.Size;
                pixels[(y + dy) * width + x + dx] = spawn.Marker.Colour;
            }
        }
        MapImage = new PixelImage(width, height, pixels);
    }

    /// <summary>A click on the overview map: the camera moves above that place, keeping its height and heading.</summary>
    [RelayCommand]
    private void MoveTo(Vector2 point)
    {
        if (_model is null)
            return;
        var at = FlyCamera.Position;
        var cell = point / MapPixelsPerPiece;
        FlyCamera.Position = new Vector3((cell.X + _mapMinColumn) * PieceSize - _origin.X, at.Y, (cell.Y + _mapMinRow) * PieceSize - _origin.Z);
        CameraStamp++;
    }

    public string Hint =>
        "Fly camera (View menu): click the view first. W A S D or arrows move, Q / E go down / up, Shift is four times faster, left drag looks " +
        "around, the wheel moves forward / back. With the fly camera off the city is orbited around the pieces in range of the last flight position.";

    partial void OnDrawRadiusChanged(double value)
    {
        UpdateMap();
        _lastCell = null;
        RefreshVisible();
    }

    partial void OnFlySpeedChanged(double value) => FlyCamera.FixedSpeed = (float)value;

    partial void OnShowEnemiesChanged(bool value) => RefreshSpawnDisplay();
    partial void OnShowPickupsChanged(bool value) => RefreshSpawnDisplay();
    partial void OnShowObjectsChanged(bool value) => RefreshSpawnDisplay();
    partial void OnShowLiftsChanged(bool value) => RefreshSpawnDisplay();
    partial void OnShowSpawnModelsChanged(bool value)
    {
        NewScene();
        RefreshVisible();
    }

    private void RefreshSpawnDisplay()
    {
        BuildMap();
        NewScene();
        RefreshVisible();
    }

    partial void OnCameraStampChanged(int value)
    {
        RefreshVisible();
        UpdateMap();
    }

    private static ModelViewSettings SettingsOf(ViewOptions o) =>
        new(Solid: o.Solid, Edges: o.Edges || !o.Solid, CullBackfaces: o.CullBackfaces, ShowUndrawn: o.ShowUndrawn, Textured: o.Textured);

    private async Task OpenAsync(Func<(CityModel? Model, string Reason)> open)
    {
        (CityModel? Model, string Reason) result;
        try
        {
            result = await Task.Run(open, _stop.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            Status = $"Cannot open the district: {exception.Message}";
            return;
        }
        if (_stop.IsCancellationRequested)
            return;
        if (result.Model is not { } model || model.Placements.Count == 0)
        {
            Status = result.Model is null ? result.Reason : "The world grid has no piece that can be shown.";
            return;
        }

        _model = model;
        _placements = [.. model.Placements];

        // The world is rebased on the piece nearest to the middle of all pieces, so the floats stay small and the camera starts there.
        var centre = new Vector3(_placements.Average(p => CityModel.CentreOf(p).X), 0, _placements.Average(p => CityModel.CentreOf(p).Z));
        var start = _placements.MinBy(p => Vector3.DistanceSquared(CityModel.CentreOf(p), centre));
        _origin = CityModel.CentreOf(start);
        MaxRadius = Math.Max(2, Math.Max(_placements.Max(p => p.Column) - _placements.Min(p => p.Column), _placements.Max(p => p.Row) - _placements.Min(p => p.Row)));
        DrawRadius = Math.Min(DrawRadius, MaxRadius);

        FlyCamera.FixedSpeed = (float)FlySpeed;
        FlyCamera.FixedNear = 16;
        FlyCamera.Position = new Vector3(0, 14000, PieceSize * 0.6f);
        FlyCamera.SetDirection(new Vector3(0, -0.55f, -1));
        NewScene();
        BuildMap();
        IsReady = true;
        RefreshVisible();
        UpdateMap();
    }

    /// <summary>Starts over with new settings: the meshes are built again (their content depends on solid / edges / textures / culling).</summary>
    private void NewScene()
    {
        if (_model is not { } model)
            return;
        lock (_loaderGate)
        {
            _generation++;
            _settings = SettingsOf(Options);
            _spawnDisplay = VisibleSpawns;
            _spawnMissionProgress = ActiveMissionProgress;
            foreach (var piece in model.Pieces.Values)
                piece.Mesh = null;
            _failed.Clear();
        }
        Scene = new CityScene
        {
            Atlas = model.Atlas, Settings = _settings, Generation = _generation,
            Sky = model.Sky,
            ShowSkySprites = ShowSkySprites,
            FogRange = ShowGameFog ? model.FogRange : Vector2.Zero,
        };
        OnPropertyChanged(nameof(HasGameFog));
        OnPropertyChanged(nameof(HasSkySprites));
        _lastCell = null;
    }

    private void OnOptionsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewOptions.Solid):
            case nameof(ViewOptions.Edges):
            case nameof(ViewOptions.Textured):
            case nameof(ViewOptions.CullBackfaces):
            case nameof(ViewOptions.ShowUndrawn):
                if (_model is not null)
                {
                    NewScene();
                    RefreshVisible();
                }
                break;
            case nameof(ViewOptions.FlyMode):
                SceneStamp++;
                break;
        }
    }

    /// <summary>
    /// Chooses the pieces within the draw radius of the camera (nearest first), hands them to the scene and asks the workers for the
    /// meshes that are missing. Runs when the camera enters another piece or the radius changes, not on every step of a flight.
    /// </summary>
    private void RefreshVisible(bool force = false)
    {
        if (_model is null || Scene is not { } scene)
            return;
        var camera = FlyCamera.Position;
        var cell = ((int)MathF.Floor((camera.X + _origin.X) / PieceSize), (int)MathF.Floor((camera.Z + _origin.Z) / PieceSize));
        if (!force && _lastCell == cell)
            return;
        _lastCell = cell;

        var limit = ((float)DrawRadius + 0.5f) * PieceSize;
        var limitSquared = limit * limit;
        var visible = new List<(CityInstance Instance, float Distance)>();
        foreach (var placed in _placements)
        {
            var offset = CityModel.CentreOf(placed) - _origin;
            var dx = offset.X - camera.X;
            var dz = offset.Z - camera.Z;
            var distance = dx * dx + dz * dz;
            if (distance <= limitSquared && _model.Pieces.TryGetValue(placed.TileId, out var piece))
                visible.Add((new CityInstance(piece, offset) { Tint = _model.TintOf(placed) }, distance));
        }
        visible.Sort((a, b) => a.Distance.CompareTo(b.Distance));
        scene.Instances = visible.Select(v => v.Instance).ToArray();

        if (visible.Count > 0)
        {
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var (instance, _) in visible)
            {
                min = Vector3.Min(min, instance.Offset - new Vector3(PieceSize / 2, 20000, PieceSize / 2));
                max = Vector3.Max(max, instance.Offset + new Vector3(PieceSize / 2, 20000, PieceSize / 2));
            }
            scene.FitMin = min;
            scene.FitMax = max;
            scene.DepthRadius = (max - min).Length() / 2 + 1;
        }
        FlyCamera.UpdateScene(camera, limit);
        FlyCamera.FixedFar = limit + PieceSize * 1.5f;

        lock (_loaderGate)
        {
            _interest = [.. visible.Select(v => v.Instance.Piece.TileId)];
            _wanted = visible.Select(v => v.Instance.Piece).Where(p => p.Mesh is null && !_failed.Contains(p.TileId)).Select(p => p.TileId).Distinct().ToArray();
            if (_wanted.Length > 0 && !_loaderRunning)
            {
                _loaderRunning = true;
                _ = Task.Run(LoadLoop);
            }
        }
        UpdateStatus();
        SceneStamp++;
    }

    /// <summary>Builds the wanted meshes on several threads until nothing is wanted; a piece that left the range meanwhile is skipped.</summary>
    private void LoadLoop()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                int[] batch;
                int generation;
                ModelViewSettings settings;
                CitySpawnDisplay spawnDisplay;
                byte? missionProgress;
                lock (_loaderGate)
                {
                    batch = _wanted;
                    if (batch.Length == 0)
                        return;
                    _wanted = [];
                    generation = _generation;
                    settings = _settings;
                    spawnDisplay = _spawnDisplay;
                    missionProgress = _spawnMissionProgress;
                }
                var model = _model!;
                Parallel.ForEach(
                    batch,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2), CancellationToken = _stop.Token },
                    id =>
                    {
                        if (generation != _generation || !_interest.Contains(id))
                            return;
                        var mesh = model.BuildMesh(id, settings, spawnDisplay, missionProgress);
                        lock (_loaderGate)
                        {
                            if (generation != _generation)
                                return;
                            if (mesh is null)
                            {
                                _failed.Add(id);
                                return;
                            }
                            model.Pieces[id].Mesh = mesh;
                        }
                        PostRefresh();
                    });
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            lock (_loaderGate)
            {
                _loaderRunning = false;
                if (_wanted.Length > 0 && !_stop.IsCancellationRequested)
                {
                    _loaderRunning = true;
                    _ = Task.Run(LoadLoop);
                }
            }
        }
    }

    /// <summary>Asks the UI thread for a redraw; many finished meshes make one request.</summary>
    private void PostRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPosted, 1) == 1)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _refreshPosted, 0);
            if (_stop.IsCancellationRequested)
                return;
            UpdateStatus();
            SceneStamp++;
        }, DispatcherPriority.Background);
    }

    private void UpdateStatus()
    {
        if (_model is null || Scene is not { } scene)
            return;
        var instances = scene.Instances;
        var built = instances.Count(i => i.Piece.Mesh is not null);
        var triangles = instances.Sum(i => (long)(i.Piece.Mesh?.FillCount ?? 0)) / 3;
        var enemies = ShowEnemies ? $", {CountSpawns(CitySpawnDisplay.Enemies):N0} enemies in range" : "";
        var pickups = ShowPickups ? $", {CountSpawns(CitySpawnDisplay.Pickups):N0} pickups in range" : "";
        Status = $"{_model.Description}\nIn range {instances.Count} pieces (radius {DrawRadius:0} pieces), meshes ready {built}, about {triangles:N0} triangles drawn" +
                 enemies + pickups +
                 (built < instances.Count ? " · loading…" : "");

        int CountSpawns(CitySpawnDisplay kind) => instances.Sum(i => _model.Spawns(i.Piece.TileId, ActiveMissionProgress).Count(s => s.Kind == kind));
    }

    public void Dispose()
    {
        Options.PropertyChanged -= OnOptionsChanged;
        _stop.Cancel();
    }
}
