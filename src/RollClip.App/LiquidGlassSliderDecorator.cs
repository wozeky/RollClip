using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using LiquidGlass.Skia;
using LiquidGlass.Wpf;
using RollClip.Core;
using SkiaSharp;

namespace RollClip.App;

/// <summary>
/// Attached behavior providing an authentic iOS 26/27 magnifying clear glass lens bubble on
/// WPF <see cref="Slider"/> thumbs while hovered, dragged, or demo-dragged in
/// <see cref="GlassStyleProfile.AppleLiquidGlass"/> mode. Zero allocation at rest; uses
/// <c>LiquidGlass.Wpf.VisualBackdrop</c> + <c>GlassPainter.DrawLens</c> to optically bend and
/// magnify the track underneath.
/// </summary>
public static class LiquidGlassSliderDecorator
{
    public static readonly DependencyProperty EnableLiquidLensProperty =
        DependencyProperty.RegisterAttached(
            "EnableLiquidLens",
            typeof(bool),
            typeof(LiquidGlassSliderDecorator),
            new PropertyMetadata(false, OnEnableLiquidLensChanged));

    public static bool GetEnableLiquidLens(DependencyObject element) => (bool)element.GetValue(EnableLiquidLensProperty);
    public static void SetEnableLiquidLens(DependencyObject element, bool value) => element.SetValue(EnableLiquidLensProperty, value);

    private static readonly DependencyProperty LensStateProperty =
        DependencyProperty.RegisterAttached("LensState", typeof(SliderLensState), typeof(LiquidGlassSliderDecorator));

    private sealed class SliderLensState : IDisposable
    {
        private readonly Slider _slider;
        private Border? _lensBorder;
        private Image? _lensImage;
        private GlassPainter? _painter;
        private GlassBitmap? _bitmap;
        private SKImage? _trackBackdrop;
        private bool _isHovered;
        private bool _isDragging;
        private bool _demoDragging;
        private double _overdragPx;
        private double _dragProgress;
        private Point _dragStartPoint;
        
        private bool _disposed;

        public SliderLensState(Slider slider)
        {
            _slider = slider;
            _slider.Loaded += OnLoaded;
            _slider.Unloaded += OnUnloaded;
            _slider.MouseEnter += OnMouseEnter;
            _slider.MouseLeave += OnMouseLeave;
            _slider.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
            _slider.PreviewMouseMove += OnPreviewMouseMove;
            _slider.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
            _slider.LostMouseCapture += OnLostCapture;
            _slider.ValueChanged += OnValueChanged;
        }

        public void SetDemoDrag(bool dragging)
        {
            _demoDragging = dragging;
            _isDragging = dragging;
            if (dragging)
                StartOrRefreshLens();
            else
                ScheduleSettleOrHide();
        }

        public void ForceRenderLens()
        {
            if (ShouldShowLens())
                RenderLensFrame(AppleLiquidGlassSpec.ComputeSliderLensGeometry(
                    _slider.ActualWidth,
                    ComputeThumbCenterX(),
                    _isDragging ? 1.0 : 0.65,
                    _overdragPx));
        }

        private bool ShouldShowLens()
            => !_disposed
               && !MotionCraft.CaptureActive
               && _slider.IsVisible
               && ChromeGlass.ActiveStyleProfile == GlassStyleProfile.AppleLiquidGlass
               && !ChromeGlass.ReduceTransparency
               && (_isHovered || _isDragging || _demoDragging);

        private void OnLoaded(object sender, RoutedEventArgs e) => EnsureVisualHost();

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            StopLoop();
            HideAndReleaseResources();
        }

        private void OnMouseEnter(object sender, MouseEventArgs e)
        {
            _isHovered = true;
            if (ShouldShowLens())
                StartOrRefreshLens();
        }

