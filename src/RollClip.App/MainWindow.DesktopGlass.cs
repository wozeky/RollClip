using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using RollClip.Core;
using Fx = XamlTemplates.FX.Wpf;

namespace RollClip.App;

public partial class MainWindow
{
    private const double WindowGlassCornerRadius = 18.0;

    private bool _glassObserversAttached;
    private bool _desktopGlassFaulted;
    private nint _motionBackdropHwnd;
    private DependencyPropertyDescriptor? _glassRuntimeStateDescriptor;
    private DependencyPropertyDescriptor? _glassDiagnosticsDescriptor;

    private void InitializeDesktopGlass()
    {
        if (_glassObserversAttached || _captureSmoke)
            return;

        try
        {
            _glassRuntimeStateDescriptor = DependencyPropertyDescriptor.FromProperty(
                Fx.Glass.RuntimeStateProperty, typeof(Window));
            _glassDiagnosticsDescriptor = DependencyPropertyDescriptor.FromProperty(
                Fx.Glass.DiagnosticsProperty, typeof(Window));

            _glassRuntimeStateDescriptor?.AddValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassDiagnosticsDescriptor?.AddValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassObserversAttached = true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _desktopGlassFaulted = true;
            Trace.WriteLine("Desktop glass observer init failed: " + error.Message);
        }

        UpdateWindowCornerClip();
        SyncDesktopGlass();
    }

    private void OnDesktopGlassRuntimeChanged(object? sender, EventArgs args)
    {
        if (!IsLoaded)
            return;
        UpdateDesktopGlassLayers(
            DesktopGlassProfile.Resolve(_settings.GlassStyle, _settings.ReduceTransparency),
            ShouldRunLiveDesktopGlass(DesktopGlassProfile.Resolve(_settings.GlassStyle, _settings.ReduceTransparency)));
    }

    private bool ShouldRunLiveDesktopGlass(DesktopGlassProfile profile)
    {
        if (_desktopGlassFaulted || _captureSmoke || _materialSmoke || !profile.EnableLiveDesktopGlass)
            return false;

        if (_smokeMarker is not null)
            return _motionDemo && _motionBackdropHwnd != 0;

        // Avoid running live GPU desktop capture when WPF is forced to Tier 0 software rendering
        // unless running the explicit motion demo (which handles WARP fallback gracefully).
        if ((RenderCapability.Tier >> 16) == 0)
            return false;

        return true;
    }

