using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public enum GlassVariant
{
    Surface,
    Elevated,
    Recessed,
    Rail,
    Accent
}

/// <summary>Multi-layer monochrome obsidian Liquid Glass panel surface.
/// Combines a clipped optical BackdropTarget blur + circular lens refraction shader (sharp text/icons on top),
/// translucent smoked body coatings, dual-sided Fresnel specular borders, top/bottom inner caustic highlights,
/// pointer-tracking radial PressGlow, and centralized GlassStyleProfile / ReduceTransparency propagation.</summary>
public sealed class ChromeGlass : ContentControl
{
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(24d, Rebuild));

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant), typeof(GlassVariant), typeof(ChromeGlass), new PropertyMetadata(GlassVariant.Surface, Rebuild));

    public static readonly DependencyProperty BackdropTargetProperty = DependencyProperty.Register(
        nameof(BackdropTarget), typeof(Visual), typeof(ChromeGlass), new PropertyMetadata(null, Rebuild));

    public static readonly DependencyProperty BlurRadiusProperty = DependencyProperty.Register(
        nameof(BlurRadius), typeof(double), typeof(ChromeGlass), new PropertyMetadata(12d, Rebuild));

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    public GlassVariant Variant
    {
        get => (GlassVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public Visual? BackdropTarget
    {
        get => (Visual?)GetValue(BackdropTargetProperty);
        set => SetValue(BackdropTargetProperty, value);
    }

    public double BlurRadius
    {
        get => (double)GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    private static readonly SolidColorBrush BackdropFallbackBrush = CreateBackdropFallbackBrush();
    private static readonly long BackdropThrottleTicks = Math.Max(1L, Stopwatch.Frequency / 15);
    private static readonly List<WeakReference<ChromeGlass>> LiveInstances = [];

    public static GlassStyleProfile ActiveStyleProfile { get; private set; } = GlassStyleProfile.Default;
    public static bool ReduceTransparency { get; private set; }
    public static bool LiveDesktopGlassActive { get; private set; }
    public static GlassProfileMetrics ActiveMetrics => GlassProfileMetrics.Resolve(ActiveStyleProfile, ReduceTransparency);

    public static void ApplyGlobalStyle(GlassStyleProfile profile, bool reduceTransparency, bool liveDesktopGlassActive = false)
    {
        var changed = ActiveStyleProfile != profile
            || ReduceTransparency != reduceTransparency
            || LiveDesktopGlassActive != liveDesktopGlassActive;
        ActiveStyleProfile = profile;
        ReduceTransparency = reduceTransparency;
        LiveDesktopGlassActive = liveDesktopGlassActive;
        if (!changed)
            return;

        for (var i = LiveInstances.Count - 1; i >= 0; i--)
        {
            if (LiveInstances[i].TryGetTarget(out var instance))
                instance.UpdateMaterial();
            else
                LiveInstances.RemoveAt(i);
        }
    }

    private Grid? _material;
    private VisualBrush? _backdropBrush;
    private LiquidGlassEffect? _glassEffect;
    private Border? _pressGlowBorder;
    private RadialGradientBrush? _pressGlowBrush;
    private Rect _lastBackdropRect = Rect.Empty;
    private bool _layoutSubscribed;
    private long _lastBackdropUpdateTick;
    private DispatcherTimer? _backdropSettleTimer;
    private bool _isHovered;
    private bool _isPressed;
    private double _glowOpacity;

    public ChromeGlass()
    {
        LiveInstances.Add(new WeakReference<ChromeGlass>(this));

        var root = new FrameworkElementFactory(typeof(Grid));
        var material = new FrameworkElementFactory(typeof(Grid), "Material");
        root.AppendChild(material);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(ChromeGlass)) { VisualTree = root };

        Loaded += (_, _) =>
        {
            if (!_layoutSubscribed)
            {
                LayoutUpdated += OnLayoutUpdated;
                _layoutSubscribed = true;
            }
            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
        };
        Unloaded += (_, _) =>
        {
            if (_layoutSubscribed)
            {
                LayoutUpdated -= OnLayoutUpdated;
                _layoutSubscribed = false;
            }
            _backdropSettleTimer?.Stop();
            _isHovered = false;
            _isPressed = false;
            MotionCraft.Springs.Cancel(this, "PressGlow");
            ApplyPressGlowOpacity(0.0);
        };
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                UpdateBackdropViewbox(force: true);
                UpdateLensOptics();
            }
            else
            {
                _backdropSettleTimer?.Stop();
                _isHovered = false;
                _isPressed = false;
                MotionCraft.Springs.Cancel(this, "PressGlow");
                ApplyPressGlowOpacity(0.0);
            }
        };
        MouseEnter += OnPointerEnter;
        PreviewMouseMove += OnPointerMove;
        MouseLeave += OnPointerLeave;
        PreviewMouseLeftButtonDown += OnPointerDown;
        PreviewMouseLeftButtonUp += OnPointerUp;
        LostMouseCapture += OnPointerCancel;
        IsHitTestVisible = true;
    }

    private void OnLayoutUpdated(object? sender, EventArgs args)
    {
        if (_backdropBrush is null || !IsVisible)
            return;

        var now = Stopwatch.GetTimestamp();
        if (now - _lastBackdropUpdateTick >= BackdropThrottleTicks)
        {
            _lastBackdropUpdateTick = now;
            _backdropSettleTimer?.Stop();
            UpdateBackdropViewbox(force: false);
            return;
        }

        ScheduleBackdropSettle();
    }

    private void ScheduleBackdropSettle()
    {
        _backdropSettleTimer ??= CreateBackdropSettleTimer();
        if (!_backdropSettleTimer.IsEnabled)
            _backdropSettleTimer.Start();
    }

    private DispatcherTimer CreateBackdropSettleTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(75)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _lastBackdropUpdateTick = Stopwatch.GetTimestamp();
            UpdateBackdropViewbox(force: true);
        };
        return timer;
    }

    private void OnPointerEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        UpdatePressGlowPosition(e.GetPosition(this));
        AnimatePressGlow(target: _isPressed ? 0.92 : 0.46, entering: true);
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (!_isHovered && !_isPressed)
            return;
        UpdatePressGlowPosition(e.GetPosition(this));
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        _isPressed = true;
        UpdatePressGlowPosition(e.GetPosition(this));
        AnimatePressGlow(target: 0.92, entering: true);
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPressed)
            return;
        _isPressed = false;
        AnimatePressGlow(target: _isHovered ? 0.46 : 0.0, entering: false);
    }

    private void OnPointerCancel(object sender, MouseEventArgs e)
    {
        if (!_isPressed)
            return;
        _isPressed = false;
        AnimatePressGlow(target: _isHovered ? 0.46 : 0.0, entering: false);
    }

    private void OnPointerLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        _isPressed = false;
        AnimatePressGlow(target: 0.0, entering: false);
    }

    private void UpdatePressGlowPosition(Point position)
    {
        if (_pressGlowBrush is null || ActualWidth <= 1 || ActualHeight <= 1)
            return;
        var nx = Math.Clamp(position.X / ActualWidth, 0.0, 1.0);
        var ny = Math.Clamp(position.Y / ActualHeight, 0.0, 1.0);
        var pt = new Point(nx, ny);
        _pressGlowBrush.GradientOrigin = pt;
        _pressGlowBrush.Center = pt;
    }

    private void AnimatePressGlow(double target, bool entering)
    {
        if (_pressGlowBorder is null)
            return;

        if (!MotionCraft.CanAnimate)
        {
            MotionCraft.Springs.Cancel(this, "PressGlow");
            ApplyPressGlowOpacity(target);
            return;
        }

        if (target > 0.0)
            _pressGlowBorder.Visibility = Visibility.Visible;

        var spec = entering ? GlassMotion.GlowIn : GlassMotion.GlowOut;
        MotionCraft.Springs.AnimateOpacity(
            this,
            "PressGlow",
            _glowOpacity,
            target,
            spec,
            ApplyPressGlowOpacity,
            onSettled: () =>
            {
                if (target <= 0.0)
                    ApplyPressGlowOpacity(0.0);
            });
    }

    private void ApplyPressGlowOpacity(double opacity)
    {
        _glowOpacity = Math.Clamp(opacity, 0.0, 1.0);
        if (_pressGlowBorder is null)
            return;
        _pressGlowBorder.Opacity = _glowOpacity;
        _pressGlowBorder.Visibility = _glowOpacity > 0.001 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static SolidColorBrush CreateBackdropFallbackBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(5, 5, 7));
        brush.Freeze();
        return brush;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _material = (Grid)GetTemplateChild("Material");
        UpdateMaterial();
    }

    private static void Rebuild(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((ChromeGlass)d).UpdateMaterial();

    private void UpdateClip()
    {
        if (_material is null)
            return;
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        if (width <= 0 || height <= 0)
            return;
        var radius = Math.Min(Radius, Math.Min(width, height) / 2.0);
        var clip = new RectangleGeometry(new Rect(RenderSize), radius, radius);
        clip.Freeze();
        _material.Clip = clip;
    }

    private void UpdateBackdropViewbox(bool force = false)
    {
        if (_backdropBrush is null || !IsVisible || ActualWidth < 1 || ActualHeight < 1)
            return;
        var target = BackdropTarget;
        if (target is null ||
            PresentationSource.FromVisual(this) is null ||
            PresentationSource.FromVisual(target) is null ||
            FindCommonVisualAncestor(target) is null)
            return;

        Point origin;
        try
        {
            origin = TransformToVisual(target).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        const double bleed = 28;
        var rect = new Rect(origin.X - bleed, origin.Y - bleed, ActualWidth + bleed * 2, ActualHeight + bleed * 2);
        if (!force && !_lastBackdropRect.IsEmpty &&
            Math.Abs(rect.X - _lastBackdropRect.X) < 0.5 &&
            Math.Abs(rect.Y - _lastBackdropRect.Y) < 0.5 &&
            Math.Abs(rect.Width - _lastBackdropRect.Width) < 0.5 &&
            Math.Abs(rect.Height - _lastBackdropRect.Height) < 0.5)
            return;

        _lastBackdropRect = rect;
        _lastBackdropUpdateTick = Stopwatch.GetTimestamp();
        _backdropBrush.Viewbox = rect;
    }

    private void UpdateLensOptics()
    {
        if (_glassEffect is null)
            return;
        var w = RenderSize.Width;
        var h = RenderSize.Height;
        if (w < 4 || h < 4)
            return;

        var metrics = ActiveMetrics;
        var bevelWidth = Variant == GlassVariant.Surface
            ? Math.Clamp(Math.Min(w, h) * 0.20, 24, 48)
            : Math.Clamp(Math.Min(w, h) * 0.48, 16, 36);
        var refractionFactor = Variant == GlassVariant.Elevated ? 1.12 : Variant == GlassVariant.Recessed ? 0.68 : 0.88;
        var baseDispersionPx = Variant == GlassVariant.Elevated ? 8.5 : Variant == GlassVariant.Recessed ? 3.8 : 6.2;
        var baseRimIntensity = Variant == GlassVariant.Elevated ? 1.48 : Variant == GlassVariant.Recessed ? 0.84 : 1.18;
        var depthScale = Variant == GlassVariant.Elevated ? 1.25 : Variant == GlassVariant.Recessed ? 0.78 : 1.05;

        _glassEffect.UpdateGeometry(
            w,
            h,
            Radius,
            bevelWidth,
            bevelWidth * refractionFactor * metrics.RefractionMultiplier,
            baseDispersionPx * metrics.DispersionMultiplier,
            baseRimIntensity * metrics.RimMultiplier,
            metrics.DepthEffect * depthScale);
    }

    private void UpdateMaterial()
    {
        if (_material is null)
            return;
        _material.Children.Clear();
        _material.IsHitTestVisible = false;
        _backdropBrush = null;
        _glassEffect = null;
        _pressGlowBorder = null;
        _pressGlowBrush = null;
        _lastBackdropRect = Rect.Empty;
        _backdropSettleTimer?.Stop();
        UpdateClip();

        var metrics = ActiveMetrics;
        var corner = new CornerRadius(Radius);
        var innerCorner = new CornerRadius(Math.Max(0, Radius - 1.5));

        // 0. Local optical refraction: clipped backdrop blur + lens shader.
        // Skipped when live window-level desktop glass is active (so panels float translucently over
        // real GPU-refracted desktop pixels instead of painting an opaque dark VisualBrush box)
        // and disabled in Lite & ReduceTransparency modes.
        if (metrics.EnableOpticalPipeline && !LiveDesktopGlassActive && BackdropTarget is { } target)
        {
            _backdropBrush = new VisualBrush(target)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top
            };

            var backdropBorder = new Border
            {
                Margin = new Thickness(-28),
                Background = _backdropBrush
            };
            var effectiveBlur = BlurRadius * metrics.BlurMultiplier;
            if (effectiveBlur > 0.5)
            {
                var blur = new BlurEffect
                {
                    Radius = Math.Clamp(effectiveBlur, 1.5, 32),
                    RenderingBias = RenderingBias.Performance
                };
                blur.Freeze();
                backdropBorder.Effect = blur;
            }

            _glassEffect = LiquidGlassEffect.TryCreate();
            var lensHost = new Grid
            {
                ClipToBounds = true,
                Background = BackdropFallbackBrush,
                Opacity = Variant == GlassVariant.Recessed ? 0.92 : 1.0,
                Effect = _glassEffect
            };
            lensHost.Children.Add(backdropBorder);
            _material.Children.Add(lensHost);

            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
        }

        // 1. Crystal-tinted smoked monochrome obsidian body (solid frost when ReduceTransparency is enabled)
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = BuildBodyBrush(Variant, metrics)
        });

        // 2. Convex liquid dome gloss + bottom caustic internal reflection sheen
        var gloss = BuildGlossBrush(Variant, metrics);
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = gloss
        });

        // 3. Multi-stop diagonal specular Fresnel refraction rim
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderBrush = BuildRimBrush(Variant, metrics),
            BorderThickness = new Thickness(1.35),
            Margin = new Thickness(0.5)
        });

        // 4a. Inner 1.25px top specular light lip
        var highlight = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var topPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x5C : Variant == GlassVariant.Elevated ? (byte)0xD8 : (byte)0xA4);
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(topPeak, 255, 255, 255), 0.5));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        highlight.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = highlight,
            BorderThickness = new Thickness(0, 1.25, 0, 0),
            Margin = new Thickness(1.5)
        });

        // 4b. Inner 1px bottom internal caustic reflection lip
        var bottomCaustic = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var botPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x34 : Variant == GlassVariant.Elevated ? (byte)0x84 : (byte)0x56);
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 216, 238, 255), 0));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(botPeak, 224, 242, 255), 0.5));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 216, 238, 255), 1));
        bottomCaustic.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = bottomCaustic,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Margin = new Thickness(1.5)
        });

        // 5. Pointer-tracking radial PressGlow layer (visible only during hover/press, critically damped fade-out)
        var glowPeak = metrics.SolidSurface ? (byte)0x26 : (byte)0x3E;
        var glowMid = metrics.SolidSurface ? (byte)0x0E : (byte)0x18;
        _pressGlowBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.52,
            RadiusY = 0.72,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(glowPeak, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(glowMid, 220, 238, 255), 0.48),
                new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 1.0)
            }
        };
        _pressGlowBorder = new Border
        {
            CornerRadius = corner,
            Background = _pressGlowBrush,
            Opacity = _glowOpacity,
            Visibility = _glowOpacity > 0.001 ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _material.Children.Add(_pressGlowBorder);
    }

    private static LinearGradientBrush BuildBodyBrush(GlassVariant variant, GlassProfileMetrics metrics)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.85, 1)
        };

        switch (variant)
        {
            case GlassVariant.Elevated:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x54, 0xF5), 22, 26, 40), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x6C, 0xFA), 9, 11, 18), 0.55));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x58, 0xF6), 19, 25, 38), 1));
                break;
            case GlassVariant.Recessed:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x7A, 0xF6), 8, 10, 14), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x8E, 0xFC), 12, 14, 20), 1));
                break;
            case GlassVariant.Rail:
            case GlassVariant.Accent:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x60, 0xF5), 22, 26, 40), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x76, 0xFA), 11, 13, 20), 1));
                break;
            default:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x76, 0xF7), 18, 22, 32), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x8E, 0xFC), 8, 10, 16), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x7A, 0xF8), 16, 20, 30), 1));
                break;
        }

        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush BuildGlossBrush(GlassVariant variant, GlassProfileMetrics metrics)
    {
        var gloss = new LinearGradientBrush
        {
            StartPoint = new Point(0.5, 0),
            EndPoint = new Point(0.5, 1)
        };
        if (variant == GlassVariant.Elevated)
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x3A), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x14), 228, 242, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.50));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x10), 216, 238, 255), 1));
        }
        else if (variant == GlassVariant.Recessed)
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x14), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.45));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x08), 216, 238, 255), 1));
        }
        else
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x24), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0A), 228, 242, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.48));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0A), 216, 238, 255), 1));
        }
        gloss.Freeze();
        return gloss;
    }

    private static LinearGradientBrush BuildRimBrush(GlassVariant variant, GlassProfileMetrics metrics)
    {
        var rim = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1)
        };

        if (variant == GlassVariant.Recessed)
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x74), 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x20), 255, 255, 255), 0.34));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0C), 255, 255, 255), 0.66));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x48), 216, 238, 255), 1));
        }
        else
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0xD6), 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x36), 255, 255, 255), 0.30));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x14), 255, 255, 255), 0.64));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x84), 226, 242, 255), 1));
        }

        rim.Freeze();
        return rim;
    }
}
