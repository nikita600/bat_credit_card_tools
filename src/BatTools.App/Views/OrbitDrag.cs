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

    /// <summary>The zoom of the GL views is practically unlimited (the factor is applied to a scale in floats; 1e-3 .. 1e5 keeps that exact).</summary>
    public const double MinGlZoom = 1e-3, MaxGlZoom = 1e5;

    /// <summary>The bitmap views draw on the CPU; absurd zoom would overflow the rasteriser's integer pixel bounds.</summary>
    public const double MinBitmapZoom = 0.05, MaxBitmapZoom = 100;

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

    public static double Wheel(double zoom, PointerWheelEventArgs e, double min, double max) =>
        Math.Clamp(zoom * Math.Pow(WheelZoomStep, e.Delta.Y), min, max);
}