    private void SyncDesktopGlass()
    {
        var profile = DesktopGlassProfile.Resolve(_settings.GlassStyle, _settings.ReduceTransparency);
        var wantLiveGlass = ShouldRunLiveDesktopGlass(profile);

        if (!_captureSmoke)
        {
            try
            {
                ApplyWindowLiquidGlassParameters(profile);

                var (fpsCap, batterySaver) = DesktopGlassProfile.ResolveCaptureCadence(
                    motionEnabled: _settings.Motion,
                    isArmed: _armed,
                    isWindowActive: IsActive && WindowState != WindowState.Minimized,
                    isMotionDemo: _motionDemo);

                Fx.Glass.SetFpsCap(this, fpsCap);
                Fx.Glass.SetBatterySaverMode(this, batterySaver);
                Fx.Glass.SetReducedTransparencyMode(this, profile.ReducedTransparency);
                Fx.Glass.SetCornerRadius(this, WindowState == WindowState.Maximized ? 0.0 : WindowGlassCornerRadius);

                if (wantLiveGlass)
                {
                    if (_motionDemo && _motionBackdropHwnd != 0 && Fx.Glass.GetCaptureSourceWindow(this) != _motionBackdropHwnd)
                        Fx.Glass.SetCaptureSourceWindow(this, _motionBackdropHwnd);
                    if (!Fx.Glass.GetIsEnabled(this))
                        Fx.Glass.SetIsEnabled(this, true);
                }
                else
                {
                    if (Fx.Glass.GetIsEnabled(this))
                        Fx.Glass.SetIsEnabled(this, false);
                    if (AllowsTransparency)
                        Background = Brushes.Transparent;
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _desktopGlassFaulted = true;
                wantLiveGlass = false;
                Trace.WriteLine("Desktop glass update fell back cleanly: " + error.Message);
                TryDisableDesktopGlassQuietly();
            }
        }

        UpdateDesktopGlassLayers(profile, wantLiveGlass);
    }

    private void ApplyWindowLiquidGlassParameters(DesktopGlassProfile profile)
    {
        if (WindowLiquidGlassEffect is null)
            return;

        WindowLiquidGlassEffect.RefractionStrength = profile.RefractionStrength;
        WindowLiquidGlassEffect.LensDisplacement = profile.LensDisplacement;
        WindowLiquidGlassEffect.RefractionWidth = profile.RefractionWidth;
        WindowLiquidGlassEffect.BlurRadius = profile.BlurRadius;
        WindowLiquidGlassEffect.ChromaticAberration = profile.ChromaticAberration;
        WindowLiquidGlassEffect.Brightness = profile.Brightness;
        WindowLiquidGlassEffect.EdgeHighlight = profile.EdgeHighlight;
        WindowLiquidGlassEffect.Saturation = profile.Saturation;
        WindowLiquidGlassEffect.TintColor = ColorFromRgb(profile.TintRgb);
        WindowLiquidGlassEffect.TintStrength = profile.TintStrength;
    }

    private void UpdateDesktopGlassLayers(DesktopGlassProfile profile, bool liveGlassRequested)
    {
        var liveGlassActive = false;
        if (liveGlassRequested && !_desktopGlassFaulted && !_captureSmoke)
        {
            try
            {
                var state = Fx.Glass.GetRuntimeState(this);
                var diagnostics = Fx.Glass.GetDiagnostics(this);
                var usingFallback = state is Fx.GlassRuntimeState.Fallback or Fx.GlassRuntimeState.Closed
                    || (diagnostics?.UsingFallback ?? false);
                liveGlassActive = !usingFallback && state is Fx.GlassRuntimeState.Active or Fx.GlassRuntimeState.Starting;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _desktopGlassFaulted = true;
                liveGlassActive = false;
                Trace.WriteLine("Desktop glass state probe fell back: " + error.Message);
            }
        }

        var isLiteSurface = !profile.ReducedTransparency && _settings.GlassStyle == GlassStyleProfile.Lite;
        var isLiveSession = _smokeMarker is null || _motionDemo;

        if (liveGlassActive)
        {
            FallbackBackdropLayer.Visibility = Visibility.Collapsed;
            FallbackBackdropLayer.Opacity = 0.0;
            GlassTintVeil.Opacity = profile.VeilOpacity;
            GlassTopSheen.Opacity = _settings.GlassStyle == GlassStyleProfile.Crystal ? 0.90 : 0.70;
        }
        else if (profile.ReducedTransparency)
        {
            FallbackBackdropLayer.Visibility = Visibility.Visible;
            FallbackBackdropLayer.Opacity = 1.0;
            GlassTintVeil.Opacity = 1.0;
            GlassTopSheen.Opacity = 0.20;
        }
        else if (isLiteSurface && isLiveSession)
        {
            FallbackBackdropLayer.Visibility = Visibility.Visible;
            FallbackBackdropLayer.Opacity = profile.FallbackLayerOpacity;
            GlassTintVeil.Opacity = profile.VeilOpacity;
            GlassTopSheen.Opacity = 0.45;
        }
        else if (_materialSmoke)
        {
            FallbackBackdropLayer.Visibility = Visibility.Collapsed;
            FallbackBackdropLayer.Opacity = 0.0;
            GlassTintVeil.Opacity = 0.0;
            GlassTopSheen.Opacity = 0.0;
        }
        else
        {
            // Smoke tests or WARP/unsupported GPU fallback: full sculptural obsidian substrate.
            FallbackBackdropLayer.Visibility = Visibility.Visible;
            FallbackBackdropLayer.Opacity = 1.0;
            GlassTintVeil.Opacity = 0.34;
            GlassTopSheen.Opacity = 0.65;
        }

        GlassPatternOverlay.Opacity = _materialSmoke ? 0.0 : profile.PatternOpacity;
        WindowGlassFrame.Opacity = _captureSmoke ? 0.0 : profile.PerimeterRimOpacity;

        ChromeGlass.ApplyGlobalStyle(_settings.GlassStyle, _settings.ReduceTransparency, liveDesktopGlassActive: liveGlassActive);
    }

    private void AttachMotionBackdropSource(nint backdropHwnd)
    {
        _motionBackdropHwnd = backdropHwnd;
        if (_desktopGlassFaulted || _captureSmoke || backdropHwnd == 0)
            return;

        try
        {
            Fx.Glass.SetCaptureSourceWindow(this, backdropHwnd);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _desktopGlassFaulted = true;
            Trace.WriteLine("Failed to bind motion demo CaptureSourceWindow: " + error.Message);
        }

        SyncDesktopGlass();
    }

    private void DetachMotionBackdropSource()
    {
        _motionBackdropHwnd = 0;
        if (_captureSmoke)
            return;

        try
        {
            Fx.Glass.SetIsEnabled(this, false);
            Fx.Glass.SetCaptureSourceWindow(this, IntPtr.Zero);
            if (AllowsTransparency)
                Background = Brushes.Transparent;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine("Failed to detach motion demo CaptureSourceWindow: " + error.Message);
        }
    }

    private void RootSurface_SizeChanged(object sender, SizeChangedEventArgs args)
        => UpdateWindowCornerClip();

    private void UpdateWindowCornerClip()
    {
        if (RootSurface is null)
            return;

        var cornerRadius = (_captureSmoke || WindowState == WindowState.Maximized)
            ? 0.0
            : WindowGlassCornerRadius;

        var width = RootSurface.ActualWidth;
        var height = RootSurface.ActualHeight;
        if (cornerRadius > 0.0 && width > 2.0 && height > 2.0)
        {
            var clip = new RectangleGeometry(new Rect(0, 0, width, height), cornerRadius, cornerRadius);
            clip.Freeze();
            RootSurface.Clip = clip;
        }
        else
        {
            RootSurface.Clip = null;
        }

        if (WindowGlassFrame is not null)
        {
            WindowGlassFrame.CornerRadius = new CornerRadius(cornerRadius);
            var inner = Math.Max(0.0, cornerRadius - 1.0);
            WindowGlassTopLip.CornerRadius = new CornerRadius(inner);
            WindowGlassBottomLip.CornerRadius = new CornerRadius(inner);
        }

        if (!_captureSmoke && !_desktopGlassFaulted)
        {
            try
            {
                Fx.Glass.SetCornerRadius(this, cornerRadius);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Trace.WriteLine("CornerRadius sync skipped: " + error.Message);
            }
        }
    }

    private void ShutdownDesktopGlass()
    {
        if (_glassObserversAttached)
        {
            _glassRuntimeStateDescriptor?.RemoveValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassDiagnosticsDescriptor?.RemoveValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassObserversAttached = false;
        }

        TryDisableDesktopGlassQuietly();
    }

    private void TryDisableDesktopGlassQuietly()
    {
        if (_captureSmoke)
            return;
        try
        {
            Fx.Glass.SetIsEnabled(this, false);
            Fx.Glass.SetCaptureSourceWindow(this, IntPtr.Zero);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine("Desktop glass shutdown notice: " + error.Message);
        }
    }

    private string FormatDesktopGlassDiagnostics()
    {
        if (_captureSmoke || _desktopGlassFaulted)
            return "DesktopGlass: disabled/faulted";
        try
        {
            var state = Fx.Glass.GetRuntimeState(this);
            var diag = Fx.Glass.GetDiagnostics(this);
            var err = Fx.Glass.GetLastError(this)?.Message ?? "none";
            return $"DesktopGlass: state={state}, fallback={diag?.UsingFallback}, fps={diag?.CurrentFps}, err={err}";
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return "DesktopGlass: unavailable (" + error.Message + ")";
        }
    }

    private static Color ColorFromRgb(uint rgb)
        => Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
