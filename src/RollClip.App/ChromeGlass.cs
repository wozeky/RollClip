using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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

    public static readonly DependencyProperty CrystalAccentProperty = DependencyProperty.Register(
        nameof(CrystalAccent), typeof(bool), typeof(ChromeGlass), new PropertyMetadata(false, Rebuild));

    public bool CrystalAccent
    {
        get => (bool)GetValue(CrystalAccentProperty);
        set => SetValue(CrystalAccentProperty, value);
    }

    // Keep the frosted body for contrast, with clear optics only around the primary control.
    private GlassProfileMetrics LensMetrics => CrystalAccent && ActiveStyleProfile == GlassStyleProfile.Frosted
        ? GlassProfileMetrics.Resolve(GlassStyleProfile.Crystal, ReduceTransparency)
        : ActiveMetrics;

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
            StopWave();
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
                StopWave();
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

    private static readonly DependencyProperty WaveProgressProperty =
        DependencyProperty.Register("WaveProgress", typeof(double), typeof(ChromeGlass),
            new PropertyMetadata(1d, (d, e) => ((ChromeGlass)d).DrawWave((double)e.NewValue)));

    private RadialGradientBrush? _waveBrush;
    private Point _waveOrigin;
    private bool _motionEnabled;

    internal void SetCaptureMotion(bool enabled)
    {
        var allow = enabled && MotionCraft.CanAnimate && !MotionCraft.CaptureActive;
        if (_motionEnabled == allow)
            return;
        _motionEnabled = allow;
        if (!allow)
        {
            StopWave();
            MotionCraft.Springs.Cancel(this, "PressGlow");
            ApplyPressGlowOpacity(0);
        }
    }

    internal bool StartWave(Point origin)
    {
        if (!_motionEnabled || !MotionCraft.CanAnimate || MotionCraft.CaptureActive ||
            !IsVisible || _waveBrush is null)
            return false;
        _waveOrigin = origin;
        var wave = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(480))
        {
            FillBehavior = FillBehavior.Stop
        };
        BeginAnimation(WaveProgressProperty, wave, HandoffBehavior.SnapshotAndReplace);
        return true;
    }

    private void StopWave()
    {
        if (_waveBrush is null)
            return;
        BeginAnimation(WaveProgressProperty, null);
    }

    // Deterministic phases are also used by the offscreen WPF rendering test.
    internal void RenderWaveFrame(Point origin, double progress)
    {
        _waveOrigin = origin;
        DrawWave(progress);
    }

    private void DrawWave(double progress)
    {
        if (_waveBrush is null)
            return;
        var t = Math.Clamp(progress, 0, 1);
        var radius = 4 + (Math.Max(_waveOrigin.X, ActualWidth - _waveOrigin.X) + 34) * t * (1.55 - 0.55 * t);
        var strength = Math.Min(1, 14 * t) * (1 - t * t);
        _glassEffect?.SetWave(_waveOrigin, radius, strength);
        _waveBrush.Center = _waveBrush.GradientOrigin = _waveOrigin;
        _waveBrush.RadiusX = _waveBrush.RadiusY = radius;
        _waveBrush.Opacity = strength;
    }

    private void OnPointerEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        UpdatePressGlowPosition(e.GetPosition(this));
        AnimatePressGlow(target: _isPressed ? 0.92 : 0.46, entering: true);
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (MotionCraft.CaptureActive || (!_isHovered && !_isPressed))
            return;
        UpdatePressGlowPosition(e.GetPosition(this));
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        _isPressed = true;
        var origin = e.GetPosition(this);
        UpdatePressGlowPosition(origin);
        if (CrystalAccent)
            StartWave(origin);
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
        if (CrystalAccent && _motionEnabled && _glassEffect is { } lens && MotionCraft.CanAnimate && !MotionCraft.CaptureActive)
        {
            // A grazing key light sweeps around the rim without moving text or sampling the desktop again.
            var light = new Vector((nx - 0.5) * 2.0, -1.0 + ny * 0.65);
            light.Normalize();
            lens.LightDirection = new Point(light.X, light.Y);
        }
    }

    private void AnimatePressGlow(double target, bool entering)
    {
        if (_pressGlowBorder is null)
            return;

        if (MotionCraft.CaptureActive || !MotionCraft.CanAnimate || (CrystalAccent && !_motionEnabled))
        {
            MotionCraft.Springs.Cancel(this, "PressGlow");
            if (MotionCraft.CaptureActive || (CrystalAccent && !_motionEnabled))
                target = 0;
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
        if (_glowOpacity <= 0.001 && CrystalAccent && _glassEffect is { } lens)
            lens.LightDirection = LiquidGlassEffect.RestLight;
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

        // The capture control has a layout scale. Transform the bleed too, otherwise
        // the background shifts under the lens when the control is scaled.
        const double bleed = 28;
        Rect rect;
        try
        {
            rect = TransformToVisual(target).TransformBounds(
                new Rect(-bleed, -bleed, ActualWidth + bleed * 2, ActualHeight + bleed * 2));
        }
        catch (InvalidOperationException)
        {
            return;
        }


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

        var metrics = LensMetrics;
        var bevelWidth = Variant == GlassVariant.Surface
            ? Math.Clamp(Math.Min(w, h) * 0.20, 24, 48)
            : Math.Clamp(Math.Min(w, h) * 0.14, 4, 8);
        var refractionFactor = Variant == GlassVariant.Elevated ? 1.12 : Variant == GlassVariant.Recessed ? 0.68 : 0.88;
        var baseDispersionPx = Variant == GlassVariant.Surface ? 1.2 : 0.42;
        var baseRimIntensity = Variant == GlassVariant.Elevated ? 1.48 : Variant == GlassVariant.Recessed ? 0.84 : 1.18;
        var depthScale = Variant == GlassVariant.Elevated ? 1.25 : Variant == GlassVariant.Recessed ? 0.78 : 1.05;

        _glassEffect.UpdateGeometry(
            w,
            h,
            Radius,
            bevelWidth,
            Math.Min(bevelWidth * refractionFactor * metrics.RefractionMultiplier, Variant == GlassVariant.Surface ? 48 : 10),
            baseDispersionPx * metrics.DispersionMultiplier,
            baseRimIntensity * metrics.RimMultiplier,
            metrics.DepthEffect * depthScale);
    }

    private void UpdateMaterial()
    {
        if (_material is null)
            return;
        StopWave();
        _waveBrush = null;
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
        // Only the small cradle retains local optics over live glass. Its input is
        // the existing WPF backdrop, never a second desktop capture.
        if (metrics.EnableOpticalPipeline && (CrystalAccent || !LiveDesktopGlassActive) && BackdropTarget is { } target)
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
            var effectiveBlur = BlurRadius * LensMetrics.BlurMultiplier;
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

            _glassEffect = LiquidGlassEffect.TryCreate(CrystalAccent);
            var lensHost = new Grid
            {
                ClipToBounds = true,
                Background = BackdropFallbackBrush,
                Opacity = LiveDesktopGlassActive ? 0.50 : Variant == GlassVariant.Recessed ? 0.92 : 1.0,
                Effect = _glassEffect
            };
            lensHost.Children.Add(backdropBorder);
            _material.Children.Add(lensHost);

            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
        }

        // 1. Clear Liquid Glass body coating (light localized veil over live desktop glass; solid when ReduceTransparency)
        _material.Children.Add(new Border
        {
            CornerRadius = corner,
            Background = BuildBodyBrush(Variant, metrics, LiveDesktopGlassActive && !CrystalAccent)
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
            BorderBrush = BuildRimBrush(Variant, LensMetrics),
            BorderThickness = new Thickness(1.15),
            Margin = new Thickness(0.5)
        });

        // 4a. Inner 1px top specular light lip
        var highlight = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0)
        };
        var topPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x6C : Variant == GlassVariant.Elevated ? (byte)0xE8 : (byte)0xB8);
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
        var botPeak = metrics.ScaleRimAlpha(Variant == GlassVariant.Recessed ? (byte)0x3E : Variant == GlassVariant.Elevated ? (byte)0x9A : (byte)0x68);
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
            RadiusX = CrystalAccent ? 0.24 : 0.54,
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
            BorderBrush = CrystalAccent && metrics.EnableOpticalPipeline ? _pressGlowBrush : null,
            BorderThickness = CrystalAccent ? new Thickness(1.5) : default,
            Opacity = _glowOpacity,
            Visibility = _glowOpacity > 0.001 ? Visibility.Visible : Visibility.Collapsed,
            IsHitTestVisible = false
        };
        _material.Children.Add(_pressGlowBorder);

        if (CrystalAccent && metrics.EnableOpticalPipeline)
        {
            // Keep the crest visible even on uniform backgrounds and software rendering.
            _waveBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Opacity = 0,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 116, 183, 255), 0.62),
                    new GradientStop(Color.FromArgb(88, 102, 166, 248), 0.84),
                    new GradientStop(Color.FromArgb(188, 220, 249, 255), 0.92),
                    new GradientStop(Color.FromArgb(32, 119, 187, 255), 0.95),
                    new GradientStop(Color.FromArgb(0, 119, 187, 255), 1)
                }
            };
            _material.Children.Add(new Border { Background = _waveBrush });
        }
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
