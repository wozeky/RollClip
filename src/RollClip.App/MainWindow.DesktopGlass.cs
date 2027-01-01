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

    private bool _capturePreferencesLoaded;
    private bool _glassObserversAttached;
    private bool DesktopGlassFaulted => _desktopGlassFailure is not null;
    private string? _desktopGlassFailure;
    private bool _resumeGlassOnLiveProfile;
    private nint _motionBackdropHwnd;
    private DependencyPropertyDescriptor? _glassRuntimeStateDescriptor;
    private DependencyPropertyDescriptor? _glassDiagnosticsDescriptor;
    private AppleLiquidNavController? _appleNavController;
    private LiquidGlassMergeHost? _homeMergeHost;
    private LiquidGlassMergeHost? _gooeyMergeHost;

    private void InitializeAppleLiquidGlassHosts()
    {
        if (_captureSmoke || _appleNavController is not null)
            return;

        _appleNavController = new AppleLiquidNavController(
            TopNavGlass,
            TopNavTrack,
            ActiveNavThumb,
            BackdropStage,
            getActiveIndex: () => SettingsPanel.Visibility == Visibility.Visible ? 2
                : LibraryPanel.Visibility == Visibility.Visible ? 1
                : 0,
            onSelectIndex: idx =>
            {
                var panel = idx switch
                {
                    2 => "settings",
                    1 => "library",
                    _ => "home"
                };
                if (panel == "settings" && MicrophoneDevice.Items.Count == 0)
                    _ = LoadAudioControlsAsync(_settings.Audio);
                ShowPanel(panel);
            },
            isMotionAllowed: () => MotionCraft.CanAnimate && CanAnimateInterface);

        _homeMergeHost = new LiquidGlassMergeHost(
            HomeMetaballCanvas,
            BackdropStage,
            LiquidGlassMergeHost.MergeClusterKind.TriadMetaball,
            legacyPathsToHide: [HomeMetaballShadow, HomeMetaballBody, HomeMetaballGloss],
            interactiveButtons: [ArmButton, SaveReplayButton, QuickUploadButton],
            padDip: 18.0);

        _gooeyMergeHost = new LiquidGlassMergeHost(
            GooeyMergeHostPanel,
            BackdropStage,
            LiquidGlassMergeHost.MergeClusterKind.GooeyTray,
            legacyPathsToHide: [],
            interactiveButtons: [GooeyPlusButton],
            gooeyTray: GooeyActionsTray,
            padDip: 12.0);
    }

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
            _desktopGlassFailure = $"{error.GetType().Name}: {error.Message}";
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

    private int _captureCleanupCount;
    private static bool CanSampleDesktop(bool armed, bool busy, bool hasCapture, bool visible, bool minimized)
        => visible && !minimized && !armed && !busy && !hasCapture;

    private bool ShouldRunLiveDesktopGlass(DesktopGlassProfile profile)
    {
        // SourceInitialized runs before persisted preferences are loaded.
        // Never start the decorative desktop sampler even briefly in editor-only mode.
        if (!_capturePreferencesLoaded || _settings.EditorOnly || _shutdown.IsCancellationRequested ||
            _captureCleanupCount > 0 || !CanSampleDesktop(_armed, _captureBusy, _capture is not null, IsVisible, WindowState == WindowState.Minimized))
            return false;
        if (DesktopGlassFaulted || _captureSmoke || _materialSmoke || !profile.EnableLiveDesktopGlass)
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
        // Retry a failed runtime only on an explicit return from Lite or reduced transparency.
        // Activation, size and cadence changes must never cause a retry loop.
        if (profile.EnableLiveDesktopGlass && _resumeGlassOnLiveProfile && _glassObserversAttached)
            _desktopGlassFailure = null;
        _resumeGlassOnLiveProfile = !profile.EnableLiveDesktopGlass;
        var wantLiveGlass = !ShouldUseHomeGlass && ShouldRunLiveDesktopGlass(profile);

        if (!_captureSmoke)
        {
            try
            {
                // Disabled profiles use zero-width lens values for the local surface.
                // Stop capture before touching the effect and keep its last live parameters.
                if (wantLiveGlass)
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
                    if (_motionDemo && _motionBackdropHwnd != 0 && Fx.Glass.GetCaptureSourceWindow(this) != _motionBackdropHwnd)
                        Fx.Glass.SetCaptureSourceWindow(this, _motionBackdropHwnd);
                    if (!Fx.Glass.GetIsEnabled(this))
                        Fx.Glass.SetIsEnabled(this, true);
                }
                else
                {
                    if (Fx.Glass.GetIsEnabled(this))
                        Fx.Glass.SetIsEnabled(this, false);
                    if (Fx.Glass.GetReducedTransparencyMode(this) != profile.ReducedTransparency)
                        Fx.Glass.SetReducedTransparencyMode(this, profile.ReducedTransparency);
                    if (AllowsTransparency)
                        Background = Brushes.Transparent;
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                _desktopGlassFailure = $"{error.GetType().Name}: {error.Message}";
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
        if (liveGlassRequested && !DesktopGlassFaulted && !_captureSmoke)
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
                _desktopGlassFailure = $"{error.GetType().Name}: {error.Message}";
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

        var isAppleStyle = _settings.GlassStyle == GlassStyleProfile.AppleLiquidGlass && !profile.ReducedTransparency;
        if (isAppleStyle && ShouldUseHomeGlass)
        {
            StartHomeGlass();
            if (_homeActive) return;
        }
        StopHomeGlass();
        if (isAppleStyle)
            InitializeAppleLiquidGlassHosts();

        var appleMode = AppleLiquidGlassSpec.ResolveMode(
            _settings.GlassStyle,
            _settings.ReduceTransparency,
            IsVisible,
            WindowState == WindowState.Minimized,
            IsActive || _glassBench,
            _armed,
            _sessionRecording,
            _captureBusy || _capture is not null,
            _motionDemo);

        if (BackdropStage is not null)
        {
            if (appleMode != AppleGlassRenderMode.Interactive && BackdropStage.RenderTransform == _glassZoom)
                BackdropStage.RenderTransform = Transform.Identity;
            if (isAppleStyle || AppleLiquidGlassSession.TryGet(BackdropStage, out _))
                AppleLiquidGlassSession.GetOrCreate(BackdropStage).SetRenderMode(appleMode);
        }

        ChromeGlass.ApplyGlobalStyle(_settings.GlassStyle, _settings.ReduceTransparency, liveDesktopGlassActive: liveGlassActive);
        GooeyTrayGlass?.SetExternalMaterialSuppressed(isAppleStyle);
        _appleNavController?.SyncState(isAppleStyle && appleMode != AppleGlassRenderMode.Stopped);
        _homeMergeHost?.SyncStyle();
        _gooeyMergeHost?.SyncStyle();
    }

    private bool AttachMotionBackdropSource(nint backdropHwnd, out string attachResult)
    {
        _motionBackdropHwnd = backdropHwnd;
        if (DesktopGlassFaulted || _captureSmoke || backdropHwnd == 0)
        {
            attachResult = $"skipped (faulted={DesktopGlassFaulted}, captureSmoke={_captureSmoke}, hwnd={backdropHwnd})";
            return false;
        }

        try
        {
            Fx.Glass.SetCaptureSourceWindow(this, backdropHwnd);
            var bound = Fx.Glass.GetCaptureSourceWindow(this);
            SyncDesktopGlass();
            attachResult = $"ok (requested=0x{backdropHwnd:X}, bound=0x{bound:X})";
            return bound == backdropHwnd;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _desktopGlassFailure = $"{error.GetType().Name}: {error.Message}";
            attachResult = $"error ({error.GetType().Name}: {error.Message})";
            Trace.WriteLine("Failed to bind motion demo CaptureSourceWindow: " + error.Message);
            SyncDesktopGlass();
            return false;
        }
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

        if (!_captureSmoke && !DesktopGlassFaulted)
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
        _homeFailed = true;
        StopHomeGlass();
        if (_glassObserversAttached)
        {
            _glassRuntimeStateDescriptor?.RemoveValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassDiagnosticsDescriptor?.RemoveValueChanged(this, OnDesktopGlassRuntimeChanged);
            _glassObserversAttached = false;
        }

        _appleNavController?.Dispose();
        _appleNavController = null;
        _homeMergeHost?.Dispose();
        _homeMergeHost = null;
        _gooeyMergeHost?.Dispose();
        _gooeyMergeHost = null;
        if (BackdropStage is not null)
            AppleLiquidGlassSession.DisposeFor(BackdropStage);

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
        var wpfTier = RenderCapability.Tier >> 16;
        var appleSummary = BackdropStage is not null && AppleLiquidGlassSession.TryGet(BackdropStage, out var appleSession) && appleSession is not null
            ? " | " + appleSession.FormatDiagnostics()
            : "";
        if (_captureSmoke || DesktopGlassFaulted)
            return $"DesktopGlass: disabled/faulted (captureSmoke={_captureSmoke}, faulted={DesktopGlassFaulted}, wpfTier={wpfTier}, style={_settings.GlassStyle}, reduceTransparency={_settings.ReduceTransparency}, lastError={_desktopGlassFailure ?? "none"}){appleSummary}";
        try
        {
            var enabled = Fx.Glass.GetIsEnabled(this);
            var sourceHwnd = Fx.Glass.GetCaptureSourceWindow(this);
            var state = Fx.Glass.GetRuntimeState(this);
            var diag = Fx.Glass.GetDiagnostics(this);
            var err = Fx.Glass.GetLastError(this);
            var errText = err is null ? "none" : $"{err.GetType().Name}: {err.Message}";
            return FormattableString.Invariant(
                $"DesktopGlass: enabled={enabled}, source=0x{sourceHwnd:X}, state={state}, usingFallback={diag?.UsingFallback}, rdpFallback={diag?.UsingRemoteDesktopFallback}, batterySaver={diag?.UsingBatterySaverMode}, fps={diag?.CurrentFps}, frameMs={diag?.FrameTimeMs:F2}, captureMs={diag?.CaptureTimeMs:F2}, renderMs={diag?.RenderTimeMs:F2}, dropped={diag?.DroppedFrames}, monitors={diag?.ActiveMonitorCount}, wpfTier={wpfTier}, style={_settings.GlassStyle}, reduceTransparency={_settings.ReduceTransparency}, lastError={errText}") + appleSummary;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return $"DesktopGlass: unavailable ({error.GetType().Name}: {error.Message}, wpfTier={wpfTier}){appleSummary}";
        }
    }

    private static Color ColorFromRgb(uint rgb)
        => Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));
}