        private void OnMouseLeave(object sender, MouseEventArgs e)
        {
            _isHovered = false;
            if (!_isDragging && !_demoDragging)
                ScheduleSettleOrHide();
        }

        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            _isDragging = true;
            _dragStartPoint = e.GetPosition(_slider);
            _overdragPx = 0;
            if (ShouldShowLens())
                StartOrRefreshLens();
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!_isDragging && !_demoDragging)
                return;
            if (!_demoDragging && e.LeftButton != MouseButtonState.Pressed)
            {
                _isDragging = false;
                _overdragPx = 0;
                ScheduleSettleOrHide();
                return;
            }

            var pos = e.GetPosition(_slider);
            var w = Math.Max(_slider.ActualWidth, 1.0);
            _overdragPx = pos.X < 0 ? pos.X : pos.X > w ? pos.X - w : 0.0;
            if (ShouldShowLens())
                RenderLensFrame(AppleLiquidGlassSpec.ComputeSliderLensGeometry(w, ComputeThumbCenterX(), 1.0, _overdragPx));
        }

        private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            _isDragging = false;
            _overdragPx = 0;
            ScheduleSettleOrHide();
        }

        private void OnLostCapture(object sender, MouseEventArgs e)
        {
            if (_isDragging && !_demoDragging)
            {
                _isDragging = false;
                _overdragPx = 0;
                ScheduleSettleOrHide();
            }
        }

        private void OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!ShouldShowLens())
                return;
            RenderLensFrame(AppleLiquidGlassSpec.ComputeSliderLensGeometry(
                _slider.ActualWidth,
                ComputeThumbCenterX(),
                _isDragging ? 1.0 : Math.Max(_dragProgress, 0.55),
                _overdragPx));
        }

        private void EnsureVisualHost()
        {
            if (_lensBorder is not null)
                return;

            _slider.ApplyTemplate();
            if (_slider.Template?.FindName("PART_Track", _slider) is not FrameworkElement track)
                return;
            if (VisualTreeHelper.GetParent(track) is not Grid hostGrid)
                return;

            _lensImage = new Image
            {
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
                SnapsToDevicePixels = false
            };
            RenderOptions.SetBitmapScalingMode(_lensImage, BitmapScalingMode.HighQuality);

            _lensBorder = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
                CornerRadius = new CornerRadius(14),
                BorderThickness = new Thickness(1.0),
                BorderBrush = CreateLensRimBrush(),
                ClipToBounds = true,
                Child = _lensImage,
                Effect = new DropShadowEffect
                {
                    Color = Colors.Black,
                    BlurRadius = 10,
                    ShadowDepth = 2.5,
                    Direction = 270,
                    Opacity = 0.28,
                    RenderingBias = RenderingBias.Performance
                }
            };
            // A zero-height canvas at the track midline never contributes lens
            // dimensions to the template's desired size, even during overdrag.
            var overlay = new Canvas
            {
                Height = 0, VerticalAlignment = VerticalAlignment.Center,
                ClipToBounds = false, IsHitTestVisible = false
            };
            Panel.SetZIndex(overlay, 10);
            overlay.Children.Add(_lensBorder);
            hostGrid.Children.Add(overlay);
        }

        private void StartOrRefreshLens()
        {
            EnsureVisualHost();
            if (_lensBorder is null)
                return;

            CaptureTrackBackdrop();
            _lensBorder.Visibility = Visibility.Visible;
            var target = _isDragging ? 1.0 : 0.62;
            MotionCraft.Springs.Animate(
                _slider,
                "SliderLensForm",
                _dragProgress,
                target,
                _isDragging ? GlassMotion.PressIn : GlassMotion.TiltFollow,
                p =>
                {
                    _dragProgress = Math.Clamp(p, 0.0, 1.0);
                    if (ShouldShowLens())
                    {
                        RenderLensFrame(AppleLiquidGlassSpec.ComputeSliderLensGeometry(
                            _slider.ActualWidth, ComputeThumbCenterX(), _dragProgress, _overdragPx));
                    }
                },
                minClamp: 0.0,
                maxClamp: 1.0);
        }

        private void ScheduleSettleOrHide()
        {
            if (!_isHovered && !_isDragging && !_demoDragging)
            {
                MotionCraft.Springs.Animate(
                    _slider,
                    "SliderLensForm",
                    _dragProgress,
                    0.0,
                    GlassMotion.PressOut,
                    p =>
                    {
                        _dragProgress = Math.Clamp(p, 0.0, 1.0);
                        if (_dragProgress <= 0.02)
                            HideAndReleaseResources();
                        else if (_lensBorder is not null && _lensBorder.IsVisible)
                            RenderLensFrame(AppleLiquidGlassSpec.ComputeSliderLensGeometry(
                                _slider.ActualWidth, ComputeThumbCenterX(), _dragProgress, 0.0));
                    },
                    onSettled: HideAndReleaseResources,
                    minClamp: 0.0,
                    maxClamp: 1.0);
            }
            else if (ShouldShowLens())
            {
                StartOrRefreshLens();
            }
        }

        private void CaptureTrackBackdrop()
        {
            if (_disposed || _slider.ActualWidth < 8 || _slider.ActualHeight < 8)
                return;
            if (_lensBorder is not null)
                _lensBorder.Visibility = Visibility.Collapsed;

            try
            {
                var scale = AppleLiquidGlassSession.ResolveDpiScale(_slider);
                var prev = _trackBackdrop;
                _trackBackdrop = VisualBackdrop.Capture(_slider, Color.FromRgb(11, 14, 22), scale);
                prev?.Dispose();

                _painter ??= new GlassPainter();
                _painter.SetSource(_trackBackdrop);
            }
            catch
            {
                _trackBackdrop?.Dispose();
                _trackBackdrop = null;
            }
            finally
            {
                if (_lensBorder is not null && ShouldShowLens())
                    _lensBorder.Visibility = Visibility.Visible;
            }
        }

        private void RenderLensFrame(SliderLensGeometry geom)
        {
            if (_disposed || _lensBorder is null || _lensImage is null)
                return;
            if (_trackBackdrop is null || _painter is null)
                CaptureTrackBackdrop();
            if (_trackBackdrop is null || _painter is null)
                return;

            var scale = (float)AppleLiquidGlassSession.ResolveDpiScale(_slider);
            var w = Math.Max(22.0, geom.Width);
            // Keep the vertical silhouette steady. Only stretch along the rail.
            const double h = 18.0;
            var left = Math.Clamp(geom.CenterX - w * 0.5, -AppleLiquidGlassSpec.KnobGiveLogicalPx, Math.Max(0, _slider.ActualWidth - w + AppleLiquidGlassSpec.KnobGiveLogicalPx));

            _lensBorder.Width = w;
            _lensBorder.Height = h;
            _lensBorder.CornerRadius = new CornerRadius(h * 0.5);
            Canvas.SetLeft(_lensBorder, left);
            Canvas.SetTop(_lensBorder, -h * 0.5);
            _lensBorder.Visibility = Visibility.Visible;
            MotionCraft.SetThumbBodyOpacity(_slider, Math.Clamp(1.0 - _dragProgress * 1.6, 0.0, 1.0));

            var bmpW = Math.Max(4, (int)Math.Ceiling(w * scale));
            var bmpH = Math.Max(4, (int)Math.Ceiling(h * scale));
            if (_bitmap is null || _bitmap.Bitmap.PixelWidth != bmpW || _bitmap.Bitmap.PixelHeight != bmpH)
            {
                _bitmap = new GlassBitmap(bmpW, bmpH, scale);
                _lensImage.Source = _bitmap.Bitmap;
            }

            var originX = (float)(left * scale);
            var originY = (float)((_slider.ActualHeight - h) * 0.5 * scale);
            var lensRect = SKRect.Create(originX, originY, (float)(w * scale), (float)(h * scale));
            var mag = (float)Math.Clamp(geom.Magnification, 1.0, 2.5);

            try
            {
                _bitmap.Render(canvas =>
                {
                    canvas.Save();
                    canvas.Translate(-originX, -originY);
                    _painter.DrawLens(canvas, lensRect, mag);

                    // Luminous clear-glass dome sheen & top specular lip on top of real DrawLens refraction
                    // so the magnifying droplet reads clearly over dark obsidian slider tracks.
                    var cr = lensRect.Height * 0.5f;
                    using var domePaint = new SKPaint
                    {
                        IsAntialias = true,
                        Shader = SKShader.CreateLinearGradient(
                            new SKPoint(lensRect.MidX, lensRect.Top),
                            new SKPoint(lensRect.MidX, lensRect.Bottom),
                            [
                                new SKColor(255, 255, 255, 84),
                                new SKColor(230, 244, 255, 26),
                                new SKColor(18, 24, 38, 12),
                                new SKColor(200, 232, 255, 42)
                            ],
                            [0f, 0.34f, 0.68f, 1f],
                            SKShaderTileMode.Clamp)
                    };
                    canvas.DrawRoundRect(lensRect, cr, cr, domePaint);

                    var innerRect = SKRect.Inflate(lensRect, -1.0f * scale, -1.0f * scale);
                    using var innerRimPaint = new SKPaint
                    {
                        IsAntialias = true,
                        Style = SKPaintStyle.Stroke,
                        StrokeWidth = Math.Max(1.0f, 1.1f * scale),
                        Shader = SKShader.CreateLinearGradient(
                            new SKPoint(innerRect.MidX, innerRect.Top),
                            new SKPoint(innerRect.MidX, innerRect.Bottom),
                            [
                                new SKColor(255, 255, 255, 196),
                                new SKColor(255, 255, 255, 20),
                                new SKColor(214, 240, 255, 118)
                            ],
                            [0f, 0.52f, 1f],
                            SKShaderTileMode.Clamp)
                    };
                    canvas.DrawRoundRect(innerRect, Math.Max(1f, cr - scale), Math.Max(1f, cr - scale), innerRimPaint);
                    canvas.Restore();
                });
            }
            catch
            {
                // Ignore transient size mismatch.
            }
        }

        private double ComputeThumbCenterX()
        {
            var range = Math.Max(_slider.Maximum - _slider.Minimum, 1e-6);
            var ratio = Math.Clamp((_slider.Value - _slider.Minimum) / range, 0.0, 1.0);
            const double thumbHalf = 11.0;
            var usable = Math.Max(_slider.ActualWidth - thumbHalf * 2.0, 1.0);
            return thumbHalf + ratio * usable;
        }

        public double LensCenterY(Visual root)
        {
            if (_lensBorder is not { IsVisible: true } lens || lens.ActualHeight <= 0)
                throw new InvalidOperationException("Slider lens is missing during drag.");
            return lens.TransformToVisual(root).Transform(new Point(0, lens.ActualHeight / 2)).Y;
        }

        private void HideAndReleaseResources()
        {
            MotionCraft.SetThumbBodyOpacity(_slider, 1.0);
            if (_lensBorder is not null)
                _lensBorder.Visibility = Visibility.Collapsed;
            _bitmap = null;
            if (_lensImage is not null)
                _lensImage.Source = null;
            _trackBackdrop?.Dispose();
            _trackBackdrop = null;
            _painter?.Dispose();
            _painter = null;
        }

        private void StopLoop()
        {
            MotionCraft.Springs.Cancel(_slider, "SliderLensForm");
        }

        private static LinearGradientBrush CreateLensRimBrush()
        {
            var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0xF0, 255, 255, 255), 0.0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x38, 255, 255, 255), 0.45));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(0xB8, 224, 244, 255), 1.0));
            rim.Freeze();
            return rim;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            StopLoop();
            HideAndReleaseResources();
            _slider.Loaded -= OnLoaded;
            _slider.Unloaded -= OnUnloaded;
            _slider.MouseEnter -= OnMouseEnter;
            _slider.MouseLeave -= OnMouseLeave;
            _slider.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
            _slider.PreviewMouseMove -= OnPreviewMouseMove;
            _slider.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
            _slider.LostMouseCapture -= OnLostCapture;
            _slider.ValueChanged -= OnValueChanged;
        }
    }

    internal static double LensCenterY(Slider slider, Visual root)
        => ((SliderLensState)slider.GetValue(LensStateProperty)).LensCenterY(root);

    internal static void NotifyDemoDrag(Slider slider, bool dragging)
    {
        if (slider.GetValue(LensStateProperty) is SliderLensState state)
            state.SetDemoDrag(dragging);
    }

    internal static void ForceRenderForCapture(Slider slider)
    {
        if (slider.GetValue(LensStateProperty) is SliderLensState state)
            state.ForceRenderLens();
    }

    private static void OnEnableLiquidLensChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Slider slider)
            return;

        if (slider.GetValue(LensStateProperty) is SliderLensState existing)
        {
            existing.Dispose();
            slider.ClearValue(LensStateProperty);
        }

        if ((bool)e.NewValue)
            slider.SetValue(LensStateProperty, new SliderLensState(slider));
    }
}
