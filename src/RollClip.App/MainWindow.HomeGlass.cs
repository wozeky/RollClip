using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    public static readonly DependencyProperty HomeOpticsProperty =
        DependencyProperty.Register(nameof(HomeOptics), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public bool HomeOptics => (bool)GetValue(HomeOpticsProperty);

    private HomeRenderer? _homeRenderer;
    private bool _homeActive, _homeFailed, _homeQueued, _homeManual, _profilingLegacy;
    private bool _homeBench => _glassBench && Environment.GetEnvironmentVariable("ROLLCLIP_HOME_LAB") == "1";
    private float _stretch, _sliderLensGain;
    private double? _drag;
    private double _dragLensX;
    private int _dragPreviewSeconds;
    private Slider? _activeStageSlider;
    private Vector4 _homeFlow;
    private long _lastFlowInput;
    private Point _lastFlowPoint;
    private float _flowGain;

    private ChromeGlass[] StageGlassHosts =>
    [
        TopNavGlass,
        DurationPillHost,
        RecentClipStrip,
        GooeyTrayGlass,
        LibraryFilterGlass,
        LibraryActionDockGlass,
        QuickPreviewBar,
        SettingsSidebarGlass,
        SettingsContentGlass,
        ToastHost
    ];

    private bool IsOverStageGlass()
    {
        if (TopNavGlass.IsMouseOver || ToastHost.IsMouseOver)
            return true;
        if (HomePanel.IsVisible)
            return DurationPillHost.IsMouseOver || DurationPillHost.IsMouseCaptured ||
                   RecentClipStrip.IsMouseOver;
        if (LibraryPanel.IsVisible)
            return GooeyTrayGlass.IsMouseOver || MergeClipsButton.IsMouseOver ||
                   RecoverClipsButton.IsMouseOver || LibraryFilterGlass.IsMouseOver ||
                   LibraryActionDockGlass.IsMouseOver || QuickPreviewBar.IsMouseOver;
        if (SettingsPanel.IsVisible)
            return SettingsSidebarGlass.IsMouseOver || SystemGain.IsMouseOver || MicrophoneGain.IsMouseOver;
        return false;
    }

    // liquidGL-inspired local displacement, in DIPs. Reuse the finite spring
    // scheduler instead of keeping an animation loop alive over a static page.
    private void TrackGlass(Point point)
    {
        if (!_homeActive || _homeManual || !MotionCraft.CanAnimate) return;
        var now = Stopwatch.GetTimestamp();
        double ms = Stopwatch.GetElapsedTime(_lastFlowInput, now).TotalMilliseconds;
        var delta = point - _lastFlowPoint;
        _lastFlowInput = now;
        _lastFlowPoint = point;
        if (ms > 100 || delta.LengthSquared < .001) return;
        if (!IsOverStageGlass()) return;
        if (DurationPillHost.IsMouseOver || DurationPillHost.IsMouseCaptured ||
            SystemGain.IsMouseOver || MicrophoneGain.IsMouseOver)
            delta.Y = 0;
        double length = delta.Length;
        if (length < .01) return;
        double strength = Math.Min(4, length * 15 / Math.Max(1, ms)) / length;
        _homeFlow = new((float)point.X, (float)point.Y, (float)(delta.X * strength), (float)(delta.Y * strength));
        _flowGain = 1;
        QueueHome();
        MotionCraft.Springs.Cancel(this, "HomeFlow");
        MotionCraft.Springs.Animate(this, "HomeFlow", 1, 0, GlassMotion.Unfold,
            value => { _flowGain = (float)Math.Clamp(value, 0, 1); QueueHome(); });
    }

    private bool ShouldUseHomeGlass => !_homeFailed && !_profilingLegacy &&
        (_smokeMarker is null || _homeBench) &&
        AppleLiquidGlassSpec.ShouldEnableStageGlass(
            _settings.GlassStyle,
            _settings.ReduceTransparency,
            SystemParameters.HighContrast,
            IsLoaded,
            IsVisible,
            _homeBench || IsActive,
            WindowState == WindowState.Minimized,
            _homeBench ? false : _captureBusy,
            _homeBench ? false : _armed,
            _homeBench ? false : _sessionRecording,
            _homeBench ? false : (_capture is not null || _captureCleanupCount > 0),
            HomePanel.IsVisible,
            LibraryPanel.IsVisible,
            SettingsPanel.IsVisible);

    private void InitializeHomeGlass()
    {
        Activated += (_, _) => { if (_homeFailed) _homeFailed = false; };
        DpiChanged += (_, _) => ResetHomeDevice();
        RootSurface.PreviewMouseMove += (_, e) => TrackGlass(e.GetPosition(RootSurface));
        RootSurface.SizeChanged += (_, _) => QueueHome();
        SettingsScroll.ScrollChanged += (_, _) =>
        {
            if (_homeActive && _sliderLensGain > 0.01f)
                QueueHome();
        };

        FrameworkElement[] watched =
        [
            TopNavGlass, DurationPillHost, ReplayLength, RecentClipStrip,
            GooeyTrayGlass, GooeyActionsTray, LibraryFilterGlass,
            LibraryActionDockGlass, SettingsSidebarGlass, SettingsContentGlass,
            MergeClipsButton, RecoverClipsButton, QuickPreviewBar, ToastHost,
            CoreFixActionButton, CoreStopRecordingButton, OnboardingTryButton, OnboardingSkipButton
        ];
        foreach (var item in watched)
        {
            item.SizeChanged += (_, _) => QueueHome();
            if (item is not Button button) continue;
            button.MouseEnter += (_, _) => QueueHome();
            button.MouseLeave += (_, _) => QueueHome();
            button.IsKeyboardFocusedChanged += (_, _) => QueueHome();
            button.PreviewMouseLeftButtonDown += (_, _) => QueueHome();
            button.PreviewMouseLeftButtonUp += (_, _) => QueueHome();
            button.LostMouseCapture += (_, _) => QueueHome();
        }

        foreach (var panel in new UIElement[] { HomePanel, LibraryPanel, SettingsPanel, ToastHost, QuickPreviewBar, RecentClipStrip })
        {
            panel.IsVisibleChanged += (_, _) => Dispatcher.InvokeAsync(() =>
            {
                if (!IsLoaded || _homeFailed || _settings.GlassStyle != GlassStyleProfile.AppleLiquidGlass)
                    return;
                if (_homeActive && ShouldUseHomeGlass)
                    QueueHome();
                else
                    SyncDesktopGlass();
            });
        }

        ReplayLength.SelectionChanged += (_, _) =>
        {
            if (_homeActive) QueueHome();
        };

        foreach (var slider in new[] { SystemGain, MicrophoneGain })
        {
            slider.MouseEnter += (_, _) => SetStageSliderLens(slider, true);
            slider.PreviewMouseLeftButtonDown += (_, _) => SetStageSliderLens(slider, true);
            slider.PreviewMouseLeftButtonUp += (_, _) =>
            {
                if (!slider.IsMouseOver) SetStageSliderLens(slider, false);
            };
            slider.MouseLeave += (_, _) =>
            {
                if (!slider.IsMouseCaptured) SetStageSliderLens(slider, false);
            };
            slider.LostMouseCapture += (_, _) =>
            {
                if (!slider.IsMouseOver) SetStageSliderLens(slider, false);
            };
            slider.ValueChanged += (_, _) =>
            {
                if (_homeActive && ReferenceEquals(_activeStageSlider, slider) && _sliderLensGain > 0.01f)
                    QueueHome();
            };
        }

        // Pointer-following duration lens: previews & estimates while dragging, commits ONCE on release.
        DurationPillHost.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (!_homeActive) return;
            _dragPreviewSeconds = _selectedReplaySeconds;
            DurationPillHost.CaptureMouse();
            MoveLens(e.GetPosition(ReplayLength).X);
            e.Handled = true;
        };
        DurationPillHost.PreviewMouseMove += (_, e) =>
        {
            if (_homeActive && DurationPillHost.IsMouseCaptured)
                MoveLens(e.GetPosition(ReplayLength).X);
        };
        DurationPillHost.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!DurationPillHost.IsMouseCaptured) return;
            DurationPillHost.ReleaseMouseCapture();
            e.Handled = true;
        };
        DurationPillHost.LostMouseCapture += (_, _) =>
        {
            var commitSec = _dragPreviewSeconds;
            _drag = null;
            _stretch = 0;
            if (commitSec > 0)
                SelectReplayDuration(commitSec, commit: true);
            QueueHome();
        };
    }

    private void SyncStageSliderThumbOpacity()
    {
        foreach (var s in new[] { SystemGain, MicrophoneGain })
        {
            var opacity = _homeActive && SettingsPanel.IsVisible && ReferenceEquals(_activeStageSlider, s) && _sliderLensGain > 0.01f
                ? Math.Clamp(1.0 - _sliderLensGain * 1.6, 0.0, 1.0)
                : 1.0;
            if (Math.Abs(MotionCraft.GetThumbBodyOpacity(s) - opacity) > 0.005)
                MotionCraft.SetThumbBodyOpacity(s, opacity);
        }
    }

    internal void SetStageSliderLens(Slider slider, bool active)
    {
        if (!_homeActive || _homeManual)
        {
            _activeStageSlider = active ? slider : null;
            _sliderLensGain = active ? 1f : 0f;
            SyncStageSliderThumbOpacity();
            return;
        }
        if (active) _activeStageSlider = slider;
        MotionCraft.Springs.Animate(this, "SliderLens", _sliderLensGain, active ? 1.0 : 0.0,
            active ? GlassMotion.Unfold : GlassMotion.Fold,
            v =>
            {
                _sliderLensGain = (float)Math.Clamp(v, 0, 1);
                if (_sliderLensGain <= 0.005f && !active)
                    _activeStageSlider = null;
                SyncStageSliderThumbOpacity();
                QueueHome();
            });
    }

    private void MoveLens(double x)
    {
        int count = ReplayLength.Items.Count;
        if (count == 0 || ReplayLength.ActualWidth <= 0) return;
        double pad = ReplayLength.Padding.Left;
        double innerW = Math.Max(1, ReplayLength.ActualWidth - ReplayLength.Padding.Left - ReplayLength.Padding.Right);
        double step = innerW / count;
        double clamped = Math.Clamp(x, pad + step * .5, pad + innerW - step * .5);

        // Constrain visual lag to <= 4 DIP and horizontal stretch to <= 8%
        double prev = _dragLensX > 0 ? _dragLensX : clamped;
        double delta = Math.Clamp(clamped - prev, -4.0, 4.0);
        _dragLensX = Math.Abs(clamped - prev) > 12 ? clamped - Math.Sign(clamped - prev) * 4.0 : prev + delta;
        _stretch = (float)Math.Min(1.0, Math.Abs(clamped - prev) / 14.0);
        _drag = _dragLensX;

        int index = Math.Clamp((int)((clamped - pad) / step), 0, count - 1);
        if (ReplayLength.Items[index] is DurationStopOption opt && opt.Seconds != _dragPreviewSeconds)
        {
            _dragPreviewSeconds = opt.Seconds;
            SelectReplayDuration(opt.Seconds, commit: false);
        }
        QueueHome();
    }

    private void ResetHomeDevice()
    {
        _homeFailed = false;
        if (_homeActive)
        {
            HomeGlassLayer.Source = null;
            _homeRenderer?.Dispose();
            _homeRenderer = null;
            QueueHome();
        }
    }

    private void RefreshStageGlassAfterResourceChange()
    {
        if (!_homeActive || _homeRenderer is null) return;
        HomeGlassLayer.Source = null;
        HomeGlassLayer.Source = _homeRenderer.Presenter.Source;
        HomeGlassLayer.Visibility = Visibility.Visible;
        HomeGlassLayer.InvalidateVisual();
        QueueHome();
    }

    private void QueueHome()
    {
        if (!_homeActive || _homeManual || _homeQueued) return;
        _homeQueued = true;
        Dispatcher.InvokeAsync(() =>
        {
            _homeQueued = false;
            if (!_homeActive || _homeManual) return;
            if (!ShouldUseHomeGlass) { SyncDesktopGlass(); return; }
            try { DrawHome(0); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.WriteLine("Stage glass renderer unavailable: " + ex);
                _homeFailed = true;
                SyncDesktopGlass();
            }
        }, DispatcherPriority.Render);
    }

    private readonly NavGlyphs _navGlyphs = new();

    private void SetNavSurface(bool enabled)
    {
        NavFold.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
        foreach (var button in new[] { HomeNav, LibraryNav, SettingsNav })
        {
            if (enabled)
            {
                button.Width = NavGlyphs.Slot;
                button.Height = NavGlyphs.Height;
                button.Template = (ControlTemplate)FindResource("OpticalNavHit");
            }
            else
            {
                button.ClearValue(WidthProperty);
                button.ClearValue(HeightProperty);
                button.ClearValue(TemplateProperty);
            }
        }
        LibraryNav.Margin = enabled ? default : new Thickness(4, 0, 4, 0);
    }

    private void StartHomeGlass()
    {
        if (_homeActive) return;
        _homeActive = true;
        SetValue(HomeOpticsProperty, true);
        HomeGlow.BeginAnimation(OpacityProperty, null);
        if (AppleLiquidGlassSession.TryGet(BackdropStage, out var session))
            session?.SetRenderMode(AppleGlassRenderMode.Stopped);
        _appleNavController?.SyncState(false);
        ChromeGlass.ApplyGlobalStyle(GlassStyleProfile.Lite, true);
        _gooeyMergeHost?.SyncStyle();
        foreach (var face in StageGlassHosts)
            face.SetExternalMaterialSuppressed(true);
        ActiveNavThumb.Opacity = 0;
        SetNavSurface(true);
        DurationLensOverlay.Visibility = Visibility.Collapsed;
        HomeGlassLayer.Visibility = Visibility.Visible;
        BackdropStage.Opacity = 0;
        QueueHome();
    }

    private void StopHomeGlass()
    {
        if (!_homeActive) return;
        _homeActive = false;
        SetValue(HomeOpticsProperty, false);
        MotionCraft.Springs.Cancel(this, "HomeFlow");
        MotionCraft.Springs.Cancel(this, "SliderLens");
        MotionCraft.Springs.Cancel(this, "CorePulse");
        _lastFlowInput = 0;
        _flowGain = 0;
        _stretch = _sliderLensGain = _corePulse = 0;
        _drag = null;
        _activeStageSlider = null;
        SyncStageSliderThumbOpacity();
        if (DurationPillHost.IsMouseCaptured) DurationPillHost.ReleaseMouseCapture();
        HomeGlassLayer.Visibility = Visibility.Collapsed;
        HomeGlassLayer.Source = null;
        BackdropStage.Opacity = 1;
        _homeRenderer?.Dispose();
        _homeRenderer = null;
        ActiveNavThumb.Opacity = 1;
        SetNavSurface(false);
        DurationLensOverlay.Visibility = Visibility.Visible;
        foreach (var face in StageGlassHosts)
            face.SetExternalMaterialSuppressed(false);
        UpdateDurationLensOverlay(animate: false);
    }

    private void DrawHome(float time)
    {
        float dpi = (float)VisualTreeHelper.GetDpi(RootSurface).DpiScaleX;
        uint w = (uint)Math.Round(RootSurface.ActualWidth * dpi), h = (uint)Math.Round(RootSurface.ActualHeight * dpi);
        if (w < 16 || h < 16) return;
        if (_homeRenderer == null || _homeRenderer.Width != w || _homeRenderer.Height != h)
        {
            HomeGlassLayer.Source = null;
            _homeRenderer?.Dispose();
            _homeRenderer = null;
            _homeRenderer = new(w, h, _homeBench, new WindowInteropHelper(this).Handle, QueueHome);
            HomeGlassLayer.Source = _homeRenderer.Presenter.Source;
        }

        SyncStageSliderThumbOpacity();

        var scene = new GlassScene();
        Vector4 fullClip = new(0, 0, w, h);

        bool TryBox(FrameworkElement el, out Vector4 box)
        {
            box = default;
            if (!el.IsVisible || el.ActualWidth <= 1 || el.ActualHeight <= 1)
                return false;
            try
            {
                var p = el.TranslatePoint(default, RootSurface);
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
                    return false;
                box = new Vector4((float)p.X, (float)p.Y, (float)el.ActualWidth, (float)el.ActualHeight) * dpi;
                return box.Z > 1 && box.W > 1;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        void Add(FrameworkElement el, float radius, StageGlassMaterial material = StageGlassMaterial.Clear,
            uint kind = 0, Vector4 motion = default)
        {
            if (!TryBox(el, out var box)) return;
            if (el is Button button && button.IsEnabled)
            {
                motion.X = button.IsMouseOver || button.IsKeyboardFocused ? 1 : 0;
                motion.Y = button.IsPressed ? 1 : 0;
            }
            scene.Add(new(box, fullClip, motion, radius * dpi, kind, scene.Groups, 0, (uint)material));
        }

        Vector4 navLens = default;
        float navLift = 0f;
        if (TryBox(TopNavTrack, out var navTrackBox))
        {
            float sx = (float)Math.Clamp(ActiveNavThumbScale.ScaleX, 0.9, 1.15);
            float halfW = navTrackBox.Z / 6;
            float halfH = navTrackBox.W * .5f;
            float cx = navTrackBox.X + (float)_navThumbCurrentX * dpi + halfW;
            float cy = navTrackBox.Y + navTrackBox.W * 0.5f;
            navLens = new Vector4(cx, cy, halfW, halfH);
            navLift = Math.Clamp((float)((_navSwellScale - 1.0) * 14.0 + Math.Abs(sx - 1.0) * 5.0), 0f, 1f);
        }

        Vector4 controlLens = default;
        float controlLift = 0f;
        float controlUvScale = 0.84f;

        if (HomePanel.IsVisible)
        {
            if (DurationSection.IsVisible)
            {
                Add(DurationPillHost, 26, StageGlassMaterial.Regular);

                if (TryBox(ReplayLength, out var track) && TryBox(DurationPillHost, out var pill))
                {
                    int itemCount = Math.Max(1, ReplayLength.Items.Count);
                    int idx = Math.Clamp(ReplayLength.SelectedIndex, 0, itemCount - 1);
                    float padPx = (float)ReplayLength.Padding.Left * dpi;
                    float usableZ = Math.Max(1f, track.Z - (float)(ReplayLength.Padding.Left + ReplayLength.Padding.Right) * dpi);
                    float step = usableZ / itemCount;
                    float x = _drag is double drag
                        ? track.X + (float)drag * dpi
                        : track.X + padPx + (idx + 0.5f) * step;
                    // Max 8% stretch during drag, keeping the single value crisp inside the crystal lens.
                    float baseRx = Math.Max(34f * dpi, step * 0.48f);
                    float rx = baseRx * (1f + 0.08f * _stretch);
                    float ry = 22f * dpi * (1f - 0.03f * _stretch);
                    float minX = track.X + padPx + Math.Min(step * 0.5f, rx * 0.85f);
                    float maxX = track.X + padPx + usableZ - Math.Min(step * 0.5f, rx * 0.85f);
                    x = Math.Clamp(x, minX, Math.Max(minX, maxX));
                    controlLens = new(x, pill.Y + pill.W * .5f, rx, ry);
                    controlLift = _drag.HasValue ? 0.92f : 0.48f;
                    controlUvScale = _drag.HasValue ? 0.82f : 0.88f;
                }
            }

            if (RecentClipStrip.IsVisible)
                Add(RecentClipStrip, 18, StageGlassMaterial.Regular);
        }
        else if (LibraryPanel.IsVisible)
        {
            if (TryBox(GooeyTrayGlass, out var trayGlassBox))
            {
                double maxTrayDip = double.IsFinite(GooeyActionsTray.MaxWidth)
                    ? Math.Min(GooeyActionsTray.ActualWidth, GooeyActionsTray.MaxWidth)
                    : GooeyActionsTray.ActualWidth;
                if (maxTrayDip >= 6 && TryBox(GooeyActionsTray, out var trayBox) && TryBox(GooeyPlusButton, out var plusBox))
                {
                    float visibleW = Math.Min(trayBox.Z, Math.Max(0f, plusBox.X - trayBox.X));
                    if (visibleW >= 6 * dpi)
                    {
                        var group = scene.Groups;
                        float pad = 3 * dpi;
                        var capsule = new Vector4(trayBox.X - pad, trayGlassBox.Y, visibleW + pad * 1.5f, trayGlassBox.W);
                        var trigger = new Vector4(plusBox.X - pad, trayGlassBox.Y, plusBox.Z + pad * 2, trayGlassBox.W);
                        float fuse = Math.Clamp(visibleW / (60f * dpi), 0.35f, 1f) * 18 * dpi;
                        uint triggerKind = trigger.Z > trigger.W * 1.12f ? 0u : 1u;
                        scene.Add(new(capsule, fullClip, new(0, 0, 1, fuse), capsule.W * .5f, 0, group, 0, (uint)StageGlassMaterial.Clear));
                        scene.Add(new(trigger, fullClip, new(0, 0, 1, fuse), trigger.W * .5f, triggerKind, group, 0, (uint)StageGlassMaterial.Clear));
                    }
                    else
                    {
                        Add(GooeyTrayGlass, 18, StageGlassMaterial.Clear);
                    }
                }
                else
                {
                    Add(GooeyTrayGlass, 18, StageGlassMaterial.Clear);
                }
            }

            Add(MergeClipsButton, 17, StageGlassMaterial.Clear);
            Add(RecoverClipsButton, 17, StageGlassMaterial.Clear);
            Add(LibraryFilterGlass, 18, StageGlassMaterial.Regular);
            Add(LibraryActionDockGlass, 27, StageGlassMaterial.Regular);
            Add(QuickPreviewBar, 16, StageGlassMaterial.Regular);
        }
        else if (SettingsPanel.IsVisible)
        {
            Add(SettingsSidebarGlass, 22, StageGlassMaterial.Regular);
            Add(SettingsContentGlass, 22, StageGlassMaterial.FrostedSheet);

            if (_activeStageSlider is { } slider && _sliderLensGain > 0.01f &&
                TryBox(slider, out var sliderBox) && TryBox(SettingsContentGlass, out var contentBox))
            {
                double span = Math.Max(1.0, slider.Maximum - slider.Minimum);
                double frac = Math.Clamp((slider.Value - slider.Minimum) / span, 0.0, 1.0);
                float thumbHalf = 11f * dpi;
                float usable = Math.Max(1f, sliderBox.Z - thumbHalf * 2f);
                float cx = sliderBox.X + thumbHalf + (float)(frac * usable);
                float cy = sliderBox.Y + sliderBox.W * 0.5f;
                if (cy >= contentBox.Y + 12 * dpi && cy <= contentBox.Y + contentBox.W - 12 * dpi)
                {
                    float rx = (16f + 10f * _sliderLensGain) * dpi;
                    float ry = (10f + 5.5f * _sliderLensGain) * dpi;
                    controlLens = new Vector4(cx, cy, rx, ry);
                    controlLift = _sliderLensGain;
                    controlUvScale = 0.76f;
                }
            }
        }

        if (ToastHost.IsVisible)
            Add(ToastHost, 18, StageGlassMaterial.Regular);

        var flow = _homeFlow * new Vector4(1, 1, _flowGain, _flowGain) * dpi;
        var navUvScale = Math.Clamp(0.92f - 0.10f * navLift, 0.80f, 0.94f);
        var lensParams = new Vector4(navLift, controlLift, navUvScale, controlUvScale);
        var coreState = new Vector4(0.44f, _coreBrightness, _coreRecordingCopper, _corePulse);
        _homeRenderer.Draw(scene, time, dpi, WindowState == WindowState.Maximized ? 0 : 18 * dpi,
            flow, navLens, controlLens, lensParams, navTrackBox,
            _navGlyphs.Get(HomeNav.Content?.ToString() ?? "", LibraryNav.Content?.ToString() ?? "",
                SettingsNav.Content?.ToString() ?? ""),
            coreState);
    }
}
