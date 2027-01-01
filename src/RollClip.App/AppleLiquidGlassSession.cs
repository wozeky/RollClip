using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiquidGlass.Skia;
using LiquidGlass.Wpf;
using RollClip.Core;
using SkiaSharp;

namespace RollClip.App;

/// <summary>
/// Window-scoped shared <c>LiquidGlass.Wpf</c> (SkiaSharp SkSL) session attached to a backdrop
/// visual subtree. Shares one <see cref="GlassPainter"/> (and its 1/16-area wide tone blur cache)
/// and one captured opaque <see cref="SKImage"/> across all glass surfaces, nav bar, and merge clusters.
/// Automatically pauses and trims Skia memory during capture/armed/background states.
/// </summary>
internal sealed class AppleLiquidGlassSession : IDisposable
{
    private static readonly ConditionalWeakTable<FrameworkElement, AppleLiquidGlassSession> Sessions = new();
    private static readonly Color DefaultOpaqueBackground = Color.FromRgb(5, 5, 7);

    public static AppleLiquidGlassSession GetOrCreate(FrameworkElement backdrop)
    {
        ArgumentNullException.ThrowIfNull(backdrop);
        return Sessions.GetValue(backdrop, static el => new AppleLiquidGlassSession(el));
    }

    public static bool TryGet(FrameworkElement backdrop, out AppleLiquidGlassSession? session)
        => Sessions.TryGetValue(backdrop, out session);

    public static void DisposeFor(FrameworkElement backdrop)
    {
        if (Sessions.TryGetValue(backdrop, out var session))
        {
            session.Dispose();
            Sessions.Remove(backdrop);
        }
    }

    private readonly FrameworkElement _backdrop;
    private GlassPainter? _painter;
    private SKImage? _backdropImage;
    private int _backdropPixelWidth;
    private int _backdropPixelHeight;
    private double _dpiScale = 1.0;
    private bool _disposed;
    private AppleGlassRenderMode _mode = AppleGlassRenderMode.Stopped;
    private bool _initFailed;
    private string? _lastError;
    private readonly List<WeakReference<Action>> _invalidationListeners = [];
    private readonly List<WeakReference<Action<AppleGlassRenderMode>>> _modeListeners = [];

    // Real telemetry counters (never fabricated; read by --glass-bench and diagnostics).
    public long BackdropCaptureCount { get; private set; }
    public double LastBackdropCaptureMs { get; private set; }
    public double TotalBackdropCaptureMs { get; private set; }
    public long SurfaceRedrawCount { get; private set; }
    public double LastSurfaceRedrawMs { get; private set; }
    public double TotalSurfaceRedrawMs { get; private set; }
    public long TrimCount { get; private set; }
    public int BackdropPixelWidth => _backdropPixelWidth;
    public int BackdropPixelHeight => _backdropPixelHeight;
    public double DpiScale => _dpiScale;
    public AppleGlassRenderMode RenderMode => _mode;
    public bool IsInitialized => _painter is not null && !_initFailed;
    public bool IsFaulted => _initFailed;
    public string? LastError => _lastError;
    // Static artwork is shared as one immutable texture. Switch only the
    // optical samplers during motion; never run a screen-capture timer.
    internal bool BackdropMoving { get; private set; }
    internal void SetBackdropMotion(bool active)
    {
        if (_disposed || _mode != AppleGlassRenderMode.Interactive || BackdropMoving == active) return;
        BackdropMoving = active;
        ChromeGlass.TrackStage(this);
    }

    public bool HasBackdrop => _backdropImage is not null;

    private AppleLiquidGlassSession(FrameworkElement backdrop)
    {
        _backdrop = backdrop;
        _backdrop.SizeChanged += OnBackdropSizeChanged;
    }

    public FrameworkElement Backdrop => _backdrop;

    public void RegisterInvalidationListener(Action onInvalidated)
    {
        PruneDead(_invalidationListeners);
        _invalidationListeners.Add(new WeakReference<Action>(onInvalidated));
    }

    public void RegisterModeListener(Action<AppleGlassRenderMode> onModeChanged)
    {
        PruneDead(_modeListeners);
        _modeListeners.Add(new WeakReference<Action<AppleGlassRenderMode>>(onModeChanged));
    }

