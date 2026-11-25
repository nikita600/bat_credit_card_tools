namespace BatTools.App.ViewModels;

/// <summary>What a tree node stands for; viewers are chosen by it.</summary>
public enum NodeKind
{
    Folder,
    File,
    McdArchive,
    McdSubFile,
    IffForm,
    IffChunk,

    /// <summary>A root of the Assets tab: all assets of one type.</summary>
    AssetGroup,
    Error,
}

/// <summary>
/// A node of the workspace tree: a folder, a file on the disc or a file nested inside another one.
/// Children and content are produced lazily: the tree asks for <see cref="Children"/> only when the node is shown,
/// and bytes are read only when the node is selected.
/// </summary>
public sealed class TreeNodeViewModel
{
    private readonly Func<IReadOnlyList<TreeNodeViewModel>>? _childrenFactory;
    private readonly Func<ReadOnlyMemory<byte>>? _contentLoader;
    private IReadOnlyList<TreeNodeViewModel>? _children;

    public bool IsExpanded { get; set; }

    public string Name { get; }
    public string Path { get; }
    public NodeKind Kind { get; }

    /// <summary>Size in bytes, when known without reading the node.</summary>
    public long? Length { get; }

    /// <summary>Extra line for the viewer header, for example the offset inside the parent.</summary>
    public string? Note { get; }

    /// <summary>Short context shown next to the name, for example the archive an asset lives in.</summary>
    public string Location { get; }

    public TreeNodeViewModel(
        string name,
        string path,
        NodeKind kind,
        long? length = null,
        string? note = null,
        Func<ReadOnlyMemory<byte>>? content = null,
        Func<IReadOnlyList<TreeNodeViewModel>>? children = null,
        string? location = null)
    {
        Location = location ?? "";
        Name = name;
        Path = path;
        Kind = kind;
        Length = length;
        Note = note;
        _contentLoader = content;
        _childrenFactory = children;
    }

    public string Detail => Length is { } length ? FormatSize(length) : "";

    public bool HasLocation => Location.Length > 0;

    public bool HasContent => _contentLoader is not null;

    public IReadOnlyList<TreeNodeViewModel> Children => _children ??= BuildChildren();

    public ReadOnlyMemory<byte> ReadContent() =>
        _contentLoader?.Invoke() ?? throw new InvalidOperationException($"'{Path}' has no content.");

    public static TreeNodeViewModel Error(string path, Exception exception) =>
        new($"error: {exception.Message}", path, NodeKind.Error, note: exception.ToString());

    private IReadOnlyList<TreeNodeViewModel> BuildChildren()
    {
        if (_childrenFactory is null)
            return [];
        try
        {
            return _childrenFactory();
        }
        catch (Exception exception)
        {
            return [Error(Path, exception)];
        }
    }

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.#} MB",
    };
}
