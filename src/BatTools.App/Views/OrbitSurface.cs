using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace BatTools.App.Views;

/// <summary>
/// An invisible layer that takes the mouse gestures of the 3D viewers (see <see cref="OrbitDrag"/>) for a view that cannot take them
/// itself: the GL control draws no Avalonia content, so Avalonia does not hit-test it. Put it over the GL view in the same cell;
/// the values are bound two-way to the view model like those of the bitmap view.
/// </summary>
public sealed class OrbitSurface : Control
{
    public static readonly StyledProperty<double> YawProperty =
        AvaloniaProperty.Register<OrbitSurface, double>(nameof(Yaw), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PitchProperty =
        AvaloniaProperty.Register<OrbitSurface, double>(nameof(Pitch), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> ViewZoomProperty =
        AvaloniaProperty.Register<OrbitSurface, double>(nameof(ViewZoom), 1, defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanXProperty =
        AvaloniaProperty.Register<OrbitSurface, double>(nameof(PanX), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanYProperty =
        AvaloniaProperty.Register<OrbitSurface, double>(nameof(PanY), defaultBindingMode: BindingMode.TwoWay);

    private readonly OrbitDrag _drag = new();

    public double Yaw { get => GetValue(YawProperty); set => SetValue(YawProperty, value); }
    public double Pitch { get => GetValue(PitchProperty); set => SetValue(PitchProperty, value); }
    public double ViewZoom { get => GetValue(ViewZoomProperty); set => SetValue(ViewZoomProperty, value); }
    public double PanX { get => GetValue(PanXProperty); set => SetValue(PanXProperty, value); }
    public double PanY { get => GetValue(PanYProperty); set => SetValue(PanYProperty, value); }

    public override void Render(DrawingContext context) =>
        // Transparent, but drawn: a control without any drawing is skipped by hit testing.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        _drag.Begin(this, e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        double yaw = Yaw, pitch = Pitch, panX = PanX, panY = PanY;
        if (!_drag.Move(this, e, ref yaw, ref pitch, ref panX, ref panY))
            return;
        if (panX != PanX) PanX = panX;
        if (panY != PanY) PanY = panY;
        if (yaw != Yaw) Yaw = yaw;
        if (pitch != Pitch) Pitch = pitch;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _drag.End(e);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        ViewZoom = OrbitDrag.Wheel(ViewZoom, e);
        e.Handled = true;
    }
}
