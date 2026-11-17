using Avalonia.Controls;
using Avalonia.Platform.Storage;
using BatTools.App.Services;

namespace BatTools.App.Views;

public partial class MainWindow : Window, IWindowServices
{
    private static readonly FilePickerFileType DiscImages = new("Disc image (*.cue, *.bin, *.iso)")
    {
        Patterns = ["*.cue", "*.bin", "*.iso"],
    };

    public MainWindow() => InitializeComponent();

    public async Task<string?> PickDiscImageAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open disc image",
            AllowMultiple = false,
            FileTypeFilter = [DiscImages, FilePickerFileTypes.All],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    public Task ShowAboutAsync() => new AboutWindow().ShowDialog(this);

    public void Exit() => Close();

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}
