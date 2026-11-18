using BatTools.Formats.Clues;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for <c>CLU1..3</c>: a table per record kind (events, groups, positions), chosen in a combo box.</summary>
public sealed partial class ClueViewerViewModel : ViewerViewModel
{
    private const string Events = "Events";
    private const string Groups = "Groups";
    private const string Positions = "Positions";

    private readonly ClueFile _file;

    public ClueViewerViewModel(TreeNodeViewModel node, ClueFile file)
    {
        _file = file;
        Title = node.Path;
        Summary = $"Clue records · {file.OfKind(ClueRecordKind.Event).Count()} events · " +
                  $"{file.OfKind(ClueRecordKind.Group).Count()} groups · {file.OfKind(ClueRecordKind.Position).Count()} positions";
        _rows = BuildRows();
        _columnHeader = HeaderFor(_mode);
    }

    public string Title { get; }
    public string Summary { get; }
    public static IReadOnlyList<string> Modes { get; } = [Events, Groups, Positions];

    [ObservableProperty]
    private string _mode = Events;

    [ObservableProperty]
    private string _columnHeader;

    [ObservableProperty]
    private IReadOnlyList<string> _rows;

    partial void OnModeChanged(string value)
    {
        ColumnHeader = HeaderFor(value);
        Rows = BuildRows();
    }

    private static string HeaderFor(string mode) => mode switch
    {
        Groups => "idx   f00  members        flags",
        Positions => "idx   x    y    w",
        _ => "idx  flags  left  mode right kind sub sel b04 grp  lArg lTtl rArg rTtl b0A b0B cond hi",
    };

    private IReadOnlyList<string> BuildRows() => Mode switch
    {
        Groups => _file.OfKind(ClueRecordKind.Group).Select(FormatGroup).ToList(),
        Positions => _file.OfKind(ClueRecordKind.Position).Select(FormatPosition).ToList(),
        _ => _file.OfKind(ClueRecordKind.Event).Select(FormatEvent).ToList(),
    };

    private static string PageName(int page, bool left) => (left, page) switch
    {
        (_, 0) => "-",
        (true, 2) or (false, 2) => "model",
        (true, 5) => "sound",
        (true, 7) => "photo",
        (false, 6) => "map",
        _ => $"?{page}",
    };

    private static string FormatEvent(ClueRecord r) =>
        $"{r.Index,-4} {r.EventFlags:X4}   {PageName(r.LeftPage, true),-5} {r.Mode,4}  {PageName(r.RightPage, false),-5} {r.EventKind,4} " +
        $"{r.Sub:X2}  {r.Sel:X2}  {r.B04:X2}  {r.Group:X2}   {r.LeftArg:X2}   {r.LeftTitle:X2}   {r.RightArg:X2}   {r.RightTitle:X2}   " +
        $"{r.B0A:X2}  {r.B0B:X2}  {r.Cond:X2}   {r.Hi:X2}";

    private static string FormatGroup(ClueRecord r) =>
        $"{r.Index,-4}  {r.GroupData:X4}  {string.Join(" ", r.Members.Select(m => m.ToString("X2")))}   {r.GroupFlags:X4}";

    private static string FormatPosition(ClueRecord r) => $"{r.Index,-4}  {r.X,3}  {r.Y,3}  {r.W}";
}
