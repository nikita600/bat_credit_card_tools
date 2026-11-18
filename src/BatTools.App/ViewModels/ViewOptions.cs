using CommunityToolkit.Mvvm.ComponentModel;

namespace BatTools.App.ViewModels;

/// <summary>
/// How the 3D viewers draw, set once in the View menu and shared by every model and map viewer (and every one opened later), so the
/// switches do not have to be set again for each file.
/// </summary>
public sealed partial class ViewOptions : ObservableObject
{
    /// <summary>Draw with OpenGL (off: the software rasteriser into a bitmap). Falls back to off when GL cannot start.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlyActive))]
    private bool _useOpenGl = true;

    /// <summary>Fly through the scene with a perspective camera (WASD / arrows) instead of orbiting it; GL only.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FlyActive))]
    private bool _flyMode = true;

    /// <summary>Fill the polygons (off: wireframe).</summary>
    [ObservableProperty]
    private bool _solid = true;

    /// <summary>Draw the polygon outlines.</summary>
    [ObservableProperty]
    private bool _edges;

    /// <summary>Use the sprites where there are any; the others stay flat shaded.</summary>
    [ObservableProperty]
    private bool _textured = true;

    /// <summary>Drop polygons that face away (the game's <c>NCLIP</c> test).</summary>
    [ObservableProperty]
    private bool _cullBackfaces;

    /// <summary>Also draw primitives the game never draws (handlers 0x11, 0x1A, 0x1C).</summary>
    [ObservableProperty]
    private bool _showUndrawn;

    /// <summary>The GL view could not create its context or shaders (set by the view); GL stays off from then on.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlAvailable))]
    private bool _glFailed;

    /// <summary>GL renderer and version, or why GL could not be used (set by the view).</summary>
    [ObservableProperty]
    private string _glStatus = "";

    public bool GlAvailable => !GlFailed;

    /// <summary>The fly camera is what the user steers: GL on and fly mode on.</summary>
    public bool FlyActive => UseOpenGl && FlyMode;

    partial void OnGlFailedChanged(bool value)
    {
        if (value)
            UseOpenGl = false;
    }
}
