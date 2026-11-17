using Avalonia.Data.Converters;
using Avalonia.Media;
using BatTools.App.ViewModels;

namespace BatTools.App.Views;

/// <summary>Icon and accent colour of a tree node by its <see cref="NodeKind"/> (20x20 glyphs, filled).</summary>
public static class NodeKindConverters
{
    private static readonly Dictionary<NodeKind, (Geometry Icon, IBrush Brush)> Styles = new()
    {
        [NodeKind.Folder] = (Geometry.Parse("M2,4 H8 L10,6 H18 V16 H2 Z"), Brush(0xE0B050)),
        [NodeKind.File] = (Geometry.Parse("F1 M4,2 H12 L16,6 V18 H4 Z M12,3 V6 H15"), Brush(0x9AA4B0)),
        [NodeKind.McdArchive] = (Geometry.Parse("F1 M2,3 H18 V8 H2 Z M3,9 H17 V17 H3 Z M7.5,11 H12.5 V12.5 H7.5 Z"), Brush(0xC08850)),
        [NodeKind.McdSubFile] = (Geometry.Parse("F1 M4,2 H12 L16,6 V18 H4 Z M12,3 V6 H15"), Brush(0x7FA8D8)),
        [NodeKind.IffForm] = (Geometry.Parse("F1 M3,3 H17 V17 H3 Z M5,5 V9 H15 V5 Z M5,11 V15 H15 V11 Z"), Brush(0x8FC0A0)),
        [NodeKind.IffChunk] = (Geometry.Parse("M6,6 H14 V14 H6 Z"), Brush(0x8FC0A0)),
        [NodeKind.AssetGroup] = (Geometry.Parse("M2,2 H9 V9 H2 Z M11,2 H18 V9 H11 Z M2,11 H9 V18 H2 Z M11,11 H18 V18 H11 Z"), Brush(0xB090E0)),
        [NodeKind.Error] = (Geometry.Parse("F1 M10,2 L19,18 H1 Z M9.2,7 H10.8 V12.5 H9.2 Z M9.2,14 H10.8 V15.6 H9.2 Z"), Brush(0xE06060)),
    };

    public static readonly IValueConverter Icon =
        new FuncValueConverter<NodeKind, Geometry?>(kind => Styles.TryGetValue(kind, out var s) ? s.Icon : null);

    public static readonly IValueConverter Accent =
        new FuncValueConverter<NodeKind, IBrush?>(kind => Styles.TryGetValue(kind, out var s) ? s.Brush : null);

    private static IBrush Brush(uint rgb) => new SolidColorBrush(Color.FromUInt32(0xFF000000 | rgb));
}
