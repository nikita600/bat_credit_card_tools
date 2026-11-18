using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using BatTools.App.ViewModels;

namespace BatTools.App.Views;

/// <summary>
/// Draws a <see cref="PixelImage"/> scaled by an integer zoom without smoothing, over a checkerboard (so transparent
/// pixels are visible), with optional rectangle outlines and one highlighted rectangle.
/// </summary>
public sealed class PixelImageView : Control
{
    public static readonly StyledProperty<PixelImage?> ImageProperty =
        AvaloniaProperty.Register<PixelImageView, PixelImage?>(nameof(Image));

    public static readonly StyledProperty<int> ZoomProperty =
        AvaloniaProperty.Register<PixelImageView, int>(nameof(Zoom), 1);

    public static readonly StyledProperty<IReadOnlyList<OverlayRect>?> RectsProperty =
        AvaloniaProperty.Register<PixelImageView, IReadOnlyList<OverlayRect>?>(nameof(Rects));

    public static readonly StyledProperty<bool> ShowRectsProperty =
        AvaloniaProperty.Register<PixelImageView, bool>(nameof(ShowRects), true);

    public static readonly StyledProperty<OverlayRect?> HighlightProperty =
        AvaloniaProperty.Register<PixelImageView, OverlayRect?>(nameof(Highlight));

    // Optional mouse orbit: left-drag turns the model, the wheel zooms. Bound two-way to the view model.
    public static readonly StyledProperty<bool> OrbitProperty =
        AvaloniaProperty.Register<PixelImageView, bool>(nameof(Orbit));

