using BatTools.Formats.World;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>
/// Viewer for the world grid <c>CMAP</c>: the 128 x 128 cells as an image, coloured by a chosen field of the cell word, and (second
/// tab, created when first opened) the whole district in 3D, with a separate tab for the district's tile pages.
/// </summary>
public sealed partial class WorldGridViewerViewModel : ViewerViewModel, IDisposable
{
    private const uint EmptyColour = 0xFF202020;

    private readonly WorldGrid _grid;

    private readonly Func<CityViewerViewModel> _cityFactory;
    private readonly Func<ViewerViewModel> _loadTextures;
    private bool _disposed;

    /// <param name="cityFactory">Creates the 3D city viewer; called when the tab is opened for the first time.</param>
    public WorldGridViewerViewModel(TreeNodeViewModel node, WorldGrid grid, Func<CityViewerViewModel> cityFactory,
        Func<ViewerViewModel> loadTextures)
    {
        _grid = grid;
        _cityFactory = cityFactory;
        _loadTextures = loadTextures;
        Title = node.Path;
        var pieces = Enumerable.Range(0, WorldGrid.CellCount).Where(grid.HasPiece).ToList();
        var distinct = pieces.Select(i => WorldGrid.TileId(grid.Words[i])).Distinct().Count();
        var groups = string.Join(", ", pieces.Select(i => WorldGrid.Group(grid.Words[i])).Distinct().Order());
        Summary = $"World grid {WorldGrid.Side} x {WorldGrid.Side} · {pieces.Count} cells with a piece · " +
                  $"{distinct} distinct tile ids · groups {(groups.Length == 0 ? "-" : groups)}";
        _image = Render();
    }

    public string Title { get; }
    public string Summary { get; }
    public static IReadOnlyList<string> Modes { get; } = ["Tile group", "Tint index", "Minimap symbol", "Side mask"];
    public static IReadOnlyList<int> Zooms { get; } = [1, 2, 4, 6];

    /// <summary>The 3D city, null until its tab was opened (reading all tile pages takes a moment).</summary>
    [ObservableProperty]
    private CityViewerViewModel? _city;

    [ObservableProperty]
    private ViewerViewModel? _textures;

    [ObservableProperty]
    private int _selectedTab;

    partial void OnSelectedTabChanged(int value)
    {
        if (value == 1)
            City ??= _cityFactory();
        if (value == 2 && Textures is null)
            _ = LoadTexturesAsync();
    }

    private async Task LoadTexturesAsync()
    {
        Textures = new MessageViewerViewModel(Title, "Reading the district tile pages…");
        ViewerViewModel result;
        try
        {
            result = await Task.Run(_loadTextures);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ObjectDisposedException)
        {
            result = new MessageViewerViewModel(Title, $"Cannot read the district textures: {ex.Message}");
        }
        if (!_disposed)
            Textures = result;
    }

    public void Dispose()
    {
        _disposed = true;
        City?.Dispose();
    }

    [ObservableProperty]
    private string _mode = Modes[0];

    [ObservableProperty]
    private int _zoom = 4;

    [ObservableProperty]
    private PixelImage _image;

    partial void OnModeChanged(string value) => Image = Render();

    public string Legend => "Dark cells have no piece. Colours are only distinct labels of the field values.";

    private PixelImage Render()
    {
        var pixels = new uint[WorldGrid.CellCount];
        for (var i = 0; i < pixels.Length; i++)
        {
            if (!_grid.HasPiece(i))
            {
                pixels[i] = EmptyColour;
                continue;
            }
            var word = _grid.Words[i];
            var value = Mode switch
            {
                "Tint index" => WorldGrid.ColourIndex(word),
                "Minimap symbol" => WorldGrid.MinimapSymbol(word),
                "Side mask" => WorldGrid.SideMask(word),
                _ => WorldGrid.Group(word),
            };
            pixels[i] = LabelColours.Colour(value);
        }
        return new PixelImage(WorldGrid.Side, WorldGrid.Side, pixels);
    }
}
