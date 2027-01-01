using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LiquidGlass.Skia;
using LiquidGlass.Wpf;
using RollClip.Core;
using SkiaSharp;

namespace RollClip.App;

/// <summary>
/// Renders merging Apple Liquid Glass surfaces using real smooth-min SDF liquid necks via
/// <c>LiquidGlass.Skia.GlassPainter.DrawCalmBar</c> + <see cref="AccessoryFuse"/> +
/// <see cref="FreeButton"/> iOS-measured spring physics.
/// Supports both 3-button metaball clusters (Home &amp; ClipEditor) and expanding pill-to-circle
/// Gooey+ action trays (Library). Zero continuous loop when idle or armed.
/// </summary>
internal sealed class LiquidGlassMergeHost : IDisposable
{
    public enum MergeClusterKind
    {
        TriadMetaball,
        GooeyTray
    }

    private static readonly List<WeakReference<LiquidGlassMergeHost>> Instances = [];

    public static void SyncAll()
    {
        for (var i = Instances.Count - 1; i >= 0; i--)
        {
            if (Instances[i].TryGetTarget(out var host))
                host.SyncStyle();
            else
                Instances.RemoveAt(i);
        }
    }

    public static void ForceRedrawAll()
    {
        for (var i = Instances.Count - 1; i >= 0; i--)
        {
            if (Instances[i].TryGetTarget(out var host))
                host.RenderOnce();
            else
                Instances.RemoveAt(i);
        }
    }

    private readonly FrameworkElement _hostContainer;
    private readonly FrameworkElement _backdrop;
    // Session listeners are weak. Keep callbacks alive with their owner.
    private readonly Action _invalidate;
    private readonly Action<AppleGlassRenderMode> _modeChanged;
    private readonly MergeClusterKind _kind;
    private readonly UIElement[] _legacyPathsToHide;
    private readonly FrameworkElement[] _interactiveButtons;
    private readonly FreeButton[] _buttonSprings;
    private readonly bool[] _buttonDown;
    private readonly Point[] _buttonDownStart;
    private readonly Image _overlayImage;
    private readonly UIElement _overlayElement;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly double _padDip;

    private AppleLiquidGlassSession? _session;
    private GlassBitmap? _bitmap;
    private int _bitmapW;
    private int _bitmapH;
    private bool _active;
    private bool _subscribedRendering;
    private bool _disposed;
    private double _lastAnimationEndSec;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private FrameworkElement? _gooeyTray;
    private double _lastTrayWidth = -1;

    public long RenderCount { get; private set; }
    public bool IsActive => _active;

    public LiquidGlassMergeHost(
        Panel hostContainer,
        FrameworkElement backdrop,
        MergeClusterKind kind,
        UIElement[] legacyPathsToHide,
        FrameworkElement[] interactiveButtons,
        FrameworkElement? gooeyTray = null,
        double padDip = 18.0)
    {
        _hostContainer = hostContainer;
        _backdrop = backdrop;
        _kind = kind;
        _legacyPathsToHide = legacyPathsToHide;
        _interactiveButtons = interactiveButtons;
        _gooeyTray = gooeyTray;
        _padDip = padDip;
        _buttonSprings = new FreeButton[interactiveButtons.Length];
        _buttonDown = new bool[interactiveButtons.Length];
        _buttonDownStart = new Point[interactiveButtons.Length];

        for (var i = 0; i < interactiveButtons.Length; i++)
        {
            var idx = i;
            var btn = interactiveButtons[i];
            var size = Math.Max(32.0, Math.Min(btn.Width > 0 ? btn.Width : 44.0, btn.Height > 0 ? btn.Height : 44.0));
            _buttonSprings[i] = new FreeButton(size, density: 1.0);
            btn.PreviewMouseLeftButtonDown += (s, e) => OnButtonDown(idx, e);
            btn.PreviewMouseMove += (s, e) => OnButtonMove(idx, e);
            btn.PreviewMouseLeftButtonUp += (s, e) => OnButtonUp(idx);
            btn.LostMouseCapture += (s, e) => OnButtonUp(idx);
        }

        _overlayImage = new Image
        {
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            SnapsToDevicePixels = false
        };
        RenderOptions.SetBitmapScalingMode(_overlayImage, BitmapScalingMode.HighQuality);

        if (hostContainer is Canvas)
        {
            Canvas.SetLeft(_overlayImage, -_padDip);
            Canvas.SetTop(_overlayImage, -_padDip);
            _overlayImage.Visibility = Visibility.Collapsed;
            _overlayElement = _overlayImage;
        }
        else
        {
            _overlayElement = new ZeroSizeOverlayHost(_padDip, _padDip, _overlayImage)
            {
                Visibility = Visibility.Collapsed
            };
        }
        Panel.SetZIndex(_overlayElement, -1);
        hostContainer.Children.Insert(0, _overlayElement);

        _hostContainer.SizeChanged += OnSizeChanged;
        _hostContainer.IsVisibleChanged += OnVisibleChanged;

        _session = AppleLiquidGlassSession.GetOrCreate(_backdrop);
        _session.RegisterInvalidationListener(_invalidate = OnBackdropInvalidated);
        _session.RegisterModeListener(_modeChanged = OnModeChanged);

        Instances.Add(new WeakReference<LiquidGlassMergeHost>(this));
        SyncStyle();
    }

