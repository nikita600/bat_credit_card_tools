using BatTools.Formats.Demos;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for <c>DEMOn.BIN</c>: one row per entry with the pad word, the hold time and the frame it starts at.</summary>
public sealed class DemoViewerViewModel : ViewerViewModel
{
    public const string Header = "#     buttons  frames  starts at frame";

    public DemoViewerViewModel(TreeNodeViewModel node, DemoRecording demo)
    {
        Title = node.Path;
        Summary = $"Recorded pad input · {demo.UsedEntries} of {DemoRecording.EntryCount} entries used · {demo.TotalFrames} frames";
        var rows = new List<string>(demo.Entries.Count);
        var frame = 0;
        for (var i = 0; i < demo.Entries.Count; i++)
        {
            var entry = demo.Entries[i];
            var start = entry.Count == 0 ? "" : frame.ToString();
            rows.Add($"{i,-5} 0x{entry.Buttons:X4}  {entry.Count,6}  {start}");
            frame += entry.Count;
        }
        Rows = rows;
    }

    public string Title { get; }
    public string Summary { get; }
    public string ColumnHeader => Header;
    public IReadOnlyList<string> Rows { get; }
}
