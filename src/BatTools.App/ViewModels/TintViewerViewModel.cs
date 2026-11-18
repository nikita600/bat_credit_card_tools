using Avalonia.Media;
using BatTools.Formats.World;

namespace BatTools.App.ViewModels;

/// <summary>One swatch: a colour factor drawn as the RGB colour it holds (0x80 is neutral, so 0x80,0x80,0x80 shows as grey).</summary>
public sealed record TintItem(int Index, TintColour Colour)
{
    public string Title => $"{Index,2}";
    public string Detail => $"{Colour.R:X2} {Colour.G:X2} {Colour.B:X2} {Colour.Pad:X2}" +
                            (Index >= TintTable.ReachableEntries ? "  (not reachable by a cell word)" : "");
    public IBrush Brush { get; } = new SolidColorBrush(Color.FromRgb(Colour.R, Colour.G, Colour.B));
}

/// <summary>Viewer for <c>TINT</c>: the 32 colour factors of a district archive as swatches with their bytes.</summary>
public sealed class TintViewerViewModel : ViewerViewModel
{
    public TintViewerViewModel(TreeNodeViewModel node, TintTable table)
    {
        Title = node.Path;
        Summary = $"Piece colour table · {TintTable.EntryCount} entries of {TintTable.EntrySize} bytes {{r, g, b, 0}} · " +
                  "0x80 is neutral, the swatch shows the raw value";
        Items = table.Colours.Select((c, i) => new TintItem(i, c)).ToList();
    }

    public string Title { get; }
    public string Summary { get; }
    public IReadOnlyList<TintItem> Items { get; }
}
