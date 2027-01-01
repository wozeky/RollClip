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
/// Integrates <c>LiquidGlass.Skia.CalmNavigation</c> and <see cref="CalmSelectorController"/>
/// into RollClip's floating top navigation bar (<c>Home | Library | Settings</c>) when
/// <see cref="GlassStyleProfile.AppleLiquidGlass"/> is active. Renders the bar and its lifted
/// draggable lens through the shared <see cref="AppleLiquidGlassSession"/> so the lens refracts
/// the bar itself in real time. Unsubscribes immediately when settled (0 Hz idle).
/// </summary>
internal sealed class AppleLiquidNavController : IDisposable
{
    private const double PadX = 24.0;
    private const double PadY = 18.0;

    private readonly Grid _track;
    private readonly Border _legacyThumb;
    private readonly ChromeGlass _navGlass;
    private readonly FrameworkElement _backdrop;
    // Session listeners are weak. Keep callbacks alive with their owner.
    private readonly Action _invalidate;
    private readonly Action<AppleGlassRenderMode> _modeChanged;
    private readonly Func<int> _getActiveIndex;
    private readonly Action<int> _onSelectIndex;
    private readonly Func<bool> _isMotionAllowed;
    private readonly Image _overlayImage;
    private readonly ZeroSizeOverlayHost _overlayHost;
    private readonly Stopwatch _clock = Stopwatch.StartNew();

    private AppleLiquidGlassSession? _session;
    private GlassBitmap? _bitmap;
    private SKImage? _throughImage;
    private SKImage? _barTile;
    private Rect _tileBounds = Rect.Empty;
    private double _tileScale;
    private float _throughFormation = -1f;
    private float _throughTouch = -1f;
    private CalmNavigation? _navigation;
    private CalmSelectorBar? _bar;
    private int _activeIndex;
    private bool _active;
    private bool _subscribedRendering;
    private bool _pointerDown;
    private bool _disposed;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
    private int _renderWidthPx;
    private int _renderHeightPx;

    public bool IsActive => _active;
    public double LastFormation => _navigation?.Controller.Formation ?? 0.0;
    public double LastCentreX => _navigation?.Controller.CentreX ?? 0.0;
    public bool IsHeld => _navigation?.Controller.IsHeld ?? false;
    public long RenderCount { get; private set; }

    public AppleLiquidNavController(
        ChromeGlass navGlass,
        Grid track,
        Border legacyThumb,
        FrameworkElement backdrop,
        Func<int> getActiveIndex,
        Action<int> onSelectIndex,
        Func<bool> isMotionAllowed)
    {
        _navGlass = navGlass;
        _track = track;
        _legacyThumb = legacyThumb;
        _backdrop = backdrop;
        _getActiveIndex = getActiveIndex;
        _onSelectIndex = onSelectIndex;
        _isMotionAllowed = isMotionAllowed;

        _overlayImage = new Image
        {
            Stretch = Stretch.Fill,
            IsHitTestVisible = false,
            SnapsToDevicePixels = false
        };
        RenderOptions.SetBitmapScalingMode(_overlayImage, BitmapScalingMode.HighQuality);
        _overlayHost = new ZeroSizeOverlayHost(PadX, PadY, _overlayImage)
        {
            Visibility = Visibility.Collapsed
        };
        Panel.SetZIndex(_overlayHost, -1);
        _track.Children.Insert(0, _overlayHost);

        _track.SizeChanged += OnTrackSizeChanged;
        _track.PreviewMouseLeftButtonDown += OnPreviewMouseDown;
        _track.PreviewMouseMove += OnPreviewMouseMove;
        _track.PreviewMouseLeftButtonUp += OnPreviewMouseUp;
        _track.LostMouseCapture += OnLostMouseCapture;

        _session = AppleLiquidGlassSession.GetOrCreate(_backdrop);
        _session.RegisterInvalidationListener(_invalidate = OnBackdropInvalidated);
        _session.RegisterModeListener(_modeChanged = OnRenderModeChanged);
    }

    public void SyncState(bool enableAppleLiquidGlass)
    {
        if (_disposed)
            return;

        if (!enableAppleLiquidGlass)
        {
            if (_active)
            {
                _active = false;
                StopRenderingLoop();
                _overlayHost.Visibility = Visibility.Collapsed;
                _legacyThumb.Visibility = Visibility.Visible;
                _navGlass.SetExternalMaterialSuppressed(false);
                ReleaseCachedThrough();
            }
            return;
        }

        _active = true;
        _legacyThumb.Visibility = Visibility.Collapsed;
        _navGlass.SetExternalMaterialSuppressed(true);
        _overlayHost.Visibility = Visibility.Visible;

        RebuildBarIfNeeded(forceIndex: _getActiveIndex());
        _navigation?.SetMotion(_isMotionAllowed());
        RenderOnce();
    }