    public void PulseButtonForDemo(int buttonIndex, bool down)
    {
        if (_disposed || !_active || buttonIndex < 0 || buttonIndex >= _buttonSprings.Length)
            return;

        var now = _clock.Elapsed.TotalSeconds;
        if (down)
        {
            _buttonDown[buttonIndex] = true;
            _buttonSprings[buttonIndex].Down(now);
            _buttonSprings[buttonIndex].Move(now, buttonIndex == 0 ? -10 : 10, 0);
        }
        else
        {
            _buttonDown[buttonIndex] = false;
            _buttonSprings[buttonIndex].Up(now);
        }
        _lastAnimationEndSec = now + 0.65;
        EnsureRenderingLoop();
    }

    public void NotifyGooeyTrayAnimating(double durationSeconds = 0.70)
    {
        if (_disposed || !_active)
            return;
        _lastAnimationEndSec = Math.Max(_lastAnimationEndSec, _clock.Elapsed.TotalSeconds + durationSeconds);
        EnsureRenderingLoop();
    }

    public void SyncStyle()
    {
        if (_disposed)
            return;

        var wantActive = ChromeGlass.ActiveStyleProfile == GlassStyleProfile.AppleLiquidGlass &&
                         !ChromeGlass.ReduceTransparency;

        if (!wantActive)
        {
            if (_active)
            {
                _active = false;
                StopRenderingLoop();
                _overlayElement.Visibility = Visibility.Collapsed;
                foreach (var legacy in _legacyPathsToHide)
                    legacy.Visibility = Visibility.Visible;
            }
            return;
        }

        _active = true;
        foreach (var legacy in _legacyPathsToHide)
            legacy.Visibility = Visibility.Collapsed;
        _overlayElement.Visibility = Visibility.Visible;
        RenderOnce();
    }

    private void OnButtonDown(int idx, MouseButtonEventArgs e)
    {
        if (!_active || _disposed || _session?.RenderMode != AppleGlassRenderMode.Interactive)
            return;
        _buttonDown[idx] = true;
        _buttonDownStart[idx] = e.GetPosition(_hostContainer);
        var now = _clock.Elapsed.TotalSeconds;
        _buttonSprings[idx].Down(now);
        _lastAnimationEndSec = now + 0.45;
        EnsureRenderingLoop();
    }