    public void ResetTelemetry()
    {
        BackdropCaptureCount = 0;
        LastBackdropCaptureMs = 0;
        TotalBackdropCaptureMs = 0;
        SurfaceRedrawCount = 0;
        LastSurfaceRedrawMs = 0;
        TotalSurfaceRedrawMs = 0;
    }

    public void SetRenderMode(AppleGlassRenderMode nextMode)
    {
        if (_disposed || _mode == nextMode)
            return;

        _mode = nextMode;
        if (nextMode != AppleGlassRenderMode.Interactive) BackdropMoving = false;
        if (nextMode == AppleGlassRenderMode.Stopped)
            TrimMemory();

        NotifyModeListeners(nextMode);
        FoldEdge.RefreshSession(this);
    }

    public void InvalidateBackdrop(bool recapturingNow = false)
    {
        if (_disposed)
            return;

        _backdropImage?.Dispose();
        _backdropImage = null;
        _rawFrame = null;
        _backdropPixelWidth = 0;
        _backdropPixelHeight = 0;

        if (recapturingNow && _mode != AppleGlassRenderMode.Stopped)
            EnsureBackdrop(force: true);

        NotifyInvalidationListeners();
        FoldEdge.RefreshSession(this);
    }

    /// <summary>
    /// Releases the captured Skia backdrop snapshot and resets the painter's wide-tone blur cache
    /// to reclaim RAM/GPU buffers while RollClip is armed, recording, minimized, or on another style.
    /// </summary>
    public void TrimMemory()
    {
        if (_disposed)
            return;

        var hadMemory = _backdropImage is not null || _painter is not null;
        _backdropImage?.Dispose();
        _backdropImage = null;
        _rawFrame = null;
        _backdropPixelWidth = 0;
        _backdropPixelHeight = 0;

        // Releasing GlassPainter frees its internal 1/16 wideImage blur cache and compiled SkSL state.
        _painter?.Dispose();
        _painter = null;

        if (hadMemory)
            TrimCount++;
    }

    public bool EnsureReady(out GlassPainter? painter, out SKImage? backdropImage, bool forceRecapture = false)
    {
        painter = null;
        backdropImage = null;
        if (_disposed || _initFailed || _mode == AppleGlassRenderMode.Stopped)
            return false;

        if (!EnsurePainter())
            return false;

        if (!EnsureBackdrop(forceRecapture))
            return false;

        painter = _painter;
        backdropImage = _backdropImage;
        return painter is not null && backdropImage is not null;
    }

    public bool EnsureBackdrop(bool force = false)
    {
        if (_disposed || _initFailed)
            return false;
        if (!_backdrop.Dispatcher.CheckAccess())
            return false;

        var width = _backdrop.ActualWidth;
        var height = _backdrop.ActualHeight;
        if (width < 2 || height < 2)
            return false;

        var scale = ResolveDpiScale(_backdrop);
        var expectedW = (int)Math.Ceiling(width * scale);
        var expectedH = (int)Math.Ceiling(height * scale);
        if (expectedW <= 0 || expectedH <= 0)
            return false;

        if (!force &&
            _backdropImage is not null &&
            _backdropPixelWidth == expectedW &&
            _backdropPixelHeight == expectedH &&
            Math.Abs(_dpiScale - scale) < 0.001)
        {
            return true;
        }

        if (!EnsurePainter())
            return false;

        var sw = Stopwatch.StartNew();
        try
        {
            var next = VisualBackdrop.Capture(_backdrop, DefaultOpaqueBackground, scale);
            try
            {
                _painter!.SetSource(next);
            }
            catch
            {
                next.Dispose();
                throw;
            }

            var prev = _backdropImage;
            _backdropImage = next;
            _rawFrame = null;
            prev?.Dispose();

            _dpiScale = scale;
            _backdropPixelWidth = next.Width;
            _backdropPixelHeight = next.Height;
            FoldEdge.RefreshSession(this);

            sw.Stop();
            BackdropCaptureCount++;
            LastBackdropCaptureMs = sw.Elapsed.TotalMilliseconds;
            TotalBackdropCaptureMs += LastBackdropCaptureMs;
            _lastError = null;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _initFailed = true;
            _lastError = $"{error.GetType().Name}: {error.Message}";
            Trace.WriteLine($"AppleLiquidGlass VisualBackdrop capture failed: {_lastError}");
            return false;
        }
    }

