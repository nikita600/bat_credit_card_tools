namespace BatTools.App.Services;

/// <summary>What the main view model needs from the window: dialogs and closing. Keeps the view model free of Avalonia types.</summary>
public interface IWindowServices
{
    /// <summary>Asks for a disc image (.cue / .bin / .iso); null when cancelled.</summary>
    Task<string?> PickDiscImageAsync();

    Task ShowAboutAsync();

    void Exit();
}
