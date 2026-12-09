using System.Windows;
using System.Windows.Media;

namespace RollClip.App;

/// <summary>Minimal vertical hairline tick indicator strip (||||||||||......).</summary>
public sealed class TickBar : FrameworkElement
{
    private static readonly Brush DefaultActiveBrush = CreateFrozenBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
    private static readonly Brush DefaultInactiveBrush = CreateFrozenBrush(Color.FromArgb(0x2E, 0xFF, 0xFF, 0xFF));

    public static readonly DependencyProperty CountProperty = DependencyProperty.Register(
        nameof(Count), typeof(int), typeof(TickBar),
        new FrameworkPropertyMetadata(24, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(TickBar),
        new FrameworkPropertyMetadata(0.5, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(
        nameof(ActiveBrush), typeof(Brush), typeof(TickBar),
        new FrameworkPropertyMetadata(DefaultActiveBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty InactiveBrushProperty = DependencyProperty.Register(
        nameof(InactiveBrush), typeof(Brush), typeof(TickBar),
        new FrameworkPropertyMetadata(DefaultInactiveBrush, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TickWidthProperty = DependencyProperty.Register(
        nameof(TickWidth), typeof(double), typeof(TickBar),
        new FrameworkPropertyMetadata(2.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int Count
    {
        get => (int)GetValue(CountProperty);
        set => SetValue(CountProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public Brush ActiveBrush
    {
        get => (Brush)GetValue(ActiveBrushProperty);
        set => SetValue(ActiveBrushProperty, value);
    }

    public Brush InactiveBrush
    {
        get => (Brush)GetValue(InactiveBrushProperty);
        set => SetValue(InactiveBrushProperty, value);
    }

    public double TickWidth
    {
        get => (double)GetValue(TickWidthProperty);
        set => SetValue(TickWidthProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var count = Math.Max(2, Count);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 1 || height <= 1)
            return;

        var tickWidth = Math.Clamp(TickWidth, 1.0, Math.Max(1.0, width / (count * 1.5)));
        var step = (width - tickWidth) / (count - 1);
        var activeCount = Math.Clamp((int)Math.Round(Math.Clamp(Progress, 0, 1) * count), 0, count);
        var active = ActiveBrush ?? DefaultActiveBrush;
        var inactive = InactiveBrush ?? DefaultInactiveBrush;
        var radius = tickWidth / 2.0;

        for (var i = 0; i < count; i++)
        {
            var x = i * step;
            var rect = new Rect(x, 0, tickWidth, height);
            drawingContext.DrawRoundedRectangle(i < activeCount ? active : inactive, null, rect, radius, radius);
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
