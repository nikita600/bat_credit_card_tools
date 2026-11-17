using System.Collections.ObjectModel;
using BatTools.App.Services;
using BatTools.Formats.Disc;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BatTools.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private const string AppTitle = "Bat Tools";

    private static readonly ViewerViewModel NothingOpen =
        new MessageViewerViewModel("No disc image", "File → Open BIN/CUE… (Ctrl+O) to browse the files of your own disc.");

    private readonly IWindowServices _window;
    private DiscImageFiles? _image;
    private int _selectionVersion;

    public MainWindowViewModel(IWindowServices window) => _window = window;

    public ObservableCollection<TreeNodeViewModel> Roots { get; } = [];

    [ObservableProperty]
    private string _title = AppTitle;

    [ObservableProperty]
    private string _status = "Ready";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CloseImageCommand))]
    private bool _isImageOpen;

    [ObservableProperty]
    private TreeNodeViewModel? _selectedNode;

    [ObservableProperty]
    private ViewerViewModel _viewer = NothingOpen;

    [RelayCommand]
    private async Task OpenAsync()
    {
        var path = await _window.PickDiscImageAsync();
        if (path is null)
            return;
        await OpenImageAsync(path);
    }

    public async Task OpenImageAsync(string path)
    {
        CloseImage();
        Status = $"Opening {path}…";
        try
        {
            var (image, roots) = await Task.Run(() =>
            {
                var opened = DiscImageFiles.Open(path);
                try
                {
                    return (opened, WorkspaceTreeBuilder.Build(opened));
                }
                catch
                {
                    opened.Dispose();
                    throw;
                }
            });
            _image = image;
            foreach (var node in roots)
                Roots.Add(node);
            IsImageOpen = true;
            Title = $"{AppTitle} — {Path.GetFileName(path)}";
            Status = $"{path} · volume {image.VolumeId} · {image.EnumeratePaths().Count()} files";
            Viewer = new MessageViewerViewModel(Path.GetFileName(path), "Select a file in the tree.");
        }
        catch (Exception exception)
        {
            Status = $"Failed to open {path}";
            Viewer = new MessageViewerViewModel("Cannot open the image", exception.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsImageOpen))]
    private void CloseImage()
    {
        _selectionVersion++;
        SelectedNode = null;
        Roots.Clear();
        _image?.Dispose();
        _image = null;
        IsImageOpen = false;
        Title = AppTitle;
        Status = "Ready";
        Viewer = NothingOpen;
    }

    [RelayCommand]
    private Task ShowAboutAsync() => _window.ShowAboutAsync();

    [RelayCommand]
    private void Exit() => _window.Exit();

    partial void OnSelectedNodeChanged(TreeNodeViewModel? value) => _ = ShowNodeAsync(value);

    private async Task ShowNodeAsync(TreeNodeViewModel? node)
    {
        var version = ++_selectionVersion;
        if (node is null)
            return;
        if (node.Kind == NodeKind.Error)
        {
            Viewer = new MessageViewerViewModel(node.Path, node.Note ?? node.Name);
            return;
        }
        if (!node.HasContent)
        {
            Viewer = new MessageViewerViewModel(node.Path, $"Folder, {node.Children.Count} items.");
            return;
        }

        Viewer = new MessageViewerViewModel(node.Path, "Reading…");
        try
        {
            var bytes = await Task.Run(node.ReadContent);
            if (version == _selectionVersion)
                Viewer = CreateViewer(node, bytes);
        }
        catch (Exception exception)
        {
            if (version == _selectionVersion)
                Viewer = new MessageViewerViewModel(node.Path, $"Cannot read: {exception.Message}");
        }
    }

    /// <summary>Picks the viewer for a node. Only the hex fallback exists so far; format viewers plug in here.</summary>
    private static ViewerViewModel CreateViewer(TreeNodeViewModel node, ReadOnlyMemory<byte> bytes) =>
        new HexViewerViewModel(node, bytes);

    public void Dispose() => _image?.Dispose();
}
