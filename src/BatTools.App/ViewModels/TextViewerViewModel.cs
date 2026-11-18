using BatTools.Formats.Text;

namespace BatTools.App.ViewModels;

/// <summary>Viewer for localisation text: one row per string. Bytes outside printable ASCII are glyph numbers shown as <c>&lt;XX&gt;</c>.</summary>
public sealed class TextViewerViewModel : ViewerViewModel
{
    public TextViewerViewModel(TreeNodeViewModel node, LocalisedText text)
    {
        Title = node.Path;
        Summary = $"Localised text · language {text.Language}, kind '{text.Kind}' · {text.Strings.Count} strings";
        Note = "Bytes are glyph numbers of the game font (no encoding table): ASCII is shown as it is, other bytes as <XX>.";
        Rows = text.Strings.Select((s, i) => $"{i,-4} {LocalisedText.Display(s)}").ToList();
    }

    public string Title { get; }
    public string Summary { get; }
    public string Note { get; }
    public IReadOnlyList<string> Rows { get; }
}