    // VisualBackdrop.Capture returns an opaque raster BGRA snapshot. Copy it
    // once on demand so the GPU can sample the same unglazed frame as Skia.
    private BitmapSource? _rawFrame;
    internal BitmapSource? RawFrame()
    {
        if (_rawFrame is not null || _backdropImage is null || _mode != AppleGlassRenderMode.Interactive)
            return _rawFrame;
        using var pix = _backdropImage.PeekPixels();
        if (pix is null || pix.Info.ColorType != SKColorType.Bgra8888 || pix.GetPixels() == IntPtr.Zero)
            return null;
        var stride = checked((int)pix.RowBytes);
        var frame = BitmapSource.Create(_backdropImage.Width, _backdropImage.Height,
            96 * _dpiScale, 96 * _dpiScale, PixelFormats.Pbgra32, null, pix.GetPixels(),
            checked(stride * _backdropImage.Height), stride);
        frame.Freeze();
        return _rawFrame = frame;
    }

    public bool RenderSurfaceIntoBitmap(
        GlassBitmap targetBitmap,
        Rect boundsInBackdropDip,
        double padDip,
        double radiusDip,
        GlassSurfaceOptions options,
        GlassFeedback? feedback = null)
    {
        if (!EnsureReady(out var painter, out _))
            return false;

        var scale = _dpiScale;
        var sx = (float)(boundsInBackdropDip.Left * scale);
        var sy = (float)(boundsInBackdropDip.Top * scale);
        var swPx = (float)(boundsInBackdropDip.Width * scale);
        var shPx = (float)(boundsInBackdropDip.Height * scale);
        if (swPx < 2f || shPx < 2f)
            return false;

        var originX = (float)((boundsInBackdropDip.Left - padDip) * scale);
        var originY = (float)((boundsInBackdropDip.Top - padDip) * scale);
        var radiusPx = (float)(radiusDip * scale);
        var scaledOptions = options with { Density = (float)scale };

        var timer = Stopwatch.StartNew();
        try
        {
            targetBitmap.Render(canvas =>
            {
                canvas.Save();
                canvas.Translate(-originX, -originY);
                painter!.DrawSurface(canvas, SKRect.Create(sx, sy, swPx, shPx), radiusPx, scaledOptions, feedback);
                canvas.Restore();
            });
            timer.Stop();
            SurfaceRedrawCount++;
            LastSurfaceRedrawMs = timer.Elapsed.TotalMilliseconds;
            TotalSurfaceRedrawMs += LastSurfaceRedrawMs;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _lastError = $"{error.GetType().Name}: {error.Message}";
            Trace.WriteLine($"AppleLiquidGlass DrawSurface failed: {_lastError}");
            return false;
        }
    }

