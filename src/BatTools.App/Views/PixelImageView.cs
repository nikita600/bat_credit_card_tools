using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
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

    private int Scale => Math.Max(1, Zoom);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ImageProperty)
        {
            _bitmap?.Dispose();
            _bitmap = Image is { } image ? CreateBitmap(image) : null;
        }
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
        if (_bitmap is null && Image is { } image)
            _bitmap = CreateBitmap(image);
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

    private static WriteableBitmap CreateBitmap(PixelImage image)
    {
        var bitmap = new WriteableBitmap(new PixelSize(image.Width, image.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Unpremul);
        using var buffer = bitmap.Lock();
        var row = new byte[image.Width * 4];
        for (var y = 0; y < image.Height; y++)
        {
            // 0xAARRGGBB read as little-endian bytes is B, G, R, A.
            MemoryMarshal.AsBytes(image.Pixels.AsSpan(y * image.Width, image.Width)).CopyTo(row);
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, row.Length);
        }
        return bitmap;
    }
}