    public static readonly StyledProperty<double> YawProperty =
        AvaloniaProperty.Register<PixelImageView, double>(nameof(Yaw), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> PitchProperty =
        AvaloniaProperty.Register<PixelImageView, double>(nameof(Pitch), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> ViewZoomProperty =
        AvaloniaProperty.Register<PixelImageView, double>(nameof(ViewZoom), 1, defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanXProperty =
        AvaloniaProperty.Register<PixelImageView, double>(nameof(PanX), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    public static readonly StyledProperty<double> PanYProperty =
        AvaloniaProperty.Register<PixelImageView, double>(nameof(PanY), defaultBindingMode: Avalonia.Data.BindingMode.TwoWay);

    private const double DegreesPerPixel = 0.5;
    private const double WheelZoomStep = 1.1;
    private const double MinViewZoom = 0.25, MaxViewZoom = 4;

    private Point? _dragFrom;
    private bool _panning;

    private static readonly IBrush CheckerLight = new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5A));
    private static readonly IBrush CheckerDark = new SolidColorBrush(Color.FromRgb(0x44, 0x44, 0x44));
    private static readonly IPen RectPen = new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0x00, 0xE0, 0xFF)), 1);
    private static readonly IPen HighlightPen = new Pen(Brushes.Yellow, 2);

    private WriteableBitmap? _bitmap;

    static PixelImageView()
    {
        AffectsMeasure<PixelImageView>(ImageProperty, ZoomProperty);
        AffectsRender<PixelImageView>(ImageProperty, ZoomProperty, RectsProperty, ShowRectsProperty, HighlightProperty);
    }

    public PixelImage? Image { get => GetValue(ImageProperty); set => SetValue(ImageProperty, value); }
    public int Zoom { get => GetValue(ZoomProperty); set => SetValue(ZoomProperty, value); }
    public IReadOnlyList<OverlayRect>? Rects { get => GetValue(RectsProperty); set => SetValue(RectsProperty, value); }
    public bool ShowRects { get => GetValue(ShowRectsProperty); set => SetValue(ShowRectsProperty, value); }
    public OverlayRect? Highlight { get => GetValue(HighlightProperty); set => SetValue(HighlightProperty, value); }

    public bool Orbit { get => GetValue(OrbitProperty); set => SetValue(OrbitProperty, value); }
    public double Yaw { get => GetValue(YawProperty); set => SetValue(YawProperty, value); }
    public double Pitch { get => GetValue(PitchProperty); set => SetValue(PitchProperty, value); }
    public double PanX { get => GetValue(PanXProperty); set => SetValue(PanXProperty, value); }
    public double PanY { get => GetValue(PanYProperty); set => SetValue(PanYProperty, value); }
    public double ViewZoom { get => GetValue(ViewZoomProperty); set => SetValue(ViewZoomProperty, value); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!Orbit)
            return;
        var properties = e.GetCurrentPoint(this).Properties;
        if (!properties.IsLeftButtonPressed && !properties.IsMiddleButtonPressed)
            return;
        _panning = properties.IsMiddleButtonPressed;
        _dragFrom = e.GetPosition(this);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragFrom is not { } from)
            return;
        var now = e.GetPosition(this);
        if (_panning)
        {
            PanX += now.X - from.X;
            PanY += now.Y - from.Y;
            _dragFrom = now;
            return;
        }
        var yaw = Yaw + (now.X - from.X) * DegreesPerPixel;
        Yaw = yaw - Math.Floor((yaw + 180) / 360) * 360; // wrap into [-180, 180)
        Pitch = Math.Clamp(Pitch + (now.Y - from.Y) * DegreesPerPixel, -90, 90);
        _dragFrom = now;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragFrom is null)
            return;
        _dragFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!Orbit)
            return;
        ViewZoom = Math.Clamp(ViewZoom * Math.Pow(WheelZoomStep, e.Delta.Y), MinViewZoom, MaxViewZoom);
        e.Handled = true;
    }

    private int Scale => Math.Max(1, Zoom);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ImageProperty)
            UpdateBitmap();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_bitmap is null)
            UpdateBitmap();
    }

    protected override Size MeasureOverride(Size availableSize) =>
        Image is { } image ? new Size(image.Width * Scale, image.Height * Scale) : default;

    public override void Render(DrawingContext context)
    {
        if (Image is not { } image || _bitmap is null)
            return;
        var scale = Scale;
        var target = new Rect(0, 0, image.Width * scale, image.Height * scale);

        const int cell = 8;
        context.FillRectangle(CheckerLight, target);
        for (var y = 0; y < target.Height; y += cell)
        for (var x = (y / cell & 1) * cell; x < target.Width; x += cell * 2)
            context.FillRectangle(CheckerDark, new Rect(x, y, Math.Min(cell, target.Width - x), Math.Min(cell, target.Height - y)));

        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            context.DrawImage(_bitmap, new Rect(0, 0, image.Width, image.Height), target);

        if (ShowRects && Rects is { } rects)
            foreach (var r in rects)
                context.DrawRectangle(null, RectPen, ToScreen(r, scale, 0.5));
        if (Highlight is { } h)
            context.DrawRectangle(null, HighlightPen, ToScreen(h, scale, 1));
    }

    private static Rect ToScreen(OverlayRect r, int scale, double inset) =>
        new(r.X * scale + inset, r.Y * scale + inset, Math.Max(0, r.Width * scale - 2 * inset), Math.Max(0, r.Height * scale - 2 * inset));

    /// <summary>
    /// Shows the current <see cref="Image"/>: the bitmap is kept and overwritten while the size stays the same (a viewer that redraws
    /// 60 times a second must not create a native bitmap each time); a new one is made only when the size changes.
    /// </summary>
    private void UpdateBitmap()
    {
        if (Image is not { } image)
        {
            _bitmap?.Dispose();
            _bitmap = null;
            return;
        }
        if (_bitmap is null || _bitmap.PixelSize.Width != image.Width || _bitmap.PixelSize.Height != image.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        }
        CopyPixels(_bitmap, image);
    }

    private static void CopyPixels(WriteableBitmap bitmap, PixelImage image)
    {
        using var buffer = bitmap.Lock();
        // 0xAARRGGBB read as little-endian bytes is B, G, R, A. A uint[] may be viewed as int[] (the runtime allows this cast), so
        // Marshal.Copy can write straight into the bitmap without an intermediate byte array.
        var pixels = (int[])(object)image.Pixels;
        if (buffer.RowBytes == image.Width * 4)
        {
            Marshal.Copy(pixels, 0, buffer.Address, image.Width * image.Height);
            return;
        }
        for (var y = 0; y < image.Height; y++)
            Marshal.Copy(pixels, y * image.Width, buffer.Address + y * buffer.RowBytes, image.Width);
    }
}