    /// <summary>
    /// Draws a Calm bar and (optionally) a refracting selector lens looking through the bar's glass.
    /// Returns the rendered <paramref name="cachedThroughImage"/> updated if needed.
    /// </summary>
    public bool RenderCalmBarAndSelector(
        GlassBitmap targetBitmap,
        Rect barBoundsInBackdropDip,
        double padX,
        double padY,
        float formation,
        float touch,
        float transit,
        float heldTravel,
        CalmSelectorPose? selectorPose,
        bool dark,
        bool clearBar,
        ref SKImage? cachedBar,
        ref SKImage? cachedThroughImage,
        ref float cachedThroughFormation,
        ref float cachedThroughTouch)
    {
        if (!EnsureReady(out var painter, out var backdropImage) || backdropImage is null)
            return false;

        var scale = (float)_dpiScale;
        var barRect = SKRect.Create(
            (float)barBoundsInBackdropDip.Left * scale,
            (float)barBoundsInBackdropDip.Top * scale,
            (float)barBoundsInBackdropDip.Width * scale,
            (float)barBoundsInBackdropDip.Height * scale);
        if (barRect.Width < 4f || barRect.Height < 4f)
            return false;

        var originX = (float)((barBoundsInBackdropDip.Left - padX) * scale);
        var originY = (float)((barBoundsInBackdropDip.Top - padY) * scale);
        var options = new GlassSurfaceOptions(
            Dark: dark,
            TintAmount: clearBar ? 18f : 42f,
            Density: scale,
            Materialize: 1f,
            ReducedTransparency: 0f,
            IncreasedContrast: 0f,
            LightX: AppleLiquidGlassSpec.RestLightX,
            LightY: AppleLiquidGlassSpec.RestLightY);

        var timer = Stopwatch.StartNew();
        try
        {
            // ComposeThrough expects a full-frame opaque source, but the
            // expensive bar material can be rasterized once on a small tile.
            if (cachedBar is null || cachedThroughImage is null ||
                cachedThroughImage.Width != backdropImage.Width ||
                cachedThroughImage.Height != backdropImage.Height ||
                cachedBar.Width != targetBitmap.Bitmap.PixelWidth ||
                cachedBar.Height != targetBitmap.Bitmap.PixelHeight ||
                Math.Abs(cachedThroughFormation - formation) > 0.02f ||
                Math.Abs(cachedThroughTouch - touch) > 0.02f)
            {
                using var tile = SKSurface.Create(new SKImageInfo(targetBitmap.Bitmap.PixelWidth,
                    targetBitmap.Bitmap.PixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
                using var surface = SKSurface.Create(new SKImageInfo(backdropImage.Width,
                    backdropImage.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
                if (tile is null || surface is null)
                    return false;
                tile.Canvas.Clear(SKColors.Transparent);
                tile.Canvas.Translate(-originX, -originY);
                painter!.DrawCalmBar(tile.Canvas, barRect, formation, options, touch, clear: clearBar);
                var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
                surface.Canvas.DrawImage(backdropImage, 0, 0, sampling);

                cachedBar?.Dispose();
                cachedBar = tile.Snapshot();
                surface.Canvas.DrawImage(cachedBar, originX, originY, sampling);
                cachedThroughImage?.Dispose();
                cachedThroughImage = surface.Snapshot();
                cachedThroughFormation = formation;
                cachedThroughTouch = touch;
            }

            var barTile = cachedBar;
            var throughRef = cachedThroughImage;
            targetBitmap.Render(canvas =>
            {
                canvas.DrawImage(barTile, 0, 0, new SKSamplingOptions(SKFilterMode.Nearest, SKMipmapMode.None));
                canvas.Save();
                canvas.Translate(-originX, -originY);
                if (selectorPose is { } pose)
                {
                    painter!.DrawSelector(
                        canvas,
                        barRect,
                        pose,
                        formation,
                        options,
                        transit,
                        heldTravel,
                        through: throughRef,
                        shadow: true);
                }
                canvas.Restore();
            });

            timer.Stop();
            SurfaceRedrawCount++;
            LastSurfaceRedrawMs = timer.Elapsed.TotalMilliseconds;
            TotalSurfaceRedrawMs += LastSurfaceRedrawMs;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _lastError = $"{error.GetType().Name}: {error.Message}";
            Trace.WriteLine($"AppleLiquidGlass RenderCalmBarAndSelector failed: {_lastError}");
            return false;
        }
    }

    public bool RenderCustom(
        GlassBitmap targetBitmap,
        double originXDip,
        double originYDip,
        Action<GlassPainter, SKCanvas, float> drawAction)
    {
        if (!EnsureReady(out var painter, out _))
            return false;

        var scale = (float)_dpiScale;
        var originX = (float)(originXDip * scale);
        var originY = (float)(originYDip * scale);

        var timer = Stopwatch.StartNew();
        try
        {
            targetBitmap.Render(canvas =>
            {
                canvas.Save();
                canvas.Translate(-originX, -originY);
                drawAction(painter!, canvas, scale);
                canvas.Restore();
            });
            timer.Stop();
            SurfaceRedrawCount++;
            LastSurfaceRedrawMs = timer.Elapsed.TotalMilliseconds;
            TotalSurfaceRedrawMs += LastSurfaceRedrawMs;
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _lastError = $"{error.GetType().Name}: {error.Message}";
            Trace.WriteLine($"AppleLiquidGlass RenderCustom failed: {_lastError}");
            return false;
        }
    }

    public string FormatDiagnostics()
    {
        var avgMs = SurfaceRedrawCount > 0 ? TotalSurfaceRedrawMs / SurfaceRedrawCount : 0.0;
        var avgCapMs = BackdropCaptureCount > 0 ? TotalBackdropCaptureMs / BackdropCaptureCount : 0.0;
        return FormattableString.Invariant(
            $"AppleLiquidGlass: mode={_mode}, ready={IsInitialized}, faulted={_initFailed}, backdrop={_backdropPixelWidth}x{_backdropPixelHeight}@{_dpiScale:F2}x, captures={BackdropCaptureCount} (last={LastBackdropCaptureMs:F2}ms, avg={avgCapMs:F2}ms), redraws={SurfaceRedrawCount} (last={LastSurfaceRedrawMs:F2}ms, avg={avgMs:F2}ms), trims={TrimCount}, err={_lastError ?? "none"}");
    }

    private bool EnsurePainter()
    {
        if (_painter is not null)
            return true;
        if (_initFailed || _disposed)
            return false;

        try
        {
            _painter = new GlassPainter();
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _initFailed = true;
            _lastError = $"{error.GetType().Name}: {error.Message}";
            Trace.WriteLine($"AppleLiquidGlass GlassPainter init failed: {_lastError}");
            return false;
        }
    }

    private void OnBackdropSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_disposed || _mode == AppleGlassRenderMode.Stopped)
            return;

        if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 0.5 &&
            Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 0.5)
            return;

        InvalidateBackdrop();
    }

    private void NotifyInvalidationListeners()
    {
        for (var i = _invalidationListeners.Count - 1; i >= 0; i--)
        {
            if (_invalidationListeners[i].TryGetTarget(out var listener))
                listener();
            else
                _invalidationListeners.RemoveAt(i);
        }
    }

    private void NotifyModeListeners(AppleGlassRenderMode mode)
    {
        for (var i = _modeListeners.Count - 1; i >= 0; i--)
        {
            if (_modeListeners[i].TryGetTarget(out var listener))
                listener(mode);
            else
                _modeListeners.RemoveAt(i);
        }
    }

    private static void PruneDead<T>(List<WeakReference<T>> list) where T : class
    {
        for (var i = list.Count - 1; i >= 0; i--)
        {
            if (!list[i].TryGetTarget(out _))
                list.RemoveAt(i);
        }
    }

    public static double ResolveDpiScale(Visual visual)
    {
        try
        {
            if (PresentationSource.FromVisual(visual) is not null)
                return Math.Clamp(VisualTreeHelper.GetDpi(visual).DpiScaleX, 1.0, 3.0);
        }
        catch (InvalidOperationException)
        {
            // Visual not yet attached.
        }
        return 1.0;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _backdrop.SizeChanged -= OnBackdropSizeChanged;
        _backdropImage?.Dispose();
        _backdropImage = null;
        _rawFrame = null;
        _painter?.Dispose();
        _painter = null;
        _invalidationListeners.Clear();
        _modeListeners.Clear();
    }
}

/// <summary>
/// Decorator that reports (0, 0) during WPF MeasureOverride so an overlaid high-DPI
/// WriteableBitmap Image with outer refraction padding never inflates or triggers a
/// layout feedback loop on auto-sized parent panels (TopNavGlass, GooeyTrayGlass, action bars).
/// Arranges its child at (-padX, -padY, finalW + 2*padX, finalH + 2*padY).
/// </summary>
internal sealed class ZeroSizeOverlayHost : Decorator
{
    private readonly double _padX;
    private readonly double _padY;

    public ZeroSizeOverlayHost(double padX, double padY, UIElement child)
    {
        _padX = padX;
        _padY = padY;
        IsHitTestVisible = false;
        ClipToBounds = false;
        Child = child;
    }

    protected override Size MeasureOverride(Size constraint) => default;

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        Child?.Arrange(new Rect(
            -_padX,
            -_padY,
            Math.Max(0.0, arrangeSize.Width + _padX * 2.0),
            Math.Max(0.0, arrangeSize.Height + _padY * 2.0)));
        return arrangeSize;
    }
}