    public void NotifyTabSelected(int index, bool animate)
    {
        if (_disposed || !_active)
            return;

        _activeIndex = Math.Clamp(index, 0, 2);
        RebuildBarIfNeeded(forceIndex: null);
        if (_navigation is null)
            return;

        _navigation.SetMotion(animate && _isMotionAllowed());
        if (animate && _isMotionAllowed())
        {
            _navigation.Select(_activeIndex);
            EnsureRenderingLoop();
        }
        else
        {
            _navigation.Controller.SnapToRest(_activeIndex);
            RenderOnce();
        }
    }

    public void ForceRender()
    {
        if (_disposed || !_active)
            return;
        RebuildBarIfNeeded(forceIndex: _getActiveIndex());
        RenderOnce();
    }

    /// <summary>
    /// Programmatically exercises the real <see cref="CalmNavigation"/> hold, drag, lens formation,
    /// and release sequence for <c>--motion-demo</c> and <c>--glass-bench</c>.
    /// </summary>
    public async Task DemoDragToAsync(int targetIndex, Action? onMidDragSnapshot = null)
    {
        if (_disposed || !_active)
            return;

        RebuildBarIfNeeded(forceIndex: _getActiveIndex());
        if (_navigation is null || _bar is null)
            return;

        _navigation.SetMotion(true);
        var startIndex = _getActiveIndex();
        var startX = _bar.CentreOf(startIndex);
        var endX = _bar.CentreOf(Math.Clamp(targetIndex, 0, 2));
        var centerY = _bar.Height * 0.5;
        var t0 = _clock.Elapsed.TotalSeconds;

        _navigation.Down(startX, centerY, t0);
        EnsureRenderingLoop();
        // Hold long enough for iOS-measured press formation (120-180 ms) to lift the lens above the bar.
        await Task.Delay(210);

        const int steps = 16;
        for (var i = 1; i <= steps; i++)
        {
            var progress = i / (double)steps;
            var x = startX + (endX - startX) * progress;
            _navigation.Move(x, centerY, _clock.Elapsed.TotalSeconds);
            _navigation.Frame(_clock.Elapsed.TotalSeconds);
            RenderOnce();

            if (i == steps / 2)
                onMidDragSnapshot?.Invoke();

            await Task.Delay(18);
        }

        _navigation.Up(endX, centerY, _clock.Elapsed.TotalSeconds);
        EnsureRenderingLoop();
        await Task.Delay(260);
    }

    public void HoldAtMidpointForCapture(int fromIndex, int toIndex)
    {
        if (_disposed || !_active)
            return;

        RebuildBarIfNeeded(forceIndex: fromIndex);
        if (_navigation is null || _bar is null)
            return;

        _navigation.SetMotion(true);
        var startX = _bar.CentreOf(Math.Clamp(fromIndex, 0, 2));
        var endX = _bar.CentreOf(Math.Clamp(toIndex, 0, 2));
        var midX = (startX + endX) * 0.5;
        var y = _bar.Height * 0.5;
        var t = _clock.Elapsed.TotalSeconds;

        _navigation.Down(startX, y, t);
        for (var i = 1; i <= 14; i++)
        {
            t += 0.016;
            _navigation.Frame(t);
        }
        for (var i = 1; i <= 12; i++)
        {
            t += 0.016;
            var x = startX + (midX - startX) * (i / 12.0);
            _navigation.Move(x, y, t);
            _navigation.Frame(t);
        }
        RenderOnce();
    }

    private void RebuildBarIfNeeded(int? forceIndex)
    {
        if (_track.ActualWidth < 20 || _track.ActualHeight < 12)
            return;

        var scale = AppleLiquidGlassSession.ResolveDpiScale(_track);
        var wPx = _track.ActualWidth * scale;
        var hPx = _track.ActualHeight * scale;
        var needsRebuild = _bar is null ||
            Math.Abs(_bar.Width - wPx) > 1.0 ||
            Math.Abs(_bar.Height - hPx) > 1.0 ||
            Math.Abs(_bar.Density - scale) > 0.01;

        if (!needsRebuild)
        {
            if (forceIndex is { } fi && !_pointerDown && _navigation is not null && fi != _activeIndex)
            {
                _activeIndex = Math.Clamp(fi, 0, 2);
                _navigation.Controller.SnapToRest(_activeIndex);
            }
            return;
        }

        _activeIndex = Math.Clamp(forceIndex ?? _getActiveIndex(), 0, 2);
        _bar = CalmSelectorBar.Create(
            width: wPx,
            height: hPx,
            count: 3,
            inset: 2.0 * scale,
            pillInset: 2.0 * scale,
            density: scale);

        _navigation = new CalmNavigation(
            _bar,
            selected: _activeIndex,
            onSelect: idx =>
            {
                _activeIndex = idx;
                _onSelectIndex(idx);
            },
            spec: CalmSelectorSpec.Calm,
            motion: _isMotionAllowed());
        ReleaseCachedThrough();
    }

