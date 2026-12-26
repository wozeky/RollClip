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
public sealed partial class ChromeGlass : ContentControl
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

    public static void ApplyGlobalStyle(GlassStyleProfile profile, bool reduceTransparency, bool liveDesktopGlassActive = false,
        bool suspended = false, bool recording = false)
    {
        var changed = _suspended != suspended || _recording != recording || ActiveStyleProfile != profile
            || ReduceTransparency != reduceTransparency
            || LiveDesktopGlassActive != liveDesktopGlassActive;
        _suspended = suspended;
        _recording = recording;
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
    private Point _contact, _anchor, _pull;
    internal void ContactAt(Point position, bool pressed)
    {
        if (!LocalOpticsEnabled || ActualWidth < 1 || ActualHeight < 1) return;
        if (pressed && !_isPressed) _anchor = position;
        _isPressed = pressed;
        UpdatePressGlowPosition(position);
        AnimatePressGlow(pressed ? .92 : 0, pressed);
    }

    public ChromeGlass()
    {
        if (LiveInstances.Count >= 64) LiveInstances.RemoveAll(static weak => !weak.TryGetTarget(out _));
        LiveInstances.Add(new WeakReference<ChromeGlass>(this));

        var root = new FrameworkElementFactory(typeof(Grid));
        var material = new FrameworkElementFactory(typeof(Grid), "Material");
        root.AppendChild(material);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        root.AppendChild(presenter);
        Template = new ControlTemplate(typeof(ChromeGlass)) { VisualTree = root };

        Loaded += (_, _) =>
        {
            if (_backdropBrush is null && LocalOpticsEnabled) UpdateMaterial();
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
            if (_backdropBrush != null) _backdropBrush.Visual = null;
            _backdropBrush = null;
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
            UpdateBackdropViewbox(force: false);
        };
        return timer;
    }

    private void OnPointerEnter(object sender, MouseEventArgs e)
    {
        QueueProbe();
        _isHovered = true;
        UpdatePressGlowPosition(e.GetPosition(this));
        AnimatePressGlow(target: _isPressed ? 0.92 : 0.46, entering: true);
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (AllowDarkInk) QueueProbe();
        if (MotionCraft.CaptureActive || (!_isHovered && !_isPressed))
            return;
        UpdatePressGlowPosition(e.GetPosition(this));
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        _anchor = e.GetPosition(this);
        _isPressed = true;
        UpdatePressGlowPosition(_anchor);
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
        _contact = pt;
        if (_isPressed)
            _pull = new Point(FluidResponse.Pull(position.X - _anchor.X), FluidResponse.Pull(position.Y - _anchor.Y));
        UpdateContact();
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

    private void UpdateContact()
    {
        if (!LocalOpticsEnabled) return;
        if (!MotionCraft.CanAnimate)
        {
            _glassEffect?.Contact(default, default, default);
            return;
        }
        _glassEffect?.Contact(_contact, new Point(_glowOpacity, Math.Max(0, (_glowOpacity - .46) / .46)), _pull);
    }

    private void ApplyPressGlowOpacity(double opacity)
    {
        _glowOpacity = Math.Clamp(opacity, 0.0, 1.0);
        UpdateContact();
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
        // The Track and Thumb belong to different template namescopes. Resolve
        // the rail through the actual templated Slider, even on the first layout.
        if (Variant == GlassVariant.Rail &&
            TemplatedParent is System.Windows.Controls.Primitives.Thumb { TemplatedParent: Slider slider })
            BackdropTarget = slider.Template.FindName("SliderRail", slider) as Visual;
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
            PresentationSource.FromVisual(target) is null)
            return;

        Point origin;
        try
        {
            origin = FindCommonVisualAncestor(target) is null
                ? target.PointFromScreen(PointToScreen(default))
                : TransformToVisual(target).Transform(default);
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
        QueueProbe();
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

        if (h <= 18 && w <= 36)
        {
            bevelWidth = h * .45;
            refractionFactor = .42;
            baseDispersionPx = .8;
        }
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
        _adaptiveBlur = null;
        _wash = null;
        _lastProbe = 0;
        AdaptiveInk.BeginAnimation(SolidColorBrush.ColorProperty, null);
        AdaptiveInk.Color = Colors.White;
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
        // Reject a containing visual even before the first render. A popup may safely
        // sample its placement window because the popup has its own visual root.
        if (IsLoaded && LocalOpticsEnabled && BackdropTarget is { } target &&
            target != this && !target.IsAncestorOf(this) && !IsAncestorOf(target))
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
            var effectiveBlur = BlurRadius * metrics.BlurMultiplier + (AllowDarkInk ? 3 : 0);
            if (effectiveBlur > 0.5)
            {
                var blur = new BlurEffect
                {
                    Radius = Math.Clamp(effectiveBlur, 1.5, 32),
                    RenderingBias = RenderingBias.Performance
                };
                _adaptiveBlur = blur;
                backdropBorder.Effect = blur;
            }

            _glassEffect = LiquidGlassEffect.TryCreate();
            var lensHost = new Grid
            {
                ClipToBounds = true,
                Background = LiveDesktopGlassActive ? Brushes.Transparent : BackdropFallbackBrush,
                Opacity = Variant == GlassVariant.Recessed ? 0.92 : 1.0,
                Effect = _glassEffect
            };
            lensHost.Children.Add(backdropBorder);
            _material.Children.Add(lensHost);

            _wash = new SolidColorBrush(Colors.Transparent);
            _material.Children.Add(new Border { Background = _wash, CornerRadius = corner });
            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
        }

        // 1. Clear Liquid Glass body coating (light localized veil over live desktop glass; solid when ReduceTransparency)
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = BuildBodyBrush(Variant, metrics, LiveDesktopGlassActive)
        });

        // 2. Convex liquid dome gloss + bottom caustic internal reflection sheen
        var gloss = BuildGlossBrush(Variant, metrics);
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = gloss
        });

        // 3. Multi-stop diagonal specular Fresnel hairline rim (bright TL & BR, quiet mids)
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            BorderBrush = BuildRimBrush(Variant, metrics),
            BorderThickness = new Thickness(1.15),
            Margin = new Thickness(0.5)
        });

        // 4a. Inner 1px top specular light lip
        var highlight = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var topPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x6C : Variant == GlassVariant.Elevated ? (byte)0x98 : (byte)0x88);
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(topPeak, 255, 255, 255), 0.5));
        highlight.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
        highlight.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = highlight,
            BorderThickness = new Thickness(0, 1.0, 0, 0),
            Margin = new Thickness(1.25)
        });

        // 4b. Inner 1px bottom internal caustic reflection lip
        var bottomCaustic = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var botPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x3E : Variant == GlassVariant.Elevated ? (byte)0x65 : (byte)0x4C);
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 224, 244, 255), 0));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(botPeak, 232, 246, 255), 0.5));
        bottomCaustic.GradientStops.Add(new GradientStop(Color.FromArgb(0, 224, 244, 255), 1));
        bottomCaustic.Freeze();

        _material.Children.Add(new Border
        {
            CornerRadius = innerCorner,
            BorderBrush = bottomCaustic,
            BorderThickness = new Thickness(0, 0, 0, 1.0),
            Margin = new Thickness(1.25)
        });

        // 5. Pointer-tracking radial PressGlow layer (visible only during hover/press, critically damped fade-out)
        var glowPeak = metrics.SolidSurface ? (byte)0x28 : (byte)0x54;
        var glowMid = metrics.SolidSurface ? (byte)0x10 : (byte)0x22;
        _pressGlowBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.54,
            RadiusY = 0.74,
            GradientStops =
            {
                new GradientStop(Color.FromArgb(glowPeak, 255, 255, 255), 0.0),
                new GradientStop(Color.FromArgb(glowMid, 226, 242, 255), 0.48),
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

    private static LinearGradientBrush BuildBodyBrush(GlassVariant variant, GlassProfileMetrics metrics, bool liveDesktopGlass)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0.85, 1)
        };

        if (liveDesktopGlass && !metrics.SolidSurface)
        {
            // Clear Liquid Glass localized veil (alpha ~ 0.14-0.26) so background hues flow vividly through.
            switch (variant)
            {
                case GlassVariant.Elevated:
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x36, 0xF5), 240, 248, 255), 0));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x3E, 0xFA), 14, 18, 28), 0.55));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x30, 0xF6), 210, 228, 248), 1));
                    break;
                case GlassVariant.Recessed:
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x46, 0xF6), 10, 14, 22), 0));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x52, 0xFC), 16, 20, 30), 1));
                    break;
                case GlassVariant.Rail:
                case GlassVariant.Accent:
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x3A, 0xF5), 232, 242, 255), 0));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x44, 0xFA), 14, 18, 28), 1));
                    break;
                default:
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x42, 0xF7), 16, 20, 30), 0));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x4E, 0xFC), 10, 13, 22), 0.58));
                    brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x40, 0xF8), 22, 28, 42), 1));
                    break;
            }

            brush.Freeze();
            return brush;
        }

        switch (variant)
        {
            case GlassVariant.Elevated:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x50, 0xF5), 24, 30, 46), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x64, 0xFA), 11, 14, 22), 0.55));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x54, 0xF6), 22, 28, 42), 1));
                break;
            case GlassVariant.Recessed:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x70, 0xF6), 10, 12, 18), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x82, 0xFC), 14, 17, 24), 1));
                break;
            case GlassVariant.Rail:
            case GlassVariant.Accent:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x58, 0xF5), 24, 30, 44), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x6E, 0xFA), 12, 15, 24), 1));
                break;
            default:
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x6C, 0xF7), 18, 22, 34), 0));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x84, 0xFC), 9, 11, 18), 0.6));
                brush.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleAlpha(0x70, 0xF8), 16, 20, 32), 1));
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
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x46), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x18), 234, 246, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.50));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x14), 224, 242, 255), 1));
        }
        else if (variant == GlassVariant.Recessed)
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x18), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.45));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0C), 224, 242, 255), 1));
        }
        else
        {
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x2C), 255, 255, 255), 0));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0E), 234, 246, 255), 0.18));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(0x00, 255, 255, 255), 0.48));
            gloss.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0E), 224, 242, 255), 1));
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
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x96), 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x20), 255, 255, 255), 0.26));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0A), 255, 255, 255), 0.52));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x1E), 232, 244, 255), 0.78));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x74), 240, 248, 255), 1));
        }
        else
        {
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0xEB), 255, 255, 255), 0));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x28), 255, 255, 255), 0.24));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x0C), 255, 255, 255), 0.50));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0x24), 236, 246, 255), 0.76));
            rim.GradientStops.Add(new GradientStop(Color.FromArgb(metrics.ScaleRimAlpha(0xB8), 244, 250, 255), 1));
        }

        rim.Freeze();
        return rim;
    }
}
