using System.Text;
using BatTools.Formats.Maps;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>
/// Viewer for a map piece <c>MAP0</c>: the 64 x 64 cells seen from above (x to the right, z down), coloured by a chosen
/// byte of the cell record, and the header counts. The geometry (vertices, primitives) is not drawn yet.
/// </summary>
public sealed partial class MapViewerViewModel : ViewerViewModel
{
    private readonly MapPiece _map;

    public MapViewerViewModel(TreeNodeViewModel node, MapPiece map, int fileSize)
    {
        _map = map;
        Title = node.Path;
        Summary = $"Map piece · 64 x 64 cells of 512 units · MAP0 chunk {map.ChunkSize} bytes · file {fileSize} bytes";
        Details = Describe(map);
        _image = Render();
    }

    public string Title { get; }
    public string Summary { get; }
    public string Details { get; }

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