    private void OnTrackSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_active || _disposed)
            return;
        RebuildBarIfNeeded(forceIndex: _getActiveIndex());
        RenderOnce();
    }

    private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_active || _disposed || _session?.RenderMode != AppleGlassRenderMode.Interactive)
            return;

        RebuildBarIfNeeded(forceIndex: null);
        if (_navigation is null)
            return;

        var pos = e.GetPosition(_track);
        var scale = AppleLiquidGlassSession.ResolveDpiScale(_track);
        _pointerDown = true;
        _navigation.SetMotion(_isMotionAllowed());
        _navigation.Down(pos.X * scale, pos.Y * scale, _clock.Elapsed.TotalSeconds);
        EnsureRenderingLoop();
    }

    private void OnPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_active || _disposed || !_pointerDown || _navigation is null)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            FinishPointer(e.GetPosition(_track));
            return;
        }

        var pos = e.GetPosition(_track);
        var scale = AppleLiquidGlassSession.ResolveDpiScale(_track);
        _navigation.Move(pos.X * scale, pos.Y * scale, _clock.Elapsed.TotalSeconds);
        EnsureRenderingLoop();
    }

    private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pointerDown)
            return;
        FinishPointer(e.GetPosition(_track));
    }

    private void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_pointerDown && _navigation is not null)
        {
            _pointerDown = false;
            _navigation.Cancel(_clock.Elapsed.TotalSeconds);
            EnsureRenderingLoop();
        }
    }

    private void FinishPointer(Point pos)
    {
        _pointerDown = false;
        if (_navigation is null)
            return;
        var scale = AppleLiquidGlassSession.ResolveDpiScale(_track);
        _navigation.Up(pos.X * scale, pos.Y * scale, _clock.Elapsed.TotalSeconds);
        EnsureRenderingLoop();
    }

    private void OnBackdropInvalidated()
    {
        if (_disposed || !_active)
            return;
        ReleaseCachedThrough();
        RenderOnce();
    }

    private void OnRenderModeChanged(AppleGlassRenderMode mode)
    {
        if (_disposed)
            return;
        if (mode != AppleGlassRenderMode.Interactive)
        {
            _pointerDown = false;
            StopRenderingLoop();
        }
        if (mode == AppleGlassRenderMode.Stopped)
            ReleaseCachedThrough();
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
        if (_disposed || !_active || _navigation is null || _session?.RenderMode != AppleGlassRenderMode.Interactive)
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

        var stillAnimating = _navigation.Frame(_clock.Elapsed.TotalSeconds);
        RenderOnce();
        if (!stillAnimating && !_pointerDown)
            StopRenderingLoop();
    }

    private void RenderOnce()
    {
        if (_disposed || !_active || _session is null || _navigation is null || _bar is null)
            return;
        if (_session.RenderMode == AppleGlassRenderMode.Stopped)
            return;
        if (!_track.IsVisible || _track.ActualWidth < 8 || _track.ActualHeight < 8)
            return;
        if (PresentationSource.FromVisual(_track) is null || PresentationSource.FromVisual(_backdrop) is null)
            return;

        Point origin;
        try
        {
            origin = _track.TransformToVisual(_backdrop).Transform(new Point(0, 0));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var scale = AppleLiquidGlassSession.ResolveDpiScale(_track);
        var bmpW = Math.Max(4, (int)Math.Ceiling((_track.ActualWidth + PadX * 2) * scale));
        var bmpH = Math.Max(4, (int)Math.Ceiling((_track.ActualHeight + PadY * 2) * scale));
        if (_bitmap is null || _renderWidthPx != bmpW || _renderHeightPx != bmpH)
        {
            _bitmap = new GlassBitmap(bmpW, bmpH, scale);
            _overlayImage.Source = _bitmap.Bitmap;
            _renderWidthPx = bmpW;
            _renderHeightPx = bmpH;
        }

        var ctrl = _navigation.Controller;
        var pose = ctrl.Render();
        var bounds = new Rect(origin.X, origin.Y, _track.ActualWidth, _track.ActualHeight);

        if (_tileBounds != bounds || _tileScale != scale)
        {
            ReleaseCachedThrough();
            _tileBounds = bounds;
            _tileScale = scale;
        }
        if (_session.RenderCalmBarAndSelector(
                _bitmap,
                bounds,
                PadX,
                PadY,
                (float)ctrl.Formation,
                (float)_navigation.Touch,
                (float)ctrl.TransitAppearance,
                (float)ctrl.HeldTravel,
                pose,
                dark: true,
                clearBar: false,
                ref _barTile,
                ref _throughImage,
                ref _throughFormation,
                ref _throughTouch))
        {
            RenderCount++;
        }
    }

    private void ReleaseCachedThrough()
    {
        _barTile?.Dispose();
        _barTile = null;
        _throughImage?.Dispose();
        _throughImage = null;
        _throughFormation = -1f;
        _throughTouch = -1f;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        StopRenderingLoop();
        _track.SizeChanged -= OnTrackSizeChanged;
        _track.PreviewMouseLeftButtonDown -= OnPreviewMouseDown;
        _track.PreviewMouseMove -= OnPreviewMouseMove;
        _track.PreviewMouseLeftButtonUp -= OnPreviewMouseUp;
        _track.LostMouseCapture -= OnLostMouseCapture;
        ReleaseCachedThrough();
        _bitmap = null;
        _overlayImage.Source = null;
        _track.Children.Remove(_overlayHost);
    }
}
