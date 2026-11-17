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

            // Optional: a disc image path on the command line is opened at start.
            if (desktop.Args is [var imagePath, ..])
                _ = viewModel.OpenImageAsync(imagePath);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
