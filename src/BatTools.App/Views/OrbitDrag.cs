using Avalonia;
using Avalonia.Input;

namespace BatTools.App.Views;

/// <summary>
/// The mouse gestures of the 3D viewers, shared by the bitmap view and the GL view: left drag turns the model, middle drag moves
/// it, the wheel zooms.
/// </summary>
internal sealed class OrbitDrag
{
    private const double DegreesPerPixel = 0.5;
    private const double WheelZoomStep = 1.1;
    private const double MinViewZoom = 0.25, MaxViewZoom = 4;

    private Point? _from;
    private bool _panning;

    /// <summary>Starts a drag on a left or middle button press and captures the pointer; false for any other press.</summary>
    public bool Begin(InputElement owner, PointerPressedEventArgs e)
    {
        var properties = e.GetCurrentPoint(owner).Properties;
        if (!properties.IsLeftButtonPressed && !properties.IsMiddleButtonPressed)
            return false;
        _panning = properties.IsMiddleButtonPressed;
        _from = e.GetPosition(owner);
        e.Pointer.Capture(owner);
        e.Handled = true;
        return true;
    }

    /// <summary>Applies the movement since the last event to the view values; false when no drag is going on.</summary>
    public bool Move(InputElement owner, PointerEventArgs e, ref double yaw, ref double pitch, ref double panX, ref double panY)
    {
        if (_from is not { } from)
            return false;
        var now = e.GetPosition(owner);
        if (_panning)
        {
            panX += now.X - from.X;
            panY += now.Y - from.Y;
        }
        else
        {
            var turned = yaw + (now.X - from.X) * DegreesPerPixel;
            yaw = turned - Math.Floor((turned + 180) / 360) * 360; // wrap into [-180, 180)
            pitch = Math.Clamp(pitch + (now.Y - from.Y) * DegreesPerPixel, -90, 90);
        }
        _from = now;
        return true;
    }

    public void End(PointerReleasedEventArgs e)
    {
        if (_from is null)
            return;
        _from = null;
        e.Pointer.Capture(null);
    }

    public static double Wheel(double zoom, PointerWheelEventArgs e) =>
        Math.Clamp(zoom * Math.Pow(WheelZoomStep, e.Delta.Y), MinViewZoom, MaxViewZoom);
}