    private void OnButtonMove(int idx, MouseEventArgs e)
    {
        if (!_active || _disposed || !_buttonDown[idx])
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            OnButtonUp(idx);
            return;
        }
        var p = e.GetPosition(_hostContainer);
        var start = _buttonDownStart[idx];
        var now = _clock.Elapsed.TotalSeconds;
        _buttonSprings[idx].Move(now, p.X - start.X, p.Y - start.Y);
        _lastAnimationEndSec = now + 0.35;
        EnsureRenderingLoop();
    }

    private void OnButtonUp(int idx)
    {
        if (!_buttonDown[idx])
            return;
        _buttonDown[idx] = false;
        var now = _clock.Elapsed.TotalSeconds;
        _buttonSprings[idx].Up(now);
        _lastAnimationEndSec = now + 0.70;
        EnsureRenderingLoop();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_active && !_disposed)
            RenderOnce();
    }

    private void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_active || _disposed)
            return;
        if (e.NewValue is true)
            RenderOnce();
        else
            StopRenderingLoop();
    }

    private void OnBackdropInvalidated()
    {
        if (_active && !_disposed)
            RenderOnce();
    }

    private void OnModeChanged(AppleGlassRenderMode mode)
    {
        if (mode != AppleGlassRenderMode.Interactive)
        {
            Array.Clear(_buttonDown);
            StopRenderingLoop();
        }
    }

    private void EnsureRenderingLoop()
    {
        if (_subscribedRendering || _disposed || !_active)
            return;
        if (_session?.RenderMode != AppleGlassRenderMode.Interactive)
            return;
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
        _subscribedRendering = true;
    }

    private void StopRenderingLoop()
    {
        if (!_subscribedRendering)
            return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribedRendering = false;
        _lastRenderingTime = TimeSpan.MinValue;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_disposed || !_active || _session?.RenderMode != AppleGlassRenderMode.Interactive)
        {
            StopRenderingLoop();
            return;
        }
        if (e is RenderingEventArgs ra)
        {
            if (ra.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = ra.RenderingTime;
        }

        RenderOnce();
        // Move and release rearm the clock. A stationary hold needs no raster loop.
        var trayMoving = _gooeyTray is not null && Math.Abs(_gooeyTray.ActualWidth - _lastTrayWidth) > 0.25;
        if (_gooeyTray is not null)
            _lastTrayWidth = _gooeyTray.ActualWidth;

        if (!trayMoving && _clock.Elapsed.TotalSeconds > _lastAnimationEndSec)
            StopRenderingLoop();
    }

    private void RenderOnce()
    {
        if (_disposed || !_active || _session is null || _session.RenderMode == AppleGlassRenderMode.Stopped)
            return;
        if (!_hostContainer.IsVisible || _hostContainer.ActualWidth < 8 || _hostContainer.ActualHeight < 8)
            return;
        if (PresentationSource.FromVisual(_hostContainer) is null || PresentationSource.FromVisual(_backdrop) is null)
            return;

        Point hostOrigin;
        try
        {
            hostOrigin = _hostContainer.TransformToVisual(_backdrop).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var scale = (float)AppleLiquidGlassSession.ResolveDpiScale(_hostContainer);
        var hostW = _hostContainer.ActualWidth;
        var hostH = _hostContainer.ActualHeight;
        var bmpW = Math.Max(4, (int)Math.Ceiling((hostW + _padDip * 2) * scale));
        var bmpH = Math.Max(4, (int)Math.Ceiling((hostH + _padDip * 2) * scale));

        if (_hostContainer is Canvas)
        {
            _overlayImage.Width = hostW + _padDip * 2;
            _overlayImage.Height = hostH + _padDip * 2;
        }

        if (_bitmap is null || _bitmapW != bmpW || _bitmapH != bmpH)
        {
            _bitmap = new GlassBitmap(bmpW, bmpH, scale);
            _overlayImage.Source = _bitmap.Bitmap;
            _bitmapW = bmpW;
            _bitmapH = bmpH;
        }

        var now = _clock.Elapsed.TotalSeconds;
        var originX = hostOrigin.X - _padDip;
        var originY = hostOrigin.Y - _padDip;

        if (_session.RenderCustom(_bitmap, originX, originY, (painter, canvas, s) =>
        {
            var opts = new GlassSurfaceOptions(
                Dark: true,
                TintAmount: 36f,
                Density: s,
                Materialize: 1f,
                ReducedTransparency: 0f,
                IncreasedContrast: 0f,
                LightX: AppleLiquidGlassSpec.RestLightX,
                LightY: AppleLiquidGlassSpec.RestLightY);

            if (_kind == MergeClusterKind.TriadMetaball && _interactiveButtons.Length >= 3)
            {
                DrawTriadMetaball(painter, canvas, hostOrigin, hostW, hostH, s, now, opts);
            }
            else if (_kind == MergeClusterKind.GooeyTray && _interactiveButtons.Length >= 1)
            {
                DrawGooeyTray(painter, canvas, hostOrigin, hostW, hostH, s, now, opts);
            }
        }))
        {
            RenderCount++;
        }
    }

    private void DrawTriadMetaball(
        GlassPainter painter,
        SKCanvas canvas,
        Point hostOrigin,
        double hostW,
        double hostH,
        float scale,
        double now,
        GlassSurfaceOptions opts)
    {
        // Center button is the anchor bar; left and right buttons fuse into it with real smooth-min SDF necks.
        var centerBtn = _interactiveButtons[1];
        var leftBtn = _interactiveButtons[0];
        var rightBtn = _interactiveButtons[2];

        var centerOrigin = SafeRelativeOrigin(centerBtn, _hostContainer);
        var leftOrigin = SafeRelativeOrigin(leftBtn, _hostContainer);
        var rightOrigin = SafeRelativeOrigin(rightBtn, _hostContainer);

        var centerRect = SKRect.Create(
            (float)((hostOrigin.X + centerOrigin.X - 4) * scale),
            (float)((hostOrigin.Y + centerOrigin.Y - 4) * scale),
            (float)((centerBtn.ActualWidth + 8) * scale),
            (float)((centerBtn.ActualHeight + 8) * scale));

        var leftTransform = _buttonSprings[0].Sample(now);
        var centerTransform = _buttonSprings[1].Sample(now);
        var rightTransform = _buttonSprings[2].Sample(now);

        var leftLocal = new RectD(
            (leftOrigin.X - (centerOrigin.X - 4)) * scale,
            (leftOrigin.Y - (centerOrigin.Y - 4)) * scale,
            leftBtn.ActualWidth * scale,
            leftBtn.ActualHeight * scale);
        var rightLocal = new RectD(
            (rightOrigin.X - (centerOrigin.X - 4)) * scale,
            (rightOrigin.Y - (centerOrigin.Y - 4)) * scale,
            rightBtn.ActualWidth * scale,
            rightBtn.ActualHeight * scale);

        var smoothing = Math.Max(14.0, hostH * 0.24) * scale;
        var leftFuse = AccessoryFuse.Compute(centerRect.Width, centerRect.Height, leftLocal, leftTransform, smoothing * (1 + 0.36 * Math.Max(leftTransform.Glow, centerTransform.Glow)));
        var rightFuse = AccessoryFuse.Compute(centerRect.Width, centerRect.Height, rightLocal, rightTransform, smoothing * (1 + 0.36 * Math.Max(rightTransform.Glow, centerTransform.Glow)));

        // Two-pass smooth-min SDF fusion: left+center neck and right+center neck, sharing one backdrop!
        var activeTouch = (float)Math.Max(Math.Max(leftTransform.Glow, centerTransform.Glow), rightTransform.Glow);
        var scaledBar = opts with { TintAmount = 32f };

        // AccessoryFuse describes one neighbour per pass. Split at the
        // neutral centre so the shared bar is never blended over itself.
        var clip = canvas.LocalClipBounds;
        var seam = centerRect.MidX;
        var formation = Math.Clamp(activeTouch * 0.85f, 0f, 1f);
        canvas.Save();
        canvas.ClipRect(new SKRect(clip.Left, clip.Top, seam, clip.Bottom), SKClipOperation.Intersect, false);
        painter.DrawCalmBar(canvas, centerRect, formation, scaledBar, touch: activeTouch, clear: false, fuse: leftFuse);
        canvas.Restore();
        canvas.Save();
        canvas.ClipRect(new SKRect(seam, clip.Top, clip.Right, clip.Bottom), SKClipOperation.Intersect, false);
        painter.DrawCalmBar(canvas, centerRect, formation, scaledBar, touch: activeTouch, clear: false, fuse: rightFuse);
        canvas.Restore();
    }

    private void DrawGooeyTray(
        GlassPainter painter,
        SKCanvas canvas,
        Point hostOrigin,
        double hostW,
        double hostH,
        float scale,
        double now,
        GlassSurfaceOptions opts)
    {
        var plusBtn = _interactiveButtons[0];
        var plusOrigin = SafeRelativeOrigin(plusBtn, _hostContainer);
        var plusTransform = _buttonSprings[0].Sample(now);

        var trayW = _gooeyTray?.ActualWidth ?? 0.0;
        var expansion = Math.Clamp(trayW / 200.0, 0.0, 1.0);
        // A smooth first derivative at both ends avoids a snap at detachment.
        expansion = expansion * expansion * (3 - 2 * expansion);
        var barH = Math.Max(30.0, hostH);
        var barRect = SKRect.Create(
            (float)(hostOrigin.X * scale),
            (float)(hostOrigin.Y * scale),
            (float)(hostW * scale),
            (float)(barH * scale));

        var gap = Math.Max(0.0, 6.0 * (1.0 - expansion));
        var neckStrength = AppleLiquidGlassSpec.ComputeMergeNeckStrength(gap, 22.0, Math.Max(expansion, plusTransform.Glow));
        var smoothing = (10.0 + 14.0 * neckStrength) * scale;

        var plusLocal = new RectD(
            plusOrigin.X * scale,
            plusOrigin.Y * scale,
            Math.Max(26.0, plusBtn.ActualWidth) * scale,
            Math.Max(26.0, plusBtn.ActualHeight) * scale);
        var fuse = AccessoryFuse.Compute(barRect.Width, barRect.Height, plusLocal, plusTransform, smoothing);

        painter.DrawCalmBar(canvas, barRect, formation: (float)(expansion * 0.45), opts, touch: (float)plusTransform.Glow, clear: false, fuse: fuse);
    }

    private static Point SafeRelativeOrigin(FrameworkElement child, FrameworkElement ancestor)
    {
        try
        {
            return child.TransformToVisual(ancestor).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return new Point(0, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopRenderingLoop();
        _hostContainer.SizeChanged -= OnSizeChanged;
        _hostContainer.IsVisibleChanged -= OnVisibleChanged;
        _bitmap = null;
        _overlayImage.Source = null;
        (_hostContainer as Panel)?.Children.Remove(_overlayElement);
    }
}
