using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using BatTools.Rendering;

namespace BatTools.App.Views;

/// <summary>
/// An invisible layer over a GL view that takes its input (the GL control draws no Avalonia content, so Avalonia does not hit-test
/// it). Two modes, chosen by <see cref="FlyMode"/>:
/// <list type="bullet">
/// <item><b>Orbit</b> (see <see cref="OrbitDrag"/>): left drag turns the model, middle drag moves it, the wheel zooms without a limit;
/// the values are bound two-way to the view model like those of the bitmap view.</item>
/// <item><b>Fly</b>: the <see cref="Fly"/> camera is moved with W A S D or the arrow keys, Q / E (or Page Down / Page Up) down and up,
/// Shift for four times the speed; left or right drag looks around; the wheel moves forward and back. Keys go to the focused element,
/// so a click on the view gives it the focus.</item>
/// </list>
/// Every change of the fly camera bumps <see cref="CameraStamp"/> so that the view redraws.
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

    public static readonly StyledProperty<bool> FlyModeProperty =
        AvaloniaProperty.Register<OrbitSurface, bool>(nameof(FlyMode));

    public static readonly StyledProperty<FlyCamera?> FlyProperty =
        AvaloniaProperty.Register<OrbitSurface, FlyCamera?>(nameof(Fly));

    public static readonly StyledProperty<int> CameraStampProperty =
        AvaloniaProperty.Register<OrbitSurface, int>(nameof(CameraStamp), defaultBindingMode: BindingMode.TwoWay);

    /// <summary>Degrees of turn per pixel of mouse movement when looking around.</summary>
    private const float LookDegreesPerPixel = 0.2f;

    /// <summary>The wheel moves the camera by this many seconds of flight per notch.</summary>
    private const float WheelSeconds = 0.15f;

    private const float FastFactor = 4;

    private readonly OrbitDrag _drag = new();
    private readonly HashSet<Key> _keys = [];
    private DispatcherTimer? _timer;
    private long _lastTick;
    private Point? _lookFrom;

    public OrbitSurface()
    {
        Focusable = true;
        // A key released while the focus is elsewhere would never be seen, so the camera would run on.
        LostFocus += (_, _) => ReleaseKeys();
    }

    public double Yaw { get => GetValue(YawProperty); set => SetValue(YawProperty, value); }
    public double Pitch { get => GetValue(PitchProperty); set => SetValue(PitchProperty, value); }
    public double ViewZoom { get => GetValue(ViewZoomProperty); set => SetValue(ViewZoomProperty, value); }
    public double PanX { get => GetValue(PanXProperty); set => SetValue(PanXProperty, value); }
    public double PanY { get => GetValue(PanYProperty); set => SetValue(PanYProperty, value); }

    /// <summary>Fly camera input instead of orbit input.</summary>
    public bool FlyMode { get => GetValue(FlyModeProperty); set => SetValue(FlyModeProperty, value); }

    /// <summary>The camera that is moved (owned by the view model; mutated in place).</summary>
    public FlyCamera? Fly { get => GetValue(FlyProperty); set => SetValue(FlyProperty, value); }

    /// <summary>Counts the changes of the fly camera.</summary>
    public int CameraStamp { get => GetValue(CameraStampProperty); set => SetValue(CameraStampProperty, value); }

    private bool Flying => FlyMode && Fly is not null;

    public override void Render(DrawingContext context) =>
        // Transparent, but drawn: a control without any drawing is skipped by hit testing.
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FlyModeProperty && !FlyMode)
            ReleaseKeys();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus(NavigationMethod.Pointer); // the keys of the fly camera go to the focused element
        if (!Flying)
        {
            _drag.Begin(this, e);
            return;
        }
        var properties = e.GetCurrentPoint(this).Properties;
        if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed)
            return;
        _lookFrom = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_lookFrom is { } from && Fly is { } fly)
        {
            var now = e.GetPosition(this);
            // Like a first person view: the view follows the mouse (to the right = look right, down = look down).
            fly.Look((float)(now.X - from.X) * LookDegreesPerPixel, -(float)(now.Y - from.Y) * LookDegreesPerPixel);
            _lookFrom = now;
            CameraStamp++;
            return;
        }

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
        if (_lookFrom is not null)
        {
            _lookFrom = null;
            e.Pointer.Capture(null);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (Fly is { } fly && FlyMode)
        {
            var fast = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? FastFactor : 1;
            fly.Move(1, 0, 0, (float)e.Delta.Y * fly.Speed * WheelSeconds * fast);
            CameraStamp++;
        }
        else
        {
            ViewZoom = OrbitDrag.Wheel(ViewZoom, e, OrbitDrag.MinGlZoom, OrbitDrag.MaxGlZoom);
        }
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!Flying || !IsFlyKey(e.Key))
            return;
        _keys.Add(e.Key);
        if (IsMoveKey(e.Key))
            StartTimer();
        e.Handled = true; // also keeps the arrow keys from moving the focus to another control
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_keys.Remove(e.Key))
            e.Handled = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        ReleaseKeys();
    }

    private static bool IsMoveKey(Key key) => key is
        Key.W or Key.A or Key.S or Key.D or Key.Q or Key.E or Key.Up or Key.Down or Key.Left or Key.Right or Key.PageUp or Key.PageDown or Key.Space;

    private static bool IsFlyKey(Key key) => IsMoveKey(key) || key is Key.LeftShift or Key.RightShift;

    private void StartTimer()
    {
        if (_timer is not null)
            return;
        _lastTick = System.Diagnostics.Stopwatch.GetTimestamp();
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(8), DispatcherPriority.Render, (_, _) => Tick());
        _timer.Start();
    }

    private void ReleaseKeys()
    {
        _keys.Clear();
        _timer?.Stop();
        _timer = null;
    }

    private void Tick()
    {
        if (Fly is not { } fly || !FlyMode)
        {
            ReleaseKeys();
            return;
        }
        float forward = Axis(Key.W, Key.Up, Key.S, Key.Down);
        float right = Axis(Key.D, Key.Right, Key.A, Key.Left);
        float up = (_keys.Contains(Key.E) || _keys.Contains(Key.PageUp) || _keys.Contains(Key.Space) ? 1 : 0) -
                   (_keys.Contains(Key.Q) || _keys.Contains(Key.PageDown) ? 1 : 0);

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        // A long gap (a stalled frame) must not throw the camera across the scene.
        var seconds = Math.Min(0.1, System.Diagnostics.Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds);
        _lastTick = now;
        if (forward == 0 && right == 0 && up == 0)
            return;

        var fast = _keys.Contains(Key.LeftShift) || _keys.Contains(Key.RightShift) ? FastFactor : 1;
        fly.Move(forward, right, up, fly.Speed * fast * (float)seconds);
        CameraStamp++;
    }

    private float Axis(Key positive, Key positiveAlt, Key negative, Key negativeAlt) =>
        (_keys.Contains(positive) || _keys.Contains(positiveAlt) ? 1 : 0) - (_keys.Contains(negative) || _keys.Contains(negativeAlt) ? 1 : 0);
}
