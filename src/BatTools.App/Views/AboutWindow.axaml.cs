using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace BatTools.App.Views;

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {version?.ToString(3) ?? "?"} · .NET {Environment.Version} · Avalonia";
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
