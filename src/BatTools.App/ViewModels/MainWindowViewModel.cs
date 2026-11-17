using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _title = "Bat Tools";
}
