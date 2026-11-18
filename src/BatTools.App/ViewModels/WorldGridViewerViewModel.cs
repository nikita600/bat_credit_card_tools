using BatTools.Formats.World;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for the world grid <c>CMAP</c>: the 128 x 128 cells as an image, coloured by a chosen field of the cell word.</summary>
public sealed partial class WorldGridViewerViewModel : ViewerViewModel
{
    private const uint EmptyColour = 0xFF202020;

    private readonly WorldGrid _grid;

    public WorldGridViewerViewModel(TreeNodeViewModel node, WorldGrid grid)
    {
        _grid = grid;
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
            pixels[i] = LabelColour(value);
        }
        return new PixelImage(WorldGrid.Side, WorldGrid.Side, pixels);
    }

    /// <summary>A distinct colour for a small number: hues spread by the golden angle.</summary>
    private static uint LabelColour(int value)
    {
        var hue = value * 137.508 % 360.0;
        var (r, g, b) = HsvToRgb(hue, 0.65, value == 0 ? 0.55 : 0.95);
        return 0xFF000000u | (uint)r << 16 | (uint)g << 8 | (uint)b;
    }

    private static (int R, int G, int B) HsvToRgb(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
    }
}
