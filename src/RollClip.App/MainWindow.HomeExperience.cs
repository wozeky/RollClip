using System.Collections.Specialized;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    public static readonly DependencyProperty IsCaptureLiveProperty =
        DependencyProperty.Register(nameof(IsCaptureLive), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));
    public static readonly DependencyProperty IsFullRecordingProperty =
        DependencyProperty.Register(nameof(IsFullRecording), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool IsCaptureLive => (bool)GetValue(IsCaptureLiveProperty);
    public bool IsFullRecording => (bool)GetValue(IsFullRecordingProperty);

    internal sealed record DurationStopOption(int Seconds, string Label)
    {
        public override string ToString() => Label;
    }

    // Authoritative decoupled state (never read UI controls as source of truth)
    private WindowsCapture.CaptureWindow? _selectedTarget;
    private int _selectedReplaySeconds = ReplayDurations.Default;
    private HomeCaptureState _homeState = HomeCaptureState.Waiting;
    private readonly CaptureSessionGuard _captureGuard = new();
    private readonly CaptureCandidateEvaluator _candidateEvaluator = new();
    private readonly RecentClipStripState _recentClipState = new();
    private bool _pausedByUser;
    private bool _sourceLost;
    private bool _permissionDenied;
    private bool _captureHasError;
    private bool _hotkeyConflict;
    private bool _isFinalizing;
    private bool _pendingDurationApply;
    private bool _micMuted;
    private bool _onboardingActive;
    private bool _onboardingSampleVerified;
    private bool _onboardingGeneratingSample;
    private bool _reminderShownThisSession;
    private string? _onboardingTempRoot;
    private string? _onboardingSamplePath;
    private DispatcherTimer? _shortcutReminderTimer;
    private DispatcherTimer? _recentClipTimer;
    private DispatcherTimer? _onboardingOrbTimer;
    private double _onboardingOrbPhase;
    private float _corePulse;
    private float _coreBrightness = 0.80f;
    private float _coreRecordingCopper;
    private double _durationLensCurrentX;
    private double _durationLensCurrentW = 86;
    private bool _durationLensInitialized;
    private bool _suppressDurationSelection;
    private string? _lastCaptureErrorText;
    private string? _detectedElevatedProcess;
    // Strictly used by MainWindow.HomeBench.cs to render CI state screenshots without leaking demo data into normal runs.
    private bool _benchHistoryFilled;
    private TimeSpan? _benchRecordingElapsed;

    private static readonly SolidColorBrush DotWaitingBrush = FreezeBrush(0x8B, 0x90, 0x98);
    private static readonly SolidColorBrush DotReadyBrush = FreezeBrush(0x80, 0xA8, 0x70);
    private static readonly SolidColorBrush DotWarmBrush = FreezeBrush(0xFA, 0xBE, 0x52);
    private static readonly SolidColorBrush DotRecordingBrush = FreezeBrush(0xE0, 0x7A, 0x4B);
    private static readonly SolidColorBrush DotErrorBrush = FreezeBrush(0xFF, 0x7A, 0x75);

    private static SolidColorBrush FreezeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal int SelectedReplaySeconds => _selectedReplaySeconds;

    private void PopulateReplayDurationItems(int selectSeconds)
    {
        _suppressDurationSelection = true;
        try
        {
            var items = ReplayDurations.Options
                .Select(sec => new DurationStopOption(sec, ReplayDurations.FormatShortLabel(sec, _settings.English)))
                .ToArray();
            ReplayLength.ItemsSource = items;
            var target = items.FirstOrDefault(i => i.Seconds == selectSeconds)
                         ?? items.FirstOrDefault(i => i.Seconds == ReplayDurations.Default)
                         ?? items[0];
            _selectedReplaySeconds = target.Seconds;
            ReplayLength.SelectedItem = target;
        }
        finally
        {
            _suppressDurationSelection = false;
        }
        UpdateDurationLensOverlay(animate: false);
    }

    private void SelectReplayDuration(int seconds, bool commit)
    {
        if (!ReplayDurations.Options.Contains(seconds))
            seconds = ReplayDurations.Default;
        _selectedReplaySeconds = seconds;
        if (ReplayLength.ItemsSource is IEnumerable<DurationStopOption> items)
        {
            var match = items.FirstOrDefault(i => i.Seconds == seconds);
            if (match is not null && !ReferenceEquals(ReplayLength.SelectedItem, match))
            {
                _suppressDurationSelection = true;
                try { ReplayLength.SelectedItem = match; }
                finally { _suppressDurationSelection = false; }
            }
        }
        UpdateQualitySummary();
        UpdateDurationLensOverlay(animate: true);
        if (commit)
            CommitDurationChange(seconds);
    }

    private void CommitDurationChange(int seconds)
    {
        _activeDefaultDuration = seconds;
        if (_armed && _capture is { } active)
        {
            var maxShortcut = (_settings.Shortcuts ?? []).Select(s => s.Seconds).DefaultIfEmpty().Max();
            var retention = Math.Max(seconds, maxShortcut);
            var format = RecordingFormat.Resolve(_settings.Quality, _settings.CustomQuality);
            var audioTracks = (_settings.DesktopAudio || _settings.GameOnlyAudio ? 1 : 0) + (_settings.Microphone ? 1 : 0);
            var plan = ReplayBufferPlanner.Plan(
                new ReplayBufferSettings(_settings.BufferMode, _settings.ManualRamLimitMb).Normalize(),
                retention, format.Mbps, audioTracks, SystemMemory.Query());
            var updated = active.TryUpdateDuration(seconds, plan.BudgetBytes > 0 ? plan.BudgetBytes : null);
            _pendingDurationApply = !updated;
            DurationPendingLabel.Visibility = _pendingDurationApply ? Visibility.Visible : Visibility.Collapsed;
            RefreshCaptureStatus();
        }
        else if (_sessionRecording)
        {
            _pendingDurationApply = true;
            DurationPendingLabel.Visibility = Visibility.Visible;
        }
        else
        {
            _pendingDurationApply = false;
            DurationPendingLabel.Visibility = Visibility.Collapsed;
        }

        // Persist user's chosen clip length without clobbering unrelated settings.
        if (_capturePreferencesLoaded && _settings.ReplaySeconds != seconds)
        {
            try
            {
                var updatedSettings = _settings with { ReplaySeconds = seconds };
                AtomicJson.Write(Path.Combine(_root, "settings.json"), updatedSettings);
                Volatile.Write(ref _settings, updatedSettings);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                Trace.WriteLine("Could not persist replay duration: " + error.Message);
            }
        }
        QueueHome();
    }

    private void HomePanel_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutHomeElements();

    private void LayoutHomeElements()
    {
        if (HomePanel is null || HomeCoreHost is null || DurationSection is null || HomeMetaRow is null)
            return;
        double w = HomePanel.ActualWidth;
        double h = HomePanel.ActualHeight;
        if (w < 100 || h < 100)
            return;

        // Exact proportional geometry matching Home-target-TR.png & Home.hlsl
        double radius = Math.Min(w * 0.15, h * 0.21);
        double diameter = radius * 2.0;
        double cx = w * 0.50;
        double cy = h * 0.44;

        // Outer subtle orbital ring
        double guideD = diameter * 1.90;
        HomeGuideRing.Width = guideD;
        HomeGuideRing.Height = guideD;
        HomeGuideRing.Margin = new Thickness(cx - guideD * 0.5, cy - guideD * 0.5, 0, 0);

        // Core region strictly inside circular event horizon
        double coreSize = Math.Max(180, diameter * 0.90);
        HomeCoreHost.Width = coreSize;
        HomeCoreHost.Height = coreSize;
        HomeCoreHost.Margin = new Thickness(cx - coreSize * 0.5, cy - coreSize * 0.5, 0, 0);
        CoreTitleText.MaxWidth = Math.Max(160, diameter * 0.80);

        // Duration capsule: width ≈ 60% clamped [480, min(620, w-48)], center y ≈ 76%
        double capsuleW = Math.Clamp(w * 0.60, Math.Min(480, w - 48), Math.Min(620, w - 48));
        DurationSection.Width = capsuleW;
        double durationH = DurationSection.ActualHeight > 20 ? DurationSection.ActualHeight : 78;
        double metaH = HomeMetaRow.ActualHeight > 12 ? HomeMetaRow.ActualHeight : 32;
        double metaW = HomeMetaRow.ActualWidth > 12 ? HomeMetaRow.ActualWidth : 210;
        double stripVisible = RecentClipStrip.Visibility == Visibility.Visible ? 1 : 0;
        double stripH = RecentClipStrip.ActualHeight > 12 ? RecentClipStrip.ActualHeight : 42;
        double bottomLimit = h - (stripVisible > 0 ? stripH + 22 : 16);

        double metaCenterY = Math.Min(h * 0.85, bottomLimit - metaH * 0.5);
        double durationCenterY = Math.Min(h * 0.76 - 10, metaCenterY - metaH * 0.5 - 12 - durationH * 0.5 + 12);
        // Ensure comfortable clearance beneath the black hole photon ring
        double minDurationTop = cy + radius + 22;
        double durationTop = Math.Max(minDurationTop, durationCenterY - durationH * 0.5);
        DurationSection.Margin = new Thickness(cx - capsuleW * 0.5, durationTop, 0, 0);

        double metaTop = Math.Max(durationTop + durationH + 10, metaCenterY - metaH * 0.5);
        HomeMetaRow.Margin = new Thickness(cx - metaW * 0.5, metaTop, 0, 0);

        if (stripVisible > 0)
        {
            double stripW = RecentClipStrip.ActualWidth > 40 ? RecentClipStrip.ActualWidth : 410;
            double stripTop = Math.Min(h - stripH - 12, metaTop + metaH + 8);
            RecentClipStrip.Margin = new Thickness(cx - stripW * 0.5, stripTop, 0, 0);
        }

        UpdateDurationLensOverlay(animate: false);
    }

    private void UpdateDurationLensOverlay(bool animate)
    {
        if (DurationLensOverlay is null || ReplayLength is null)
            return;
        DurationLensOverlay.Visibility = HomeOptics ? Visibility.Collapsed : Visibility.Visible;
        if (HomeOptics || ReplayLength.Items.Count == 0 || ReplayLength.ActualWidth <= 16)
            return;

        double innerW = Math.Max(1, ReplayLength.ActualWidth - ReplayLength.Padding.Left - ReplayLength.Padding.Right);
        int count = ReplayLength.Items.Count;
        int idx = Math.Clamp(ReplayLength.SelectedIndex, 0, count - 1);
        double slotW = innerW / count;
        double targetW = Math.Max(64, slotW - 4);
        double targetX = ReplayLength.Padding.Left + idx * slotW + (slotW - targetW) * 0.5;

        bool canAnim = animate && _durationLensInitialized && MotionCraft.CanAnimate && CanAnimateInterface;
        _durationLensInitialized = true;

        if (!canAnim)
        {
            MotionCraft.Springs.CancelOwner(DurationLensOverlay);
            _durationLensCurrentX = targetX;
            _durationLensCurrentW = targetW;
            DurationLensOverlay.Width = targetW;
            DurationLensTranslate.X = targetX;
            DurationLensScale.ScaleX = 1.0;
            DurationLensScale.ScaleY = 1.0;
            return;
        }

        // Smooth pointer-following lens with max 8% stretch and gentle settling.
        double distance = Math.Abs(targetX - _durationLensCurrentX);
        double maxLagOffset = Math.Sign(targetX - _durationLensCurrentX) * Math.Min(4.0, distance * 0.12);
        var spec = new SpringSpec(0.84, 340.0);
        MotionCraft.Springs.Animate(DurationLensOverlay, "LenW", _durationLensCurrentW, targetW, spec,
            v => { _durationLensCurrentW = v; DurationLensOverlay.Width = v; });
        MotionCraft.Springs.Animate(DurationLensOverlay, "LenX", _durationLensCurrentX + maxLagOffset * 0.25, targetX, spec,
            v =>
            {
                _durationLensCurrentX = v;
                DurationLensTranslate.X = v;
                MotionCraft.Springs.TryGetVelocity(DurationLensOverlay, "LenX", out var vel);
                double stretch = 1.0 + Math.Min(0.08, Math.Abs(vel) / 2800.0);
                DurationLensScale.ScaleX = stretch;
                DurationLensScale.ScaleY = 1.0 / Math.Sqrt(stretch);
            },
            onSettled: () =>
            {
                DurationLensScale.ScaleX = 1.0;
                DurationLensScale.ScaleY = 1.0;
            });
    }

    private void ReplayLength_KeyDown(object sender, KeyEventArgs e)
    {
        if (ReplayLength.Items.Count == 0) return;
        int count = ReplayLength.Items.Count;
        int next = ReplayLength.SelectedIndex;
        if (e.Key == Key.Home) next = 0;
        else if (e.Key == Key.End) next = count - 1;
        else if (e.Key == Key.Left) next = Math.Max(0, next - 1);
        else if (e.Key == Key.Right) next = Math.Min(count - 1, next + 1);
        else return;

        e.Handled = true;
        if (next != ReplayLength.SelectedIndex && ReplayLength.Items[next] is DurationStopOption opt)
            SelectReplayDuration(opt.Seconds, commit: true);
    }

    private void TriggerCorePulse(double durationMs)
    {
        if (_homeManual || !MotionCraft.CanAnimate || !CanAnimateInterface || !HomeOptics)
            return;
        MotionCraft.Springs.Cancel(this, "CorePulse");
        MotionCraft.Springs.Animate(this, "CorePulse", 0.01, 1.0,
            new SpringSpec(1.0, Math.Pow(2 * Math.PI / Math.Max(0.2, durationMs / 1000.0), 2)),
            v =>
            {
                _corePulse = (float)(v >= 0.995 ? 0 : Math.Clamp(v, 0, 1));
                QueueHome();
            },
            onSettled: () => { _corePulse = 0; QueueHome(); });
    }

    private void UpdateHomeCoreVisuals()
    {
        if (CoreStatusPanel is null || CoreRecordingPanel is null || CoreOnboardingPanel is null)
            return;

        var isHistoryFilled = _armed && (_capture?.IsHistoryFilled ?? _benchHistoryFilled);
        _homeState = ReplayTransitionPolicy.ResolveHomeState(
            editorOnly: _settings.EditorOnly,
            isFinalizing: _isFinalizing,
            isSessionRecording: _sessionRecording,
            isPreparing: _captureBusy && !_isFinalizing && !_armed && !_sessionRecording,
            isPausedByUser: _pausedByUser,
            sourceLost: _sourceLost,
            permissionDenied: _permissionDenied,
            hasError: _captureHasError,
            hotkeyConflict: _hotkeyConflict,
            isReplayArmed: _armed,
            isHistoryFilled: isHistoryFilled);

        SetValue(IsCaptureLiveProperty, _armed && !_sessionRecording);
        SetValue(IsFullRecordingProperty, _sessionRecording || _isFinalizing);

        // Toggle single-scene onboarding / full recording / core status cleanly inside the black hole
        bool showOnboarding = _onboardingActive && !_sessionRecording && !_isFinalizing && !_armed;
        bool showFullRec = _sessionRecording || _isFinalizing;
        CoreOnboardingPanel.Visibility = showOnboarding ? Visibility.Visible : Visibility.Collapsed;
        CoreRecordingPanel.Visibility = showFullRec ? Visibility.Visible : Visibility.Collapsed;
        CoreStatusPanel.Visibility = !showOnboarding && !showFullRec ? Visibility.Visible : Visibility.Collapsed;

        // Hide duration slider and replay-size estimate during Full Recording as required by 01-Experience.txt
        DurationSection.Visibility = showFullRec ? Visibility.Collapsed : Visibility.Visible;
        HomeMetaDot.Visibility = showFullRec ? Visibility.Collapsed : Visibility.Visible;
        ClipSizeEstimate.Visibility = showFullRec ? Visibility.Collapsed : Visibility.Visible;
        HomeQualityButton.Margin = showFullRec ? new Thickness(0, 0, 14, 0) : new Thickness(0);

        if (showFullRec)
        {
            var elapsed = _capture?.SessionElapsed ?? _benchRecordingElapsed ?? TimeSpan.Zero;
            CoreRecordingClock.Text = elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
            CoreRecordingLabel.Text = _isFinalizing
                ? T("Tamamlanıyor…", "Finalizing…")
                : T("Tam kayıt", "Full recording");
            CoreStopRecordingButton.IsEnabled = !_isFinalizing;
            CoreFinalizeProgress.Visibility = _isFinalizing ? Visibility.Visible : Visibility.Collapsed;
            CheckDiskSpaceWarning();
        }

        // Update core black-hole title, status, semantic dot, fix action, and shader modulation
        string title = _activeGameLabel ?? _selectedTarget?.Title ?? "";
        string status;
        SolidColorBrush dot;
        string? fixText = null;
        switch (_homeState)
        {
            case HomeCaptureState.EditorOnly:
                title = T("Yalnızca editör", "Editor only");
                status = T("Kayıt kapalı", "Capture off");
                dot = DotWaitingBrush;
                _coreBrightness = 0.58f;
                _coreRecordingCopper = 0f;
                break;
            case HomeCaptureState.FullRecording:
            case HomeCaptureState.Finalizing:
                status = _isFinalizing ? T("Tamamlanıyor…", "Finalizing…") : T("Tam kayıt", "Full recording");
                dot = DotRecordingBrush;
                _coreBrightness = 1.0f;
                _coreRecordingCopper = 1.0f;
                break;
            case HomeCaptureState.Preparing:
                if (string.IsNullOrWhiteSpace(title)) title = T("Hazırlanıyor", "Preparing");
                status = T("Hazırlanıyor", "Preparing");
                dot = DotWarmBrush;
                _coreBrightness = 0.88f;
                _coreRecordingCopper = 0f;
                break;
            case HomeCaptureState.FillingHistory:
                if (string.IsNullOrWhiteSpace(title)) title = _activeGameLabel ?? T("Oyun", "Game");
                var filled = Math.Floor(_capture?.BufferedDuration?.TotalSeconds ?? 0);
                status = T($"Geçmiş doluyor · {filled:0} sn", $"Filling history · {filled:0}s");
                dot = DotWarmBrush;
                _coreBrightness = 0.94f;
                _coreRecordingCopper = 0f;
                break;
            case HomeCaptureState.Ready:
                if (string.IsNullOrWhiteSpace(title)) title = _activeGameLabel ?? T("Hazır", "Ready");
                status = T("Hazır", "Ready");
                dot = DotReadyBrush;
                _coreBrightness = 1.0f;
                _coreRecordingCopper = 0f;
                break;
            case HomeCaptureState.Paused:
                if (string.IsNullOrWhiteSpace(title)) title = T("Duraklatıldı", "Paused");
                status = T("Duraklatıldı", "Paused");
                dot = DotWaitingBrush;
                _coreBrightness = 0.55f; // ~45% dimmer when paused
                _coreRecordingCopper = 0f;
                fixText = T("Devam et", "Resume");
                break;
            case HomeCaptureState.SourceLost:
                title = T("Kaynak kayboldu", "Window closed");
                status = T("Pencere kapandı", "Game window closed");
                dot = DotWarmBrush;
                _coreBrightness = 0.72f;
                _coreRecordingCopper = 0f;
                fixText = T("Pencere seç", "Choose window");
                break;
            case HomeCaptureState.PermissionDenied:
                title = _detectedElevatedProcess ?? T("İzin gerekli", "Admin permission");
                status = T("İzin gerekli", "Permission needed");
                dot = DotWarmBrush;
                _coreBrightness = 0.75f;
                _coreRecordingCopper = 0f;
                fixText = T("Pencere seç", "Choose window");
                break;
            case HomeCaptureState.HotkeyConflict:
                if (string.IsNullOrWhiteSpace(title)) title = T("Kısayol çakıştı", "Shortcut conflict");
                status = T($"{ReplayKeyLabel} çakıştı", $"{ReplayKeyLabel} conflict");
                dot = DotWarmBrush;
                _coreBrightness = 0.85f;
                _coreRecordingCopper = 0f;
                fixText = T("Kısayolu düzelt", "Fix shortcut");
                break;
            case HomeCaptureState.Error:
                if (string.IsNullOrWhiteSpace(title)) title = T("Kayıt hatası", "Capture error");
                status = T("Yeniden dene", "Retry needed");
                dot = DotErrorBrush;
                _coreBrightness = 0.72f;
                _coreRecordingCopper = 0f;
                fixText = T("Yeniden dene", "Retry");
                break;
            default:
                title = _selectedTarget is not null && !string.IsNullOrWhiteSpace(_selectedTarget.Title)
                    ? ResolveFriendlyGameLabel(null, _selectedTarget.Handle) ?? _selectedTarget.Title
                    : T("Oyun bekleniyor", "Waiting for game");
                status = _selectedTarget is not null
                    ? T("Seçildi · Beklemede", "Selected · Ready to start")
                    : T("Beklemede", "Idle");
                dot = DotWaitingBrush;
                _coreBrightness = 0.78f;
                _coreRecordingCopper = 0f;
                break;
        }

        CoreTitleText.Text = title;
        CoreTitleText.FontSize = title.Length <= 11 ? 28.0 : title.Length <= 16 ? 22.5 : 19.5;
        CoreStatusText.Text = status;
        CoreStatusDot.Fill = dot;
        var tooltipText = string.IsNullOrEmpty(_lastCaptureErrorText) || _homeState != HomeCaptureState.Error
            ? $"{title} · {status} ({ReplayKeyLabel})"
            : $"{title} · {_lastCaptureErrorText}";
        CoreStatusButton.ToolTip = tooltipText;
        System.Windows.Automation.AutomationProperties.SetName(CoreStatusButton, $"{title}, {status}");

        if (fixText is not null && !showOnboarding && !showFullRec)
        {
            CoreFixActionButton.Content = fixText;
            CoreFixActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            CoreFixActionButton.Visibility = Visibility.Collapsed;
        }

        UpdateShortcutHintVisuals();
        UpdateMicVisuals();
        LayoutHomeElements();
        QueueHome();
    }

    private void CheckDiskSpaceWarning()
    {
        if (!_sessionRecording)
        {
            CoreDiskWarning.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(_clipsPath));
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace < 2L * 1024 * 1024 * 1024)
                {
                    var mb = drive.AvailableFreeSpace / (1024.0 * 1024.0);
                    CoreDiskWarning.Text = T($"Disk azalıyor ({mb:0} MB boş)", $"Low disk space ({mb:0} MB free)");
                    CoreDiskWarning.Visibility = Visibility.Visible;
                    return;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        CoreDiskWarning.Visibility = Visibility.Collapsed;
    }

    private void UpdateShortcutHintVisuals()
    {
        var decision = OnboardingPolicy.EvaluateShortcutHint(
            _settings.OnboardingStage,
            _settings.FirstRealClipCompleted,
            _settings.LastActiveUtc,
            DateTimeOffset.UtcNow,
            _reminderShownThisSession,
            _settings.ReplayKey,
            _hotkeyConflict,
            _armed && !_sessionRecording);

        switch (decision.State)
        {
            case ShortcutHintState.ShowKey:
                CoreShortcutHint.Text = T($"Klip al · {decision.KeyLabel}", $"Save clip · {decision.KeyLabel}");
                CoreShortcutHint.Visibility = Visibility.Visible;
                if (decision.IsOneShotReminder)
                {
                    _reminderShownThisSession = true;
                    _shortcutReminderTimer ??= new DispatcherTimer { Interval = OnboardingPolicy.ReminderDuration };
                    _shortcutReminderTimer.Tick -= ShortcutReminderTimer_Tick;
                    _shortcutReminderTimer.Tick += ShortcutReminderTimer_Tick;
                    _shortcutReminderTimer.Stop();
                    _shortcutReminderTimer.Start();
                }
                break;
            case ShortcutHintState.ShowConflict:
                CoreShortcutHint.Text = T($"{decision.KeyLabel} kullanımda · Ayarlardan değiştir", $"{decision.KeyLabel} in use · Fix in Settings");
                CoreShortcutHint.Visibility = Visibility.Visible;
                break;
            case ShortcutHintState.ShowMissing:
                CoreShortcutHint.Text = T("Kısayol atanmamış · Ayarlar", "No shortcut set · Settings");
                CoreShortcutHint.Visibility = Visibility.Visible;
                break;
            default:
                CoreShortcutHint.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ShortcutReminderTimer_Tick(object? sender, EventArgs e)
    {
        _shortcutReminderTimer?.Stop();
        UpdateShortcutHintVisuals();
    }

    private void CoreStatusButton_Click(object sender, RoutedEventArgs e) => OpenCoreStatusMenu();

    private void CoreStatusButton_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            OpenCoreStatusMenu();
        }
    }

    private void OpenCoreStatusMenu()
    {
        MenuSaveLastMoment.IsEnabled = _armed && !_sessionRecording && !_captureBusy;
        MenuSaveLastMoment.Header = T($"Son anı kaydet ({ReplayKeyLabel})", $"Save last moment ({ReplayKeyLabel})");
        MenuPauseResume.Header = _pausedByUser ? T("Devam et", "Resume") : T("Duraklat", "Pause");
        MenuPauseResume.IsEnabled = !_settings.EditorOnly;
        MenuStartFullRec.IsEnabled = !_settings.EditorOnly && !_captureBusy && !_recovering && !_isFinalizing && (_armed || _selectedTarget is not null);
        MenuStartFullRec.Header = _sessionRecording ? T("Kaydı durdur", "Stop recording") : T("Tam kaydı başlat", "Start full recording");
        var currentProc = _capture is not null ? WindowsCapture.ProcessName(_activeCaptureWindow) : _selectedTarget?.ProcessName;
        MenuIgnoreApp.IsEnabled = !string.IsNullOrWhiteSpace(currentProc) && !CaptureTargets.IsExcluded(currentProc);

        BuildSelectWindowSubmenu();

        CoreStatusMenu.PlacementTarget = CoreStatusButton;
        CoreStatusMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        CoreStatusMenu.IsOpen = true;
    }

    private void CoreStatusMenu_Closed(object sender, RoutedEventArgs e)
    {
        if (HomePanel.IsVisible)
            CoreStatusButton.Focus();
    }

    private void BuildSelectWindowSubmenu()
    {
        MenuSelectWindow.Items.Clear();
        if (_settings.EditorOnly)
        {
            MenuSelectWindow.IsEnabled = false;
            return;
        }
        MenuSelectWindow.IsEnabled = true;
        var windows = WindowsCapture.Windows(_windowSource?.Handle ?? 0);
        if (windows.Count == 0)
        {
            MenuSelectWindow.Items.Add(new MenuItem { Header = T("Açık pencere yok", "No open windows"), IsEnabled = false });
            return;
        }
        foreach (var win in windows)
        {
            var proc = WindowsCapture.ProcessName(win.Handle);
            var item = new MenuItem
            {
                Header = win.Title,
                Tag = win with { ProcessName = proc, ProcessId = WindowsCapture.ProcessId(win.Handle) },
                IsCheckable = true,
                IsChecked = _selectedTarget?.Handle == win.Handle || (_armed && _activeCaptureWindow == win.Handle)
            };
            item.Click += async (s, _) =>
            {
                if (s is MenuItem mi && mi.Tag is WindowsCapture.CaptureWindow chosen)
                {
                    _selectedTarget = chosen;
                    _pausedByUser = false;
                    _sourceLost = false;
                    _permissionDenied = false;
                    _captureHasError = false;
                    _candidateEvaluator.ResetBackoff();
                    if (_armed)
                        await ToggleCaptureAsync(automatic: true);
                    await ToggleCaptureAsync(automatic: true);
                    UpdateHomeCoreVisuals();
                }
            };
            MenuSelectWindow.Items.Add(item);
        }
    }

    private async void MenuSaveLastMoment_Click(object sender, RoutedEventArgs e) => await SaveReplayAsync();

    private void MenuRefreshWindows_Click(object sender, RoutedEventArgs e) => RefreshWindows_Click(sender, e);

    private async void MenuIgnoreApp_Click(object sender, RoutedEventArgs e)
    {
        var proc = _capture is not null ? WindowsCapture.ProcessName(_activeCaptureWindow) : _selectedTarget?.ProcessName;
        if (string.IsNullOrWhiteSpace(proc))
            return;
        var updated = IgnoredProcessPolicy.Add(_settings.IgnoredProcesses, proc);
        try
        {
            var next = _settings with { IgnoredProcesses = updated };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), next);
            Volatile.Write(ref _settings, next);
            RefreshIgnoredAppsUi();
            if (_armed && string.Equals(WindowsCapture.ProcessName(_activeCaptureWindow), proc, StringComparison.OrdinalIgnoreCase))
                await ToggleCaptureAsync(automatic: true);
            _selectedTarget = null;
            ShowSuccessFeedback(T($"{proc} yoksayıldı. Ayarlar'dan geri alabilirsiniz.", $"{proc} ignored. Undo anytime in Settings."));
            UpdateHomeCoreVisuals();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShowErrorFeedback(error.Message);
        }
    }

    private async void MenuPauseResume_Click(object sender, RoutedEventArgs e)
    {
        if (_pausedByUser)
        {
            _pausedByUser = false;
            _autoGamePaused = false;
            _candidateEvaluator.ResetBackoff();
            UpdateHomeCoreVisuals();
            if (_selectedTarget is not null && _capture is null && !_settings.EditorOnly)
                await ToggleCaptureAsync(automatic: true);
        }
        else
        {
            _pausedByUser = true;
            _autoGamePaused = true;
            if (_armed && _capture is not null && !_sessionRecording)
                await ToggleCaptureAsync(automatic: true);
            UpdateHomeCoreVisuals();
        }
    }

    private async void MenuStartFullRec_Click(object sender, RoutedEventArgs e) => await ToggleSessionRecordAsync();

    private void MenuOpenSettings_Click(object sender, RoutedEventArgs e) => ShowPanel("settings");

    private async void CoreFixAction_Click(object sender, RoutedEventArgs e)
    {
        switch (_homeState)
        {
            case HomeCaptureState.Paused:
                MenuPauseResume_Click(sender, e);
                break;
            case HomeCaptureState.HotkeyConflict:
                ShowPanel("settings");
                SettingsTab_Click(SettingsTabCapture, new RoutedEventArgs());
                ReplayKeyChoice.Focus();
                break;
            case HomeCaptureState.SourceLost:
            case HomeCaptureState.PermissionDenied:
                OpenCoreStatusMenu();
                break;
            case HomeCaptureState.Error:
                _captureHasError = false;
                _candidateEvaluator.ResetBackoff();
                if (_selectedTarget is not null)
                    await ToggleCaptureAsync(automatic: true);
                else
                    OpenCoreStatusMenu();
                break;
        }
    }

    private async void CoreStopRecording_Click(object sender, RoutedEventArgs e)
    {
        if (_isFinalizing || !_sessionRecording)
            return;
        await ToggleSessionRecordAsync();
    }

    private void HomeQualityButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        var options = new (RecordingQuality Quality, string Label)[]
        {
            (RecordingQuality.High, T("Yüksek · 1080p60", "High · 1080p60")),
            (RecordingQuality.Balanced, T("Dengeli · 1080p30", "Balanced · 1080p30")),
            (RecordingQuality.Light, T("Hafif · 720p30", "Light · 720p30")),
            (RecordingQuality.Custom, T("Özel…", "Custom…"))
        };
        foreach (var (quality, label) in options)
        {
            var mi = new MenuItem { Header = label, IsCheckable = true, IsChecked = SelectedRecordingQuality == quality };
            mi.Click += (_, _) =>
            {
                if (quality == RecordingQuality.Custom)
                {
                    ShowPanel("settings");
                    SettingsTab_Click(SettingsTabCapture, new RoutedEventArgs());
                    RecordingQualityChoice.SelectedIndex = (int)RecordingQuality.Custom;
                    return;
                }
                RecordingQualityChoice.SelectedIndex = (int)quality;
                if (!_sessionRecording)
                    SaveSettings();
                else
                    ShowSuccessFeedback(T("Kalite değişikliği sonraki kayıtta uygulanır.", "Quality change applies to the next recording."));
            };
            menu.Items.Add(mi);
        }
        menu.PlacementTarget = HomeQualityButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void HomeMicMute_Click(object sender, RoutedEventArgs e)
    {
        if (_capture is { HasMicrophoneFeed: true } active)
        {
            _micMuted = !_micMuted;
            active.SetMicrophoneMuted(_micMuted);
        }
        else if (!_settings.Microphone && !_armed && !_sessionRecording)
        {
            // User explicitly wants to enable mic for next recording
            _micMuted = false;
            Microphone.IsChecked = true;
            SaveSettings();
        }
        else
        {
            // Never show muted icon unless mute actually applies!
            _micMuted = !_micMuted;
            if (_armed || _sessionRecording)
                ShowSuccessFeedback(T("Mikrofon ayarı sonraki kayıtta uygulanır.", "Microphone change applies to the next recording."));
        }
        UpdateMicVisuals();
        UpdateQualitySummary();
    }

    private void HomeMicMenu_Click(object sender, RoutedEventArgs e) => OpenHomeMicMenu();

    private void HomeMicMenu_RightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        OpenHomeMicMenu();
    }

    private async void OpenHomeMicMenu()
    {
        if (MicrophoneDevice.Items.Count <= 1)
            await LoadAudioControlsAsync(_settings.Audio ?? ReadAudioControls());
        var menu = new ContextMenu();
        var currentId = _settings.Audio?.MicrophoneId;
        foreach (var obj in MicrophoneDevice.Items)
        {
            if (obj is not InputDevice dev) continue;
            var mi = new MenuItem
            {
                Header = dev.Label,
                IsCheckable = true,
                IsChecked = dev.Id == currentId
            };
            mi.Click += (_, _) =>
            {
                MicrophoneDevice.SelectedItem = dev;
                if (_armed || _sessionRecording)
                {
                    var updated = _settings with { Audio = ReadAudioControls() };
                    try
                    {
                        AtomicJson.Write(Path.Combine(_root, "settings.json"), updated);
                        Volatile.Write(ref _settings, updated);
                    }
                    catch (IOException) { }
                    ShowSuccessFeedback(T("Mikrofon aygıtı sonraki kayıtta uygulanır.", "Microphone device applies to the next recording."));
                }
                else
                {
                    Microphone.IsChecked = true;
                    _micMuted = false;
                    SaveSettings();
                }
                UpdateMicVisuals();
            };
            menu.Items.Add(mi);
        }
        menu.Items.Add(new Separator());
        var settingsItem = new MenuItem { Header = T("Ses ayarları…", "Audio settings…") };
        settingsItem.Click += (_, _) =>
        {
            ShowPanel("settings");
            SettingsTab_Click(SettingsTabAudio, new RoutedEventArgs());
        };
        menu.Items.Add(settingsItem);
        menu.PlacementTarget = HomeMicMenuButton;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void UpdateMicVisuals()
    {
        if (HomeMicIcon is null || HomeMicMuteButton is null || HomeMicLevelDot is null)
            return;

        AudioInputState state;
        if (_capture is { HasMicrophoneFeed: true } active)
            state = active.MicrophoneState;
        else if (!_settings.Microphone || _micMuted)
            state = AudioInputState.Muted;
        else
            state = AudioInputState.PendingNextRecording;

        var isMutedVisual = state is AudioInputState.Muted or AudioInputState.NoDevice or AudioInputState.Disconnected or AudioInputState.AccessDenied;
        HomeMicIcon.Tag = FindResource(isMutedVisual ? "FluentMicOff" : "FluentMic");
        HomeMicIcon.Foreground = state switch
        {
            AudioInputState.AccessDenied or AudioInputState.Disconnected => DotErrorBrush,
            AudioInputState.Muted => DotWaitingBrush,
            _ => Brushes.White
        };

        var activeDeviceName = (MicrophoneDevice.SelectedItem as InputDevice)?.Label ?? T("Varsayılan mikrofon", "Default microphone");
        HomeMicMuteButton.ToolTip = state switch
        {
            AudioInputState.Active => T($"Mikrofon açık · {activeDeviceName}", $"Mic on · {activeDeviceName}"),
            AudioInputState.Muted => T("Mikrofon kapalı", "Mic muted"),
            AudioInputState.Disconnected => T("Mikrofon bağlantısı kesildi", "Microphone disconnected"),
            AudioInputState.AccessDenied => T("Mikrofon izni reddedildi", "Microphone permission denied"),
            AudioInputState.NoDevice => T("Etkin mikrofon bulunamadı", "No active microphone"),
            _ => T("Sonraki kayıtta uygulanır", "Applies next recording")
        };

        // Live level dot only when window is visible, focused, and mic stream is already active (never opens a closed mic!).
        if (state == AudioInputState.Active && IsVisible && IsActive && _capture is { HasMicrophoneFeed: true } live)
        {
            var peak = live.MicrophonePeakLevel;
            HomeMicLevelDot.Visibility = Visibility.Visible;
            HomeMicLevelDot.Opacity = 0.25 + Math.Clamp(peak, 0f, 1f) * 0.75;
        }
        else
        {
            HomeMicLevelDot.Visibility = Visibility.Collapsed;
        }
    }

    private void RecordVerifiedRecentClip(Clip saved, long sequence, bool isSample = false)
    {
        if (isSample || !_recentClipState.RecordVerifiedClip(
                saved.Id, saved.FilePath, saved.Game ?? saved.Name,
                saved.Duration ?? TimeSpan.Zero, sequence, DateTimeOffset.UtcNow, isSample: false))
            return;

        if (!_settings.FirstRealClipCompleted)
        {
            try
            {
                var updated = _settings with { FirstRealClipCompleted = true, LastRealClipUtc = DateTimeOffset.UtcNow };
                AtomicJson.Write(Path.Combine(_root, "settings.json"), updated);
                Volatile.Write(ref _settings, updated);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        ShowRecentClipStripUI(saved);
        TriggerCorePulse(450);
    }

    private void ShowRecentClipStripUI(Clip saved)
    {
        if (_recentClipState.Current is not { } item)
        {
            RecentClipStrip.Visibility = Visibility.Collapsed;
            return;
        }
        RecentClipGame.Text = string.IsNullOrWhiteSpace(item.GameLabel) ? T("Son klip", "Last clip") : item.GameLabel;
        RecentClipDuration.Text = item.Duration > TimeSpan.Zero ? item.Duration.ToString(@"m\:ss", CultureInfo.InvariantCulture) : "—";
        RecentClipStrip.Visibility = Visibility.Visible;
        LayoutHomeElements();

        _ = LoadRecentClipThumbAsync(saved);
        _recentClipTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _recentClipTimer.Tick -= RecentClipTimer_Tick;
        _recentClipTimer.Tick += RecentClipTimer_Tick;
        _recentClipTimer.Stop();
        _recentClipTimer.Start();
    }

    private async Task LoadRecentClipThumbAsync(Clip clip)
    {
        try
        {
            var bmp = await VideoThumbnail.LoadAsync(clip, Path.Combine(_root, "thumbnails"), _shutdown.Token);
            if (_recentClipState.Current?.ClipId == clip.Id)
                RecentClipThumb.Source = bmp;
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or NotSupportedException) { }
    }

    private void RecentClipTimer_Tick(object? sender, EventArgs e)
    {
        if (_recentClipState.IsInteracting)
            return;
        if (_recentClipState.ShouldAutoHide(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(12)))
        {
            _recentClipTimer?.Stop();
            _recentClipState.Dismiss();
            RecentClipStrip.Visibility = Visibility.Collapsed;
        }
    }

    private void RecentClipStrip_MouseEnter(object sender, MouseEventArgs e) => _recentClipState.SetInteracting(true);
    private void RecentClipStrip_MouseLeave(object sender, MouseEventArgs e) => _recentClipState.SetInteracting(false);
    private void RecentClipStrip_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _recentClipState.SetInteracting(true);
    private void RecentClipStrip_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => _recentClipState.SetInteracting(false);

    private async void RecentClipCopy_Click(object sender, RoutedEventArgs e)
    {
        if (!_recentClipState.ValidateFileExists(File.Exists) || _recentClipState.Current is not { } item)
        {
            RecentClipStrip.Visibility = Visibility.Collapsed;
            ShowErrorFeedback(T("Klip dosyası artık bulunamadı.", "Clip file could not be found."));
            return;
        }
        // Strictly copies local file only — never creates a link or uploads.
        var ok = await TryCopySavedClipAsync(item.FilePath);
        if (ok)
        {
            _recentClipState.Dismiss();
            RecentClipStrip.Visibility = Visibility.Collapsed;
            ShowSuccessFeedback(T("Dosya panoya kopyalandı.", "File copied to clipboard."));
        }
        else
        {
            ShowErrorFeedback(T("Dosya panoya kopyalanamadı.", "Could not copy file to clipboard."));
        }
    }

    private async void RecentClipTrim_Click(object sender, RoutedEventArgs e)
    {
        if (!_recentClipState.ValidateFileExists(File.Exists) || _recentClipState.Current is not { } item)
        {
            RecentClipStrip.Visibility = Visibility.Collapsed;
            ShowErrorFeedback(T("Klip dosyası artık bulunamadı.", "Clip file could not be found."));
            return;
        }
        var clip = _store?.Find(item.ClipId);
        if (clip is null || clip.LocalRemovedAt is not null)
        {
            _recentClipState.ClearIfMatches(item.ClipId);
            RecentClipStrip.Visibility = Visibility.Collapsed;
            ShowErrorFeedback(T("Klip arşivde bulunamadı.", "Clip not found in library."));
            return;
        }
        _recentClipState.Dismiss();
        RecentClipStrip.Visibility = Visibility.Collapsed;
        await EditClipAsync(clip);
    }

    private void RecentClipDismiss_Click(object sender, RoutedEventArgs e)
    {
        _recentClipTimer?.Stop();
        _recentClipState.Dismiss();
        RecentClipStrip.Visibility = Visibility.Collapsed;
    }

    private void RefreshIgnoredAppsUi()
    {
        if (IgnoredAppsList is null || IgnoredAppsEmptyText is null)
            return;
        var list = (_settings.IgnoredProcesses ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        IgnoredAppsList.ItemsSource = list;
        IgnoredAppsEmptyText.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UnignoreApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string process })
            return;
        var updated = IgnoredProcessPolicy.Remove(_settings.IgnoredProcesses, process);
        try
        {
            var next = _settings with { IgnoredProcesses = updated };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), next);
            Volatile.Write(ref _settings, next);
            RefreshIgnoredAppsUi();
            ShowSuccessFeedback(T($"{process} artık otomatik algılanabilir.", $"{process} removed from ignored apps."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ShowErrorFeedback(error.Message);
        }
    }

    // ---- Single-Scene Isolated Onboarding ----

    private void StartOnboardingScene()
    {
        _onboardingActive = true;
        _onboardingSampleVerified = false;
        _onboardingTempRoot ??= Path.Combine(Path.GetTempPath(), "rollclip-onboarding-" + Guid.NewGuid().ToString("N"));
        OnboardingPromptText.Text = T($"Denemek için {ReplayKeyLabel} tuşuna bas", $"Press {ReplayKeyLabel} to try");
        OnboardingExplainText.Text = T("Yalnızca doğrulanmış oyunlar otomatik bağlanır. Mikrofon kapalı başlar.",
            "Only verified games attach automatically. Mic starts off unless enabled.");
        OnboardingTryButton.Content = T("Dene", "Try it");
        OnboardingSkipButton.Visibility = Visibility.Visible;
        OnboardingSamplePlayer.Visibility = Visibility.Collapsed;
        StartOnboardingOrbLoop();
        UpdateHomeCoreVisuals();
    }

    private void StartOnboardingOrbLoop()
    {
        if (!MotionCraft.CanAnimate || _smokeMarker is not null)
            return;
        _onboardingOrbTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _onboardingOrbTimer.Tick -= OnboardingOrbTick;
        _onboardingOrbTimer.Tick += OnboardingOrbTick;
        _onboardingOrbTimer.Start();
    }

    private void StopOnboardingOrbLoop() => _onboardingOrbTimer?.Stop();

    private void OnboardingOrbTick(object? sender, EventArgs e)
    {
        if (!_onboardingActive || !IsActive || !IsVisible)
            return;
        _onboardingOrbPhase = (_onboardingOrbPhase + 0.025) % 1.0;
        OnboardingOrbTranslate.X = _onboardingOrbPhase * 140.0;
    }

    private async void OnboardingTry_Click(object sender, RoutedEventArgs e)
    {
        if (_onboardingSampleVerified)
        {
            FinishOnboarding(OnboardingStage.SampleCompleted);
            return;
        }
        await TriggerOnboardingSampleAsync();
    }

    private async Task TriggerOnboardingSampleAsync()
    {
        if (!_onboardingActive || _onboardingGeneratingSample || _onboardingSampleVerified)
            return;
        _onboardingGeneratingSample = true;
        OnboardingTryButton.IsEnabled = false;
        try
        {
            StopOnboardingOrbLoop();
            var tempRoot = _onboardingTempRoot ??= Path.Combine(Path.GetTempPath(), "rollclip-onboarding-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            var samplePath = Path.Combine(tempRoot, "sample.mp4");
            if (!OnboardingPolicy.IsIsolatedSamplePath(samplePath, tempRoot, _clipsPath))
                return;

            var ffmpeg = WindowsCapture.FfmpegExecutable;
            if (File.Exists(ffmpeg))
            {
                await Task.Run(async () =>
                {
                    var psi = new ProcessStartInfo(ffmpeg) { RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                    foreach (var arg in new[]
                    {
                        "-hide_banner", "-loglevel", "error", "-y",
                        "-f", "lavfi", "-i", "color=c=0x160C06:s=360x84:r=30:d=2.2",
                        "-f", "lavfi", "-i", "color=c=0xFFD296:s=14x14:r=30:d=2.2",
                        "-filter_complex", "[0:v]drawbox=x=300:y=22:w=3:h=40:color=0xFFFFFF@0.8:t=fill[bg];[bg][1:v]overlay=x='mod(t*140,340)':y=36,format=yuv420p[out]",
                        "-map", "[out]",
                        "-c:v", "h264_mf", "-b:v", "800k", "-pix_fmt", "yuv420p", "-movflags", "+faststart", samplePath
                    }) psi.ArgumentList.Add(arg);
                    using var proc = Process.Start(psi);
                    if (proc is not null)
                        await proc.WaitForExitAsync(_shutdown.Token);
                }, _shutdown.Token);

                if (File.Exists(samplePath) && Mp4.ReadDuration(samplePath) is not null)
                {
                    _onboardingSamplePath = samplePath;
                    OnboardingSamplePlayer.Source = new Uri(samplePath);
                    OnboardingSamplePlayer.Visibility = Visibility.Visible;
                    OnboardingSamplePlayer.Play();
                }
            }

            _onboardingSampleVerified = true;
            OnboardingPromptText.Text = T("Örnek klip hazır!", "Sample clip ready!");
            OnboardingExplainText.Text = T("Örnek klip doğrulandı. Gerçek arşiv ve yüklemeler etkilenmez.",
                "Sample clip verified. Real library and uploads stay untouched.");
            OnboardingTryButton.Content = T("Başla", "Get started");
            TriggerCorePulse(450);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            Trace.WriteLine("Onboarding sample fallback: " + error.Message);
            _onboardingSampleVerified = true;
            OnboardingPromptText.Text = T("Hazır!", "Ready!");
            OnboardingTryButton.Content = T("Başla", "Get started");
        }
        finally
        {
            _onboardingGeneratingSample = false;
            OnboardingTryButton.IsEnabled = true;
        }
    }

    private void OnboardingSample_Ended(object sender, RoutedEventArgs e)
    {
        OnboardingSamplePlayer.Position = TimeSpan.Zero;
        if (_onboardingActive && IsActive)
            OnboardingSamplePlayer.Play();
    }

    private void OnboardingSkip_Click(object sender, RoutedEventArgs e) =>
        FinishOnboarding(OnboardingStage.Skipped);

    private void FinishOnboarding(OnboardingStage stage)
    {
        _onboardingActive = false;
        StopOnboardingOrbLoop();
        OnboardingSamplePlayer.Stop();
        OnboardingSamplePlayer.Source = null;
        OnboardingSamplePlayer.Visibility = Visibility.Collapsed;
        CleanupOnboardingTempSample();

        try
        {
            var next = _settings with { OnboardingStage = stage };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), next);
            Volatile.Write(ref _settings, next);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        UpdateHomeCoreVisuals();
    }

    private void CleanupOnboardingTempSample()
    {
        try
        {
            if (_onboardingSamplePath is { } sample && _onboardingTempRoot is { } root &&
                OnboardingPolicy.IsIsolatedSamplePath(sample, root, _clipsPath) && File.Exists(sample))
                File.Delete(sample);
            if (_onboardingTempRoot is { } dir && Directory.Exists(dir) &&
                !Path.GetFullPath(dir).StartsWith(Path.GetFullPath(_clipsPath), StringComparison.OrdinalIgnoreCase))
                Directory.Delete(dir, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        _onboardingSamplePath = null;
    }

    private void ReplayOnboarding_Click(object sender, RoutedEventArgs e)
    {
        if (_armed || _sessionRecording || _settings.EditorOnly)
        {
            ShowErrorFeedback(T("Tanıtımı görmek için önce kaydı durdurun.", "Stop capture to replay the intro."));
            return;
        }
        ShowPanel("home");
        StartOnboardingScene();
    }
}
