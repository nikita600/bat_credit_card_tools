using System.Collections.ObjectModel;
using BatTools.App.Services;
using BatTools.Formats.Clues;
using BatTools.Formats.Demos;
using BatTools.Formats;
using BatTools.Formats.Disc;
using BatTools.Formats.Exe;
using BatTools.Formats.Enemies;
using BatTools.Formats.Levels;
using BatTools.Formats.Maps;
using BatTools.Formats.Models;
using BatTools.Formats.Pictures;
using BatTools.Formats.Sound;
using BatTools.Formats.Text;
using BatTools.Formats.Textures;
using BatTools.Formats.Vehicles;
using BatTools.Formats.World;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BatTools.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const string AppTitle = "Bat Tools";

    private static readonly ViewerViewModel NothingOpen =
        new MessageViewerViewModel("No disc image", "File → Open BIN/CUE… (Ctrl+O) to browse the files of your own disc.");

    private readonly IWindowServices _window;
    private DiscImageFiles? _image;
    private int _selectionVersion;
    private int _imageVersion;
    private bool _disposed;
    private string? _imagePath;
    private (IReadOnlyList<int>? Flags, string? Note, SineTable? Sine, ExeInfo? Exe)? _exeData;
    private IReadOnlyList<TextureFormEntry>? _discTextureForms;

    public MainWindowViewModel(IWindowServices window) => _window = window;

    /// <summary>The display settings of the 3D viewers (View menu); every model and map viewer reads these.</summary>
    public ViewOptions ViewOptions { get; } = new();

    /// <summary>Files tab: the disc as it is laid out.</summary>
    public ObservableCollection<TreeNodeViewModel> Roots { get; } = [];

    /// <summary>Assets tab: one root per asset type (<see cref="AssetKinds"/>).</summary>
    public ObservableCollection<TreeNodeViewModel> AssetRoots { get; } = [];

    [ObservableProperty]
    private string _title = AppTitle;

    [ObservableProperty]
    private string _status = "Ready";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseImageCommand))]
    private bool _isImageOpen;

    [ObservableProperty]
    private TreeNodeViewModel? _selectedNode;

    [ObservableProperty]
    private TreeNodeViewModel? _selectedAssetNode;

    /// <summary>0 = Files, 1 = Assets. Each tab keeps its own selection; the content pane follows the visible tab.</summary>
    [ObservableProperty]
    private int _selectedTab;

    [ObservableProperty]
    private ViewerViewModel _viewer = NothingOpen;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await _window.PickDiscImageAsync();
        if (path is null)
            return;
        await OpenImageAsync(path);
    }

    public Task RestoreLastFileAsync()
    {
        var last = LastOpenedFile.Load();
        return last is not null && File.Exists(last.ImagePath)
            ? OpenImageAsync(last.ImagePath, last)
            : Task.CompletedTask;
    }

    public Task OpenImageAsync(string path) => OpenImageAsync(path, null);

    private async Task OpenImageAsync(string path, LastOpenedFile? restore)
    {
        if (_disposed)
            return;

        CloseImage();
        var version = _imageVersion;
        Status = $"Opening {path}…";
        try
        {
            path = Path.GetFullPath(path);
            var (image, roots, assetRoots) = await Task.Run(() =>
            {
                var opened = DiscImageFiles.Open(path);
                try
                {
                    return (opened, WorkspaceTreeBuilder.Build(opened), AssetCatalogBuilder.Build(opened, AssetKinds.All));
                }
                catch
                {
                    opened.Dispose();
                    throw;
                }
            });
            if (version != _imageVersion)
            {
                image.Dispose();
                return;
            }

            _image = image;
            _imagePath = path;
            foreach (var node in roots)
                Roots.Add(node);
            foreach (var node in assetRoots)
                AssetRoots.Add(node);
            IsImageOpen = true;
            Title = $"{AppTitle} — {Path.GetFileName(path)}";
            Status = $"{path} · volume {image.VolumeId} · {image.EnumeratePaths().Count()} files";
            Viewer = new MessageViewerViewModel(Path.GetFileName(path), "Select a file in the tree.");
            if (restore?.NodePath is { } nodePath && RestoreSelection(nodePath, restore.AssetTab))
                return;

            if (restore is null)
                new LastOpenedFile(path, null, false).Save();
        }
        catch (Exception exception)
        {
            if (version != _imageVersion)
                return;

            Status = $"Failed to open {path}";
            Viewer = new MessageViewerViewModel("Cannot open the image", exception.Message);
        }
    }

    private bool RestoreSelection(string path, bool assetTab)
    {
        if (assetTab)
        {
            foreach (var group in AssetRoots)
            {
                var node = group.Children.FirstOrDefault(child => child.Path == path && child.HasContent);
                if (node is null)
                    continue;

                group.IsExpanded = true;
                SelectedTab = 1;
                SelectedAssetNode = node;
                return true;
            }
        }

        var nodes = (IEnumerable<TreeNodeViewModel>)Roots;
        var parents = new List<TreeNodeViewModel>();
        var parts = path.Split('/');
        var prefix = "";
        foreach (var part in parts)
        {
            prefix = prefix.Length == 0 ? part : $"{prefix}/{part}";
            var node = nodes.FirstOrDefault(child => child.Path == prefix && child.Kind != NodeKind.Error);
            if (node is null)
                return false;

            if (prefix == path && node.HasContent)
            {
                foreach (var parent in parents)
                    parent.IsExpanded = true;
                SelectedTab = 0;
                SelectedNode = node;
                return true;
            }

            parents.Add(node);
            nodes = node.Children;
        }
        return false;
    }

    [RelayCommand(CanExecute = nameof(IsImageOpen))]
    private void CloseImage()
    {
        _imageVersion++;
        _selectionVersion++;
        _imagePath = null;
        _exeData = null;
        _discTextureForms = null;
        SelectedNode = null;
        SelectedAssetNode = null;
        Roots.Clear();
        AssetRoots.Clear();
        _image?.Dispose();
        _image = null;
        IsImageOpen = false;
        Title = AppTitle;
        Status = "Ready";
        Viewer = NothingOpen;
    }

    [RelayCommand]
    private Task ShowAboutAsync() => _window.ShowAboutAsync();

    [RelayCommand]
    private void Exit() => _window.Exit();

    /// <summary>A viewer that runs something (a playing animation) is stopped when it is replaced.</summary>
    partial void OnViewerChanged(ViewerViewModel? oldValue, ViewerViewModel newValue) => (oldValue as IDisposable)?.Dispose();

    partial void OnSelectedNodeChanged(TreeNodeViewModel? value)
    {
        if (SelectedTab == 0)
            _ = ShowNodeAsync(value);
    }

    partial void OnSelectedAssetNodeChanged(TreeNodeViewModel? value)
    {
        if (SelectedTab == 1)
            _ = ShowNodeAsync(value);
    }

    partial void OnSelectedTabChanged(int value)
    {
        if (IsImageOpen)
            _ = ShowNodeAsync(value == 0 ? SelectedNode : SelectedAssetNode);
    }

    private async Task ShowNodeAsync(TreeNodeViewModel? node)
    {
        var version = ++_selectionVersion;
        if (node is null)
        {
            if (IsImageOpen)
                Viewer = new MessageViewerViewModel("Nothing selected", "Select a file or an asset in the tree.");
            return;
        }
        if (node.Kind == NodeKind.Error)
        {
            Viewer = new MessageViewerViewModel(node.Path, node.Note ?? node.Name);
            return;
        }
        if (node.Kind == NodeKind.AssetGroup)
        {
            Viewer = new MessageViewerViewModel(node.Name, $"{node.Note}.\n{node.Children.Count} found on this disc.");
            return;
        }
        if (!node.HasContent)
        {
            Viewer = new MessageViewerViewModel(node.Path, $"Folder, {node.Children.Count} items.");
            return;
        }

        Viewer = new MessageViewerViewModel(node.Path, "Reading…");
        try
        {
            var files = _image;
            var (bytes, textures, map) = await Task.Run(() =>
            {
                var content = node.ReadContent();
                if (files is null)
                    return (content, null, null);
                return (content, LoadModelTextures(files, node, content), LoadMapAssets(files, node, content));
            });
            if (version == _selectionVersion)
            {
                var viewer = CreateViewer(node, bytes, textures, map);
                if (viewer is ModelViewerViewModel models)
                    models.PickSavePath = name => _window.PickSaveFileAsync("Export glTF", name, "glb", "Binary glTF (*.glb)");
                Viewer = viewer;
                if (viewer is not MessageViewerViewModel && _imagePath is { } imagePath)
                    new LastOpenedFile(imagePath, node.Path, SelectedTab == 1).Save();
            }
        }
        catch (Exception exception)
        {
            if (version == _selectionVersion)
                Viewer = new MessageViewerViewModel(node.Path, $"Cannot read: {exception.Message}");
        }
    }

    /// <summary>Picks the viewer for a node by its content; the hex dump is the fallback.</summary>
    private ViewerViewModel CreateViewer(TreeNodeViewModel node, ReadOnlyMemory<byte> bytes, ModelTextureSet? modelTextures = null,
        MapViewerAssets? map = null)
    {
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile or NodeKind.IffForm && TexturePageSet.IsTextureForm(bytes.Span))
        {
            try
            {
                return new TexturePageViewerViewModel(node, TexturePageSet.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the texture form: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile or NodeKind.IffForm && MapTilePage.IsTilePageForm(bytes.Span))
        {
            try
            {
                var path = node.Kind == NodeKind.IffForm ? node.Path[..node.Path.LastIndexOf('/')] : node.Path;
                var slash = path.LastIndexOf('/');
                var page = new NamedMapTilePage(slash < 0 ? "" : path[..slash], path[(slash + 1)..], MapTilePage.Read(bytes.Span));
                return new TexturePageViewerViewModel(node.Path, new DistrictTilePages([page], ""));
            }
            catch (InvalidDataException ex)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the map tile page: {ex.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && LoadPictures.IsPackedPicture(bytes.Span))
        {
            try
            {
                return new PictureViewerViewModel(node, LoadPictures.Read(bytes.Span), bytes.Length);
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the picture: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && BatcomputerPictures.IsZoomForm(bytes.Span))
        {
            try
            {
                return new PictureViewerViewModel(node, BatcomputerPictures.ReadMap(bytes.Span), bytes.Length,
                    $"FORM ZOOM · {bytes.Length} bytes packed");
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the map picture: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && BatcomputerPictures.IsPhotoForm(bytes.Span))
        {
            try
            {
                return new PhotoSetViewerViewModel(node, BatcomputerPictures.ReadPhotos(bytes.Span), bytes.Length);
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the clue photographs: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && ModelForm.IsModelForm(bytes.Span))
        {
            try
            {
                return new ModelViewerViewModel(node, ModelForm.Read(bytes.Span), bytes.Length, ViewOptions, modelTextures);
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the models: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && SoundBanks.IsSoundForm(bytes.Span))
        {
            try
            {
                return new SoundBankViewerViewModel(node, SoundBanks.Read(bytes.Span), bytes.Length);
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the sound banks: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && LocalisedText.IsTextFile(node.Name, bytes.Span))
        {
            try
            {
                return new TextViewerViewModel(node, LocalisedText.Read(node.Name, bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the text: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && MapPiece.IsMapForm(bytes.Span))
        {
            try
            {
                return new MapViewerViewModel(node, map?.Piece ?? MapPiece.Read(bytes.Span), bytes.Length,
                    ViewOptions, map?.Textures, map?.SpawnModels, map?.PickupNames);
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the map piece: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && VehicleTable.IsVehicleTableName(node.Name))
        {
            try
            {
                return new VehicleTableViewerViewModel(node, VehicleTable.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the vehicle table: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && EnemyTypeFile.IsEnemyTypeName(node.Name))
        {
            try
            {
                return new EnemyTypeViewerViewModel(node, EnemyTypeFile.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the enemy type file: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File && DemoRecording.IsDemoName(node.Name))
        {
            try
            {
                return new DemoViewerViewModel(node, DemoRecording.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the demo: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && WorldGrid.IsWorldGridName(node.Name))
        {
            try
            {
                var grid = WorldGrid.Read(bytes.Span);
                var files = _image;
                return new WorldGridViewerViewModel(node, grid, () => new CityViewerViewModel(() =>
                {
                    if (files is null)
                        return (null, "No disc image is open.");
                    var exe = (_exeData ??= ReadExeData(files)).Exe;
                    var model = CityModel.Open(files, node.Path, grid, exe, out var reason);
                    return (model, reason);
                }, ViewOptions), () =>
                {
                    if (files is null)
                        return new MessageViewerViewModel(node.Path, "No disc image is open.");
                    var exe = (_exeData ??= ReadExeData(files)).Exe;
                    var pages = CityModel.ReadTexturePages(files, node.Path, exe);
                    return pages.Pages.Count == 0
                        ? new MessageViewerViewModel(node.Path, "No tile pages were found for this district.")
                        : new TexturePageViewerViewModel(node.Path, pages);
                });
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the world grid: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && TintTable.IsTintName(node.Name))
        {
            try
            {
                return new TintViewerViewModel(node, TintTable.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the tint table: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.File or NodeKind.McdSubFile && LevelDescriptors.IsLevelForm(bytes.Span))
        {
            try
            {
                return new LevelViewerViewModel(node, LevelDescriptors.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the level descriptors: {exception.Message}");
            }
        }
        if (node.Kind is NodeKind.McdSubFile && ClueFile.IsClueName(node.Name))
        {
            try
            {
                return new ClueViewerViewModel(node, ClueFile.Read(bytes.Span));
            }
            catch (InvalidDataException exception)
            {
                return new MessageViewerViewModel(node.Path, $"Cannot read the clue records: {exception.Message}");
            }
        }
        return new HexViewerViewModel(node, bytes);
    }

    /// <summary>Textures of a model form (null for anything else). Runs on a worker thread; failures only mean "no textures".</summary>
    private ModelTextureSet? LoadModelTextures(IGameFiles files, TreeNodeViewModel node, ReadOnlyMemory<byte> bytes)
    {
        if (node.Kind is not (NodeKind.File or NodeKind.McdSubFile) || !ModelForm.IsModelForm(bytes.Span))
            return null;
        try
        {
            var (flags, note, sine, _) = _exeData ??= ReadExeData(files);
            return ModelTextureLoader.Load(files, node.Path, ModelForm.Read(bytes.Span), flags, note, sine,
                () => _discTextureForms ??= ModelTextureLoader.ScanDisc(files));
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private sealed record MapViewerAssets(MapPiece Piece, MapTextureSet? Textures,
        IReadOnlyDictionary<string, MapSpawnModels>? SpawnModels, LocalisedText? PickupNames);

    /// <summary>Reads the map and its optional assets on the worker thread.</summary>
    private MapViewerAssets? LoadMapAssets(IGameFiles files, TreeNodeViewModel node, ReadOnlyMemory<byte> bytes)
    {
        if (node.Kind is not (NodeKind.File or NodeKind.McdSubFile) || !MapPiece.IsMapForm(bytes.Span))
            return null;
        MapPiece piece;
        try
        {
            piece = MapPiece.Read(bytes.Span);
        }
        catch (InvalidDataException)
        {
            return null;
        }

        var (_, note, _, exe) = _exeData ??= ReadExeData(files);
        MapTextureSet? textures = null;
        try
        {
            textures = MapTextureLoader.Load(files, node.Path, piece, exe, note);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
        }
        IReadOnlyDictionary<string, MapSpawnModels>? models = null;
        try
        {
            models = MapSpawnModelLoader.Load(files, node.Path, piece, textures, exe,
                () => _discTextureForms ??= ModelTextureLoader.ScanDisc(files));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
        }
        var pickupNames = piece.Pickups > 0 ? PickupDescription.LoadNames(files, exe) : null;
        return new MapViewerAssets(piece, textures, models, pickupNames);
    }

    /// <summary>
    /// What the model viewer takes from the disc's EXE: the uv flags of the render command table (without them triangles and mirrored
    /// quads are drawn with flags 0) and the sine table (without it poses use a computed one that differs in 41 of 4096 entries).
    /// </summary>
    private static (IReadOnlyList<int>? Flags, string? Note, SineTable? Sine, ExeInfo? Exe) ReadExeData(IGameFiles files)
    {
        var path = files.EnumeratePaths().FirstOrDefault(p => !p.Contains('/') && p.StartsWith("SLUS_", StringComparison.OrdinalIgnoreCase));
        if (path is null)
            return (null, "no SLUS_* executable on the disc: uv flags (triangle rotation, mirrored quads) assumed 0, sine table computed", null, null);
        try
        {
            var exe = ExeInfo.Parse(files.ReadAll(path).Span);
            return (ModelTextureLoader.UvFlagsOf(exe), null, exe.SineTable, exe);
        }
        catch (InvalidDataException exception)
        {
            return (null, $"{exception.Message} Uv flags assumed 0, sine table computed.", null, null);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        CloseImage();
    }
}
