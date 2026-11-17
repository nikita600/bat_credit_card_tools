using System.Collections;
using System.Collections.Specialized;
using System.Text;

namespace BatTools.App.ViewModels;

/// <summary>Base for everything shown in the content pane. Each type gets a view through a data template.</summary>
public abstract class ViewerViewModel : CommunityToolkit.Mvvm.ComponentModel.ObservableObject;

/// <summary>A message instead of content: nothing open, a folder, an error.</summary>
public sealed class MessageViewerViewModel(string title, string message) : ViewerViewModel
{
    public string Title { get; } = title;
    public string Message { get; } = message;
}

/// <summary>Fallback viewer: hex dump of the node bytes, 16 bytes per line.</summary>
public sealed class HexViewerViewModel : ViewerViewModel
{
    public HexViewerViewModel(TreeNodeViewModel node, ReadOnlyMemory<byte> bytes)
    {
        Title = node.Path;
        Kind = node.Kind.ToString();
        SizeText = $"{bytes.Length} bytes (0x{bytes.Length:X})";
        Note = node.Note ?? "";
        Lines = new HexLines(bytes);
    }

    public string Title { get; }
    public string Kind { get; }
    public string SizeText { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public string ColumnHeader => HexLines.ColumnHeader;

    /// <summary>Virtual list: lines are formatted only when the list box asks for them.</summary>
    public HexLines Lines { get; }
}

/// <summary>
/// Read-only list of hex dump lines generated on demand, so multi-megabyte files stay cheap.
/// Implements the non-generic <see cref="IList"/> so Avalonia can virtualise it by index.
/// </summary>
public sealed class HexLines(ReadOnlyMemory<byte> bytes) : IReadOnlyList<string>, IList, INotifyCollectionChanged
{
    public const int BytesPerLine = 16;

    public static string ColumnHeader { get; } =
        "Offset    " + string.Join(" ", Enumerable.Range(0, 8).Select(i => i.ToString("X2"))) + "  " +
        string.Join(" ", Enumerable.Range(8, 8).Select(i => i.ToString("X2"))) + "  ASCII";

    public int Count { get; } = (bytes.Length + BytesPerLine - 1) / BytesPerLine;

    public string this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            var offset = index * BytesPerLine;
            var line = bytes.Span.Slice(offset, Math.Min(BytesPerLine, bytes.Length - offset));
            var text = new StringBuilder(80);
            text.Append(offset.ToString("X8")).Append("  ");
            for (var i = 0; i < BytesPerLine; i++)
            {
                if (i == 8)
                    text.Append(' ');
                text.Append(i < line.Length ? line[i].ToString("X2") : "  ").Append(' ');
            }
            text.Append(' ');
            foreach (var b in line)
                text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            return text.ToString();
        }
    }

    public IEnumerator<string> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    // The list never changes; the event exists so the items control does not wrap the source in a copy.
    event NotifyCollectionChangedEventHandler? INotifyCollectionChanged.CollectionChanged { add { } remove { } }

    object? IList.this[int index] { get => this[index]; set => throw new NotSupportedException(); }
    bool IList.IsFixedSize => true;
    bool IList.IsReadOnly => true;
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => this;
    int IList.Add(object? value) => throw new NotSupportedException();
    void IList.Clear() => throw new NotSupportedException();
    bool IList.Contains(object? value) => value is string s && IndexOf(s) >= 0;
    int IList.IndexOf(object? value) => value is string s ? IndexOf(s) : -1;
    void IList.Insert(int index, object? value) => throw new NotSupportedException();
    void IList.Remove(object? value) => throw new NotSupportedException();
    void IList.RemoveAt(int index) => throw new NotSupportedException();
    void ICollection.CopyTo(Array array, int index)
    {
        for (var i = 0; i < Count; i++)
            array.SetValue(this[i], index + i);
    }

    // Lines start with their offset, so a line can be found without scanning.
    private int IndexOf(string line)
    {
        if (line.Length < 8 || !int.TryParse(line.AsSpan(0, 8), System.Globalization.NumberStyles.HexNumber, null, out var offset))
            return -1;
        var index = offset / BytesPerLine;
        return index < Count && this[index] == line ? index : -1;
    }
}
