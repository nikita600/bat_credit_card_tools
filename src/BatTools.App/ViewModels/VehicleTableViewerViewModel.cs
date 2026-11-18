using BatTools.Formats.Vehicles;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for the vehicle table <c>VCFG</c>: one monospace row per record, every field of the document.</summary>
public sealed class VehicleTableViewerViewModel : ViewerViewModel
{
    public const string Header =
        "#   f00      f04      f08  f0A  f0C  model speedA speedB f14  f16  f18  f1A  f1C";

    public VehicleTableViewerViewModel(TreeNodeViewModel node, VehicleTable table)
    {
        Title = node.Path;
        Summary = $"Vehicle table · {table.Records.Count} records of {VehicleTable.RecordSize} bytes";
        Rows = table.Records.Select(Format).ToList();
    }

    public string Title { get; }
    public string Summary { get; }
    public string ColumnHeader => Header;
    public IReadOnlyList<string> Rows { get; }

    private static string Format(VehicleRecord r) =>
        $"{r.Index,-3} {r.F00:X8} {r.F04:X8} {r.F08:X4} {r.F0A:X4} {r.F0C:X4} {r.Model:X4}  {r.SpeedA,6} {r.SpeedB,6} " +
        $"{r.F14:X4} {r.F16:X4} {r.F18:X4} {r.F1A:X4} {r.F1C:X4}";
}
