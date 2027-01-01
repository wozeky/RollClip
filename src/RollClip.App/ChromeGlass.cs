using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using LiquidGlass.Skia;
using LiquidGlass.Wpf;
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

        LiquidGlassMergeHost.SyncAll();
        FoldEdge.RefreshAll();
    }

    internal static void ForceAppleGlassRedrawAll()
    {
        for (var i = LiveInstances.Count - 1; i >= 0; i--)
        {
            if (LiveInstances[i].TryGetTarget(out var instance))
                instance.ForceAppleGlassRedraw();
            else
                LiveInstances.RemoveAt(i);
        }

        LiquidGlassMergeHost.ForceRedrawAll();
    }

    private const double ApplePadDip = 6.0;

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

    // LiquidGlass.Wpf (SkiaSharp SkSL) state — null/inactive in legacy styles.
    private bool _externalMaterialSuppressed;
    private bool _applePipelineActive;
    private AppleLiquidGlassSession? _appleSession;
    private GlassBitmap? _appleBitmap;
    private bool _restingBitmapValid;
    private Image? _appleImage;
    private int _appleBitmapW;
    private int _appleBitmapH;
    private CalmInteraction? _calmInteraction;
    private readonly Stopwatch _appleClock = Stopwatch.StartNew();
    private bool _appleRenderingSubscribed;
    private TimeSpan _appleLastRenderTime = TimeSpan.MinValue;
    private float _appleLightX = AppleLiquidGlassSpec.RestLightX;
    private float _appleLightY = AppleLiquidGlassSpec.RestLightY;
    private Point _applePressStart;
    // The session holds weak references to delegates, not to their targets.
    // Keep callbacks alive as long as this control is using the session.
    private Action? _backdropChanged;
    private Action<AppleGlassRenderMode>? _modeChanged;

    internal void SetExternalMaterialSuppressed(bool suppressed)
    {
        if (_externalMaterialSuppressed == suppressed)
            return;
        _externalMaterialSuppressed = suppressed;
        UpdateMaterial();
    }

    internal void ForceAppleGlassRedraw()
    {
        if (_applePipelineActive && !_externalMaterialSuppressed)
            RenderAppleGlass(force: true);
    }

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
            if (_applePipelineActive)
            {
                RebuildCalmInteractionGeometry();
                RenderAppleGlass(force: true);
            }
        };
        Unloaded += (_, _) =>
        {
            if (_layoutSubscribed)
            {
                LayoutUpdated -= OnLayoutUpdated;
                _layoutSubscribed = false;
            }
            _backdropSettleTimer?.Stop();
            StopAppleRenderingLoop();
            _isHovered = false;
            ReleaseFold();
            _isPressed = false;
            MotionCraft.Springs.Cancel(this, "PressGlow");
            ApplyPressGlowOpacity(0.0);
        };
        SizeChanged += (_, _) =>
        {
            UpdateClip();
            UpdateBackdropViewbox(force: true);
            UpdateLensOptics();
            if (_applePipelineActive)
            {
                RebuildCalmInteractionGeometry();
                RenderAppleGlass(force: true);
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                UpdateBackdropViewbox(force: true);
                UpdateLensOptics();
                if (_applePipelineActive)
                {
                    RebuildCalmInteractionGeometry();
                    RenderAppleGlass(force: true);
                }
            }
            else
            {
                _backdropSettleTimer?.Stop();
                StopAppleRenderingLoop();
                _isHovered = false;
                ReleaseFold();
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
        if (_applePipelineActive && IsVisible && IsArrangeValid &&
            _appleSession?.RenderMode == AppleGlassRenderMode.Interactive &&
            _appleImage?.Effect is LiquidGlassEffect { Raw: VisualBrush } &&
            FindCommonVisualAncestor(_appleSession.Backdrop) is not null)
        {
            BindRestingFold(new Rect(RenderSize));
            return;
        }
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

    internal bool HasRestingFold =>
        _appleImage?.Effect is LiquidGlassEffect { Raw: VisualBrush brush, DepthEffect: 1.0 } &&
        brush.Visual is not null && ReferenceEquals(brush.Visual, _appleSession?.Backdrop);

    private void ReleaseFold()
    {
        if (_appleImage?.Effect is LiquidGlassEffect shell)
        {
            shell.DepthEffect = 0;
            shell.Raw = null;
        }
    }

    // The fully formed fold is the material's resting state. Pointer events
    // still animate highlights and deformation, never the refraction strength.
    internal static void TrackStage(AppleLiquidGlassSession session)
    {
        foreach (var weak in LiveInstances)
        {
            if (!weak.TryGetTarget(out var face) || face._appleSession != session ||
                !face.IsVisible || !face.IsArrangeValid ||
                face._appleImage?.Effect is not LiquidGlassEffect { Raw: VisualBrush } shell ||
                face.FindCommonVisualAncestor(session.Backdrop) is null) continue;
            var local = new Rect(face.RenderSize);
            local.Inflate(ApplePadDip, ApplePadDip);
            shell.MapStage(face.TransformToVisual(session.Backdrop).TransformBounds(local),
                session.Backdrop);
        }
        FoldEdge.RefreshSession(session);
    }

    private void BindRestingFold(Rect box)
    {
        if (_appleImage?.Effect is not LiquidGlassEffect shell)
            return;
        if (_appleSession?.RenderMode != AppleGlassRenderMode.Interactive ||
            MotionCraft.CaptureActive)
        {
            ReleaseFold();
            return;
        }

        var local = new Rect(box.Size);
        local.Inflate(ApplePadDip, ApplePadDip);
        var stage = _appleSession.Backdrop;
        shell.MapStage(TransformToVisual(stage).TransformBounds(local), stage);
        shell.DepthEffect = 1.0;
    }

    private void OnPointerEnter(object sender, MouseEventArgs e)
    {
        _isHovered = true;
        var pos = e.GetPosition(this);
        UpdatePressGlowPosition(pos);
        AnimatePressGlow(target: _isPressed ? 0.92 : 0.46, entering: true);
        if (_applePipelineActive && _appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
        {
            UpdateAppleLightFromPointer(pos, influence: 0.72);
            if (_appleImage?.Effect is LiquidGlassEffect shell)
                shell.OpticsParams = new Point(_appleLightX, _appleLightY);
            else
                RenderAppleGlass(force: true);
        }
    }

    private void OnPointerMove(object sender, MouseEventArgs e)
    {
        if (MotionCraft.CaptureActive || (!_isHovered && !_isPressed))
            return;
        var pos = e.GetPosition(this);
        UpdatePressGlowPosition(pos);

        if (_applePipelineActive && _appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
        {
            var prevLx = _appleLightX;
            var prevLy = _appleLightY;
            UpdateAppleLightFromPointer(pos, influence: _isPressed ? 1.0 : 0.72);
            if (_isPressed && _calmInteraction is not null && e.LeftButton == MouseButtonState.Pressed)
            {
                _calmInteraction.Press(_appleClock.Elapsed.TotalSeconds, pos.X - _applePressStart.X, pos.Y - _applePressStart.Y);
                EnsureAppleRenderingLoop();
            }
            else if (_appleImage?.Effect is LiquidGlassEffect shell)
            {
                // Pointer motion changes a shader constant, not the Skia bitmap.
                shell.OpticsParams = new Point(_appleLightX, _appleLightY);
            }
            else if (Math.Abs(_appleLightX - prevLx) >= 0.04f || Math.Abs(_appleLightY - prevLy) >= 0.04f)
            {
                RenderAppleGlass(force: true);
            }
        }
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs e)
    {
        _isPressed = true;
        var pos = e.GetPosition(this);
        _applePressStart = pos;
        UpdatePressGlowPosition(pos);
        AnimatePressGlow(target: 0.92, entering: true);

        if (_applePipelineActive && _appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
        {
            UpdateAppleLightFromPointer(pos, influence: 1.0);
            if (_calmInteraction is not null)
            {
                _calmInteraction.Press(_appleClock.Elapsed.TotalSeconds, 0, 0);
                EnsureAppleRenderingLoop();
            }
            else
            {
                RenderAppleGlass(force: true);
            }
        }
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPressed)
            return;
        _isPressed = false;
        AnimatePressGlow(target: _isHovered ? 0.46 : 0.0, entering: false);

        if (_applePipelineActive && _calmInteraction is not null && _appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
        {
            _calmInteraction.Release(_appleClock.Elapsed.TotalSeconds);
            EnsureAppleRenderingLoop();
        }
    }

    private void OnPointerCancel(object sender, MouseEventArgs e)
    {
        if (!_isPressed)
            return;
        _isPressed = false;
        AnimatePressGlow(target: _isHovered ? 0.46 : 0.0, entering: false);

        if (_applePipelineActive && _calmInteraction is not null)
        {
            _calmInteraction.Release(_appleClock.Elapsed.TotalSeconds);
            if (_appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
                EnsureAppleRenderingLoop();
        }
    }

    private void OnPointerLeave(object sender, MouseEventArgs e)
    {
        _isHovered = false;
        _isPressed = false;
        AnimatePressGlow(target: 0.0, entering: false);

        if (_applePipelineActive)
        {
            _appleLightX = AppleLiquidGlassSpec.RestLightX;
            _appleLightY = AppleLiquidGlassSpec.RestLightY;
            if (_calmInteraction is not null && _appleSession?.RenderMode == AppleGlassRenderMode.Interactive)
            {
                _calmInteraction.Release(_appleClock.Elapsed.TotalSeconds);
                EnsureAppleRenderingLoop();
            }
            else
            {
                RenderAppleGlass(force: true);
            }
        }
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
        if (_applePipelineActive)
        {
            _material.Clip = null;
            return;
        }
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
        StopAppleRenderingLoop();
        _applePipelineActive = false;
        ReleaseFold();
        _appleImage = null;
        _appleBitmap = null;
        _appleBitmapW = 0;
        _appleBitmapH = 0;
        UpdateClip();

        var metrics = ActiveMetrics;
        var corner = new CornerRadius(Radius);
        var innerCorner = new CornerRadius(Math.Max(0, Radius - 1.5));

        if (_externalMaterialSuppressed)
            return;

        // Apple Liquid Glass path (shayann07/liquidglass — LiquidGlass.Wpf SkiaSharp SkSL).
        // Renders iOS 26/27 measured refraction, dispersion, Oklab specular bevel, and adaptive tint
        // via a shared window backdrop snapshot. Active only when not in ReduceTransparency.
        if (ActiveStyleProfile == GlassStyleProfile.AppleLiquidGlass &&
            !ReduceTransparency &&
            BackdropTarget is FrameworkElement appleBackdrop)
        {
            var session = AppleLiquidGlassSession.GetOrCreate(appleBackdrop);
            if (_appleSession != session)
            {
                _appleSession = session;
                _backdropChanged = () =>
                {
                    _restingBitmapValid = false;
                    if (_applePipelineActive && !_externalMaterialSuppressed)
                        RenderAppleGlass(force: true);
                };
                _modeChanged = mode =>
                {
                    if (mode != AppleGlassRenderMode.Interactive)
                    {
                        StopAppleRenderingLoop();
                        ReleaseFold();
                    }
                    if (mode == AppleGlassRenderMode.Stopped)
                    {
                        _appleBitmap = null;
                        _appleBitmapW = 0;
                        _appleBitmapH = 0;
                        if (_appleImage is not null)
                            _appleImage.Source = null;
                    }
                    else if (_applePipelineActive && !_externalMaterialSuppressed)
                    {
                        RenderAppleGlass(force: true);
                    }
                };
                session.RegisterInvalidationListener(_backdropChanged);
                session.RegisterModeListener(_modeChanged);
            }

            _applePipelineActive = true;
            _material.Clip = null; // Allow small outer contour / press swell pad around bounds.

            _appleImage = new Image
            {
                Stretch = Stretch.Fill,
                IsHitTestVisible = false,
                SnapsToDevicePixels = false
            };
            if (!ReduceTransparency && !SystemParameters.HighContrast)
                _appleImage.Effect = LiquidGlassEffect.TryCreateShell();
            RenderOptions.SetBitmapScalingMode(_appleImage, BitmapScalingMode.HighQuality);
            _material.Children.Add(new ZeroSizeOverlayHost(ApplePadDip, ApplePadDip, _appleImage));

            // Subtle pointer-tracking radial press illumination (lingers softly on release).
            _pressGlowBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.RelativeToBoundingBox,
                Center = new Point(0.5, 0.5),
                GradientOrigin = new Point(0.5, 0.5),
                RadiusX = 0.58,
                RadiusY = 0.78,
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x3A, 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(0x16, 226, 242, 255), 0.48),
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

            // The measured material already supplies tint and bevel. Avoid
            // painting a diagonal reflection across long horizontal surfaces.
            // Delicate outer hairline rim to sharpen SkSL Oklab bevel definition on dark themes.
            var hairlineRim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            hairlineRim.GradientStops.Add(new GradientStop(Color.FromArgb(Variant == GlassVariant.Elevated ? (byte)0x68 : (byte)0x42, 255, 255, 255), 0));
            hairlineRim.GradientStops.Add(new GradientStop(Color.FromArgb(0x14, 255, 255, 255), 0.5));
            hairlineRim.GradientStops.Add(new GradientStop(Color.FromArgb(Variant == GlassVariant.Elevated ? (byte)0x48 : (byte)0x2C, 226, 242, 255), 1));
            hairlineRim.Freeze();
            _material.Children.Add(new Border
            {
                CornerRadius = corner,
                BorderBrush = hairlineRim,
                BorderThickness = new Thickness(0.65),
                Margin = new Thickness(0.35),
                IsHitTestVisible = false
            });

            // Delicate top specular hairline to complement SkSL Oklab bevel lighting.
            var subtleLip = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            subtleLip.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            subtleLip.GradientStops.Add(new GradientStop(Color.FromArgb(Variant == GlassVariant.Elevated ? (byte)0xA8 : (byte)0x6E, 255, 255, 255), 0.5));
            subtleLip.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            subtleLip.Freeze();
            _material.Children.Add(new Border
            {
                CornerRadius = innerCorner,
                BorderBrush = subtleLip,
                BorderThickness = new Thickness(0, 0.9, 0, 0),
                Margin = new Thickness(1.25),
                IsHitTestVisible = false
            });

            RebuildCalmInteractionGeometry();
            RenderAppleGlass(force: true);
            return;
        }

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

    private void UpdateAppleLightFromPointer(Point position, double influence)
    {
        if (ActualWidth <= 1 || ActualHeight <= 1)
            return;
        var nx = Math.Clamp((position.X / ActualWidth) * 2.0 - 1.0, -1.0, 1.0);
        var ny = Math.Clamp((position.Y / ActualHeight) * 2.0 - 1.0, -1.0, 1.0);
        var (lx, ly) = AppleLiquidGlassSpec.ComputeDynamicLightVector(nx, ny, influence);
        _appleLightX = lx;
        _appleLightY = ly;
    }

    private void RebuildCalmInteractionGeometry()
    {
        if (ActualWidth < 8 || ActualHeight < 8)
            return;
        var geometry = new CalmGeometry(ActualWidth, ActualHeight, Math.Min(Radius, Math.Min(ActualWidth, ActualHeight) * 0.5));
        var reduced = !MotionCraft.CanAnimate;
        if (_calmInteraction is null)
            _calmInteraction = new CalmInteraction(geometry, new CalmOptions(PressScale: 1.028, PressGrowth: 2.0, ReducedMotion: reduced));
        else
            _calmInteraction.Resize(geometry, _appleClock.Elapsed.TotalSeconds);
    }

    private void EnsureAppleRenderingLoop()
    {
        if (_appleRenderingSubscribed || !_applePipelineActive || _appleSession?.RenderMode != AppleGlassRenderMode.Interactive)
            return;
        _appleLastRenderTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnAppleRendering;
        _appleRenderingSubscribed = true;
    }

    private void StopAppleRenderingLoop()
    {
        if (!_appleRenderingSubscribed)
            return;
        CompositionTarget.Rendering -= OnAppleRendering;
        _appleRenderingSubscribed = false;
        _appleLastRenderTime = TimeSpan.MinValue;
    }

    private void OnAppleRendering(object? sender, EventArgs e)
    {
        if (!_applePipelineActive || _appleSession?.RenderMode != AppleGlassRenderMode.Interactive || _calmInteraction is null)
        {
            StopAppleRenderingLoop();
            return;
        }
        if (e is RenderingEventArgs ra)
        {
            if (ra.RenderingTime == _appleLastRenderTime)
                return;
            _appleLastRenderTime = ra.RenderingTime;
        }

        var feedback = _calmInteraction.Sample(_appleClock.Elapsed.TotalSeconds);
        RenderAppleGlass(force: true, feedbackOverride: feedback);
        // A settled hold needs no frames. Move/up restart the interaction.
        if (!feedback.Active)
            StopAppleRenderingLoop();
    }

    private void RenderAppleGlass(bool force, GlassFeedback? feedbackOverride = null)
    {
        if (!_applePipelineActive || _externalMaterialSuppressed || _appleSession is null || _appleImage is null)
            return;
        if (_appleSession.RenderMode == AppleGlassRenderMode.Stopped)
            return;
        if (!IsVisible || ActualWidth < 4 || ActualHeight < 4)
            return;
        if (BackdropTarget is not FrameworkElement target ||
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

        var scale = AppleLiquidGlassSession.ResolveDpiScale(this);
        var bmpW = Math.Max(4, (int)Math.Ceiling((ActualWidth + ApplePadDip * 2) * scale));
        var bmpH = Math.Max(4, (int)Math.Ceiling((ActualHeight + ApplePadDip * 2) * scale));
        if (_appleBitmap is null || _appleBitmapW != bmpW || _appleBitmapH != bmpH)
        {
            _restingBitmapValid = false;
            _appleBitmap = new GlassBitmap(bmpW, bmpH, scale);
            _appleImage.Source = _appleBitmap.Bitmap;
            _appleBitmapW = bmpW;
            _appleBitmapH = bmpH;
        }

        var bounds = new Rect(origin.X, origin.Y, ActualWidth, ActualHeight);
        if (!force && !_lastBackdropRect.IsEmpty &&
            Math.Abs(bounds.X - _lastBackdropRect.X) < 0.5 &&
            Math.Abs(bounds.Y - _lastBackdropRect.Y) < 0.5 &&
            Math.Abs(bounds.Width - _lastBackdropRect.Width) < 0.5 &&
            Math.Abs(bounds.Height - _lastBackdropRect.Height) < 0.5)
            return;

        var sameBounds = _lastBackdropRect == bounds;
        _lastBackdropRect = bounds;

        var mat = AppleLiquidGlassSpec.ResolveSurfaceParams((int)Variant, ReduceTransparency, SystemParameters.HighContrast);
        var options = new GlassSurfaceOptions(
            Dark: mat.Dark,
            TintAmount: mat.TintAmount,
            Density: (float)scale,
            Materialize: 1f,
            ReducedTransparency: mat.ReducedTransparency,
            IncreasedContrast: mat.IncreasedContrast,
            LightX: _appleLightX,
            LightY: _appleLightY);

        var feedback = feedbackOverride ?? (_calmInteraction?.Sample(_appleClock.Elapsed.TotalSeconds));
        var safeRadius = Math.Min(Radius, Math.Min(ActualWidth, ActualHeight) * 0.5);
        if (_appleImage.Effect is LiquidGlassEffect shell)
        {
            shell.SetShellBounds(ActualWidth, ActualHeight, ApplePadDip, safeRadius);
            shell.OpticsParams = new Point(_appleLightX, _appleLightY);
        }
        // Loaded, visibility and size callbacks can request the same expensive
        // Skia body in one tick. Rebind the live layer without repainting it.
        var resting = feedbackOverride is null && !_isPressed && !_isHovered &&
            feedback?.Active != true && _appleImage.Effect is LiquidGlassEffect;
        if (resting && sameBounds && _restingBitmapValid && _appleSession.HasBackdrop)
        {
            BindRestingFold(bounds);
            return;
        }
        _restingBitmapValid = false;
        if (_appleSession.RenderSurfaceIntoBitmap(_appleBitmap, bounds, ApplePadDip, safeRadius, options, feedback))
        {
            _restingBitmapValid = resting;
            BindRestingFold(bounds);
        }
        else
            ReleaseFold();
    }
}
