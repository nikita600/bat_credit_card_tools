using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace BatTools.App.Views;

public sealed class CitySpawnLabelsView : Control
{
    public static readonly StyledProperty<ModelGlView?> ViewportProperty =
        AvaloniaProperty.Register<CitySpawnLabelsView, ModelGlView?>(nameof(Viewport));

    private static readonly IBrush Background = new SolidColorBrush(Color.FromArgb(225, 25, 29, 35));
    private static readonly Typeface LabelTypeface = new("monospace");
    private ModelGlView? _observed;

    public ModelGlView? Viewport { get => GetValue(ViewportProperty); set => SetValue(ViewportProperty, value); }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Observe(Viewport);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Observe(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ViewportProperty && this.IsAttachedToVisualTree())
            Observe(Viewport);
    }

    private void Observe(ModelGlView? viewport)
    {
        if (_observed is not null)
        {
            _observed.PropertyChanged -= OnViewportChanged;
            _observed.SpawnLabelsChanged -= InvalidateVisual;
        }
        _observed = viewport;
        if (_observed is not null)
        {
            _observed.PropertyChanged += OnViewportChanged;
            _observed.SpawnLabelsChanged += InvalidateVisual;
        }
        InvalidateVisual();
    }

    private void OnViewportChanged(object? sender, AvaloniaPropertyChangedEventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (Viewport is not { GlFailed: false } viewport || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;

        var occupied = new List<Rect>();
        foreach (var (projected, caption) in viewport.VisibleSpawnLabels)
        {
            var x = (1 + projected.X) * Bounds.Width / 2;
            var y = (1 - projected.Y) * Bounds.Height / 2;
            var text = new FormattedText(caption, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                LabelTypeface, 11, Brushes.White);
            var rect = new Rect(x - text.Width / 2 - 5, y - text.Height - 8, text.Width + 10, text.Height + 6);
            if (!new Rect(Bounds.Size).Contains(rect) || occupied.Any(other => other.Intersects(rect)))
                continue;

            context.DrawRectangle(Background, null, rect, 3, 3);
            context.DrawText(text, new Point(rect.X + 5, rect.Y + 3));
            occupied.Add(rect);
            if (occupied.Count == 32)
                break;
        }
    }
}
