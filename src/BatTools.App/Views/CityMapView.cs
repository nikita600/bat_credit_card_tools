using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using BatTools.App.ViewModels;

namespace BatTools.App.Views;

/// <summary>
/// The overview map of the 3D city: the grid of pieces as a small image, the camera as an arrow (position and heading), the draw radius
/// as a circle. A click or a drag over the map runs <see cref="Command"/> with the clicked place as a <see cref="Vector2"/> in cells of
/// the image (column, row; fractions inside a cell). The image is scaled to fit, keeping its proportions, without smoothing.
/// </summary>
public sealed class CityMapView : Control
{
    public static readonly StyledProperty<PixelImage?> ImageProperty =
        AvaloniaProperty.Register<CityMapView, PixelImage?>(nameof(Image));

    /// <summary>Camera position in cells of the image.</summary>
    public static readonly StyledProperty<double> CameraXProperty = AvaloniaProperty.Register<CityMapView, double>(nameof(CameraX));

    public static readonly StyledProperty<double> CameraZProperty = AvaloniaProperty.Register<CityMapView, double>(nameof(CameraZ));

    /// <summary>Heading in degrees: 0 looks up the map (towards smaller rows), 90 to the right.</summary>
    public static readonly StyledProperty<double> HeadingProperty = AvaloniaProperty.Register<CityMapView, double>(nameof(Heading));

    /// <summary>Draw radius in cells of the image.</summary>
    public static readonly StyledProperty<double> RadiusProperty = AvaloniaProperty.Register<CityMapView, double>(nameof(Radius));

    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<CityMapView, ICommand?>(nameof(Command));

    private static readonly IBrush Backdrop = new SolidColorBrush(Color.FromArgb(0xB0, 0x10, 0x12, 0x16));
    private static readonly IPen RadiusPen = new Pen(new SolidColorBrush(Color.FromArgb(0xA0, 0xFF, 0xFF, 0xFF)), 1, new DashStyle([3, 3], 0));
    private static readonly IPen ArrowPen = new Pen(Brushes.Black, 1.5);
    private static readonly IBrush ArrowFill = Brushes.Yellow;

    private WriteableBitmap? _bitmap;
    private bool _dragging;

    static CityMapView() =>
        AffectsRender<CityMapView>(ImageProperty, CameraXProperty, CameraZProperty, HeadingProperty, RadiusProperty);

    public PixelImage? Image { get => GetValue(ImageProperty); set => SetValue(ImageProperty, value); }
    public double CameraX { get => GetValue(CameraXProperty); set => SetValue(CameraXProperty, value); }
    public double CameraZ { get => GetValue(CameraZProperty); set => SetValue(CameraZProperty, value); }
    public double Heading { get => GetValue(HeadingProperty); set => SetValue(HeadingProperty, value); }
    public double Radius { get => GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ImageProperty)
            UpdateBitmap();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_bitmap is null)
            UpdateBitmap();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }

    /// <summary>The rectangle the image occupies: as large as fits, centred.</summary>
    private Rect Target(PixelImage image)
    {
        var scale = Math.Min(Bounds.Width / image.Width, Bounds.Height / image.Height);
        double w = image.Width * scale, h = image.Height * scale;
        return new Rect((Bounds.Width - w) / 2, (Bounds.Height - h) / 2, w, h);
    }

    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Backdrop, new Rect(Bounds.Size));
        if (Image is not { } image || _bitmap is null)
            return;
        var target = Target(image);
        var scale = target.Width / image.Width;
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.None }))
            context.DrawImage(_bitmap, new Rect(0, 0, image.Width, image.Height), target);

        var centre = new Point(target.X + CameraX * scale, target.Y + CameraZ * scale);
        if (Radius > 0)
            using (context.PushClip(target))
                context.DrawEllipse(null, RadiusPen, centre, Radius * scale, Radius * scale);

        // An arrow of about 14 pixels pointing the way the camera looks.
        var heading = Heading * Math.PI / 180;
        Point At(double forward, double side) => new(
            centre.X + Math.Sin(heading) * forward + Math.Cos(heading) * side,
            centre.Y - Math.Cos(heading) * forward + Math.Sin(heading) * side);
        var arrow = new StreamGeometry();
        using (var g = arrow.Open())
        {
            g.BeginFigure(At(9, 0), true);
            g.LineTo(At(-6, 5.5));
            g.LineTo(At(-3, 0));
            g.LineTo(At(-6, -5.5));
            g.EndFigure(true);
        }
        context.DrawGeometry(ArrowFill, ArrowPen, arrow);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        _dragging = true;
        e.Pointer.Capture(this);
        Pick(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging)
            Pick(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        _dragging = false;
        e.Pointer.Capture(null);
    }

    private void Pick(Point at)
    {
        if (Image is not { } image)
            return;
        var target = Target(image);
        var scale = target.Width / image.Width;
        var cell = new Vector2(
            (float)Math.Clamp((at.X - target.X) / scale, 0, image.Width),
            (float)Math.Clamp((at.Y - target.Y) / scale, 0, image.Height));
        if (Command is { } command && command.CanExecute(cell))
            command.Execute(cell);
    }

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
            _bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        }
        using var buffer = _bitmap.Lock();
        var pixels = (int[])(object)image.Pixels;
        for (var y = 0; y < image.Height; y++)
            Marshal.Copy(pixels, y * image.Width, buffer.Address + y * buffer.RowBytes, image.Width);
    }
}
