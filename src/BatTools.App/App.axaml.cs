using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BatTools.App.ViewModels;
using BatTools.App.Views;

namespace BatTools.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var viewModel = new MainWindowViewModel(window);
            window.DataContext = viewModel;
            desktop.MainWindow = window;

            // An explicit command-line image takes precedence over the saved session.
            if (desktop.Args is [var imagePath, ..])
                _ = viewModel.OpenImageAsync(imagePath);
            else
                _ = viewModel.RestoreLastFileAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
