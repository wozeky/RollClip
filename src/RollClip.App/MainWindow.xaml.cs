using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using RollClip.Core;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace RollClip.App;

public partial class MainWindow : Window
{
    private const string ProductName = "RollClip";
    private const string LegacyProductName = "ClipBridge";
    private const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private readonly string _root = ResolveDataFolder(Environment.SpecialFolder.LocalApplicationData);
    private readonly string _clipsPath = ResolveDataFolder(Environment.SpecialFolder.MyVideos);
    private readonly string? _smokeMarker;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromHours(6),
        MaxResponseContentBufferSize = 128 * 1024
    };
    private const int ReplayHotkey = 1;
    private const int WmHotkey = 0x0312;
    private WindowsCapture? _capture;
    private nint _activeCaptureWindow;
    private uint _activeCapturePid;
    private CaptureProfile? _activeProfile;
    private long _lastFreshFrame;
    private readonly ReplayDiagnostics _diagnostics = new();
    private HwndSource? _windowSource;
    private bool _hotkeyRegistered;
    private int _activeReplayKey = 8;
    private string ReplayKeyLabel => $"F{_activeReplayKey}";
    private bool _armed;
    private readonly System.Windows.Threading.DispatcherTimer _bufferTimer = new()
    {
        Interval = TimeSpan.FromSeconds(1)
    };
    private bool _captureBusy;
    private ClipStore? _store;
    private readonly SemaphoreSlim _archiveGate = new(1, 1);
    private bool _archiveBulkRunning;
    private UploadQueue? _queue;
    private Task _queueTask = Task.CompletedTask;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private ClipSettings _settings = new();
    private bool _exit;
    private bool _busy;
    private bool _recovering;
    private readonly DateTime _sessionStartedUtc = DateTime.UtcNow;
    private Guid? _progressId;
    private long _uploadStarted;
    private bool _refreshingLibrary;
    private bool _initializingLanguage;
    private bool _initializingAppearance;

    private static string ResolveDataFolder(Environment.SpecialFolder folder)
    {
        var parent = Environment.GetFolderPath(folder);
        var current = Path.Combine(parent, ProductName);
        var legacy = Path.Combine(parent, LegacyProductName);
        return Directory.Exists(current) || !Directory.Exists(legacy) ? current : legacy;
    }

    public MainWindow()
    {
        InitializeComponent();
        InitializeHomeGlass();
        if (_captureSmoke || (_homeBench && Environment.GetEnvironmentVariable("ROLLCLIP_OPAQUE")=="1"))
        {
            AllowsTransparency = false;
            Background = new SolidColorBrush(Color.FromRgb(5, 5, 7));
        }
        Activated += (_, _) =>
        {
            UpdateInterfaceMotion();
            if (_onboardingActive && !_onboardingSampleVerified)
                StartOnboardingOrbLoop();
            if (_onboardingActive && _onboardingSampleVerified)
                OnboardingSamplePlayer.Play();
        };
        Deactivated += (_, _) =>
        {
            StopOnboardingOrbLoop();
            if (_onboardingActive && _onboardingSampleVerified)
                OnboardingSamplePlayer.Pause();
            StopInterfaceMotion();
            SyncDesktopGlass();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (!_onboardingActive || !IsActive || _onboardingSampleVerified)
                return;
            var keyNum = _settings.ReplayKey is >= 6 and <= 12 ? _settings.ReplayKey : 8;
            var expected = (System.Windows.Input.Key)((int)System.Windows.Input.Key.F1 + keyNum - 1);
            if (e.Key == expected || (e.Key == System.Windows.Input.Key.System && e.SystemKey == expected))
            {
                e.Handled = true;
                _ = TriggerOnboardingSampleAsync();
            }
        };
        IsVisibleChanged += (_, _) => UpdateInterfaceMotion();
        StateChanged += (_, _) =>
        {
            UpdateWindowCornerClip();
            UpdateInterfaceMotion();
        };
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        if (Environment.GetCommandLineArgs() is [_, "--smoke-test" or "--capture-smoke" or "--material-smoke" or "--motion-demo" or "--glass-bench", var marker])
        {
            _smokeMarker = marker;
            _root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(marker))!, "rollclip-smoke-" + Guid.NewGuid().ToString("N"));
            _clipsPath = Path.Combine(_root, "videos");
            ContentRendered += _captureSmoke ? OnSmokeCaptureRendered
                : _materialSmoke ? OnMaterialSmokeRendered
                : _motionDemo ? OnMotionDemoRendered
                : _glassBench ? OnGlassBenchRendered
                : OnSmokeRendered;
        }
        _bufferTimer.Tick += (_, _) => { TickKills(); RefreshCaptureStatus(); };
        SourceInitialized += (_, _) =>
        {
            ApplyWindowCorners();
            InitializeDesktopGlass();
        };
        Loaded += OnLoaded;
    }

    private readonly bool _captureSmoke = Environment.GetCommandLineArgs().Contains("--capture-smoke");
    private readonly bool _motionDemo = Environment.GetCommandLineArgs().Contains("--motion-demo");
    private readonly bool _glassBench = Environment.GetCommandLineArgs().Contains("--glass-bench");
    private string _materialView = "home";
    private TimeSpan _materialPosition;
    private bool _movieReady;
    private bool _movieFailed;
    private bool _moviePlaying;
    private bool CanAnimateInterface => (_smokeMarker is null || _materialSmoke || _motionDemo || _glassBench) && !_captureBusy && !_armed
        && (_materialSmoke || _motionDemo || _glassBench || (IsVisible && IsActive && WindowState != WindowState.Minimized
        && SystemParameters.ClientAreaAnimation && RenderCapability.Tier != 0));

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs args) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (!MotionCraft.CanAnimate)
                MotionCraft.Springs.CancelAll(snapToTarget: true);
            UpdateInterfaceMotion();
        });

    private void UpdateInterfaceMotion()
    {
        SyncDesktopGlass();

        if (_armed || (!_materialSmoke && !_settings.Motion))
        {
            StopInterfaceMotion();
            if (ChromeMovie.Source is not null)
            {
                CloseChromeMovie();
                _materialPosition = TimeSpan.Zero;
            }
            return;
        }
        if (!CanAnimateInterface)
        {
            StopInterfaceMotion();
            return;
        }

        if (_materialSmoke)
        {
            if (_movieFailed || !_movieReady || _moviePlaying)
                return;

            ChromeMovie.Play();
            _moviePlaying = true;
        }

        if (!_homeActive && !HomeGlow.HasAnimatedProperties)
        {
            var pulse = new DoubleAnimation(.55, .85, TimeSpan.FromSeconds(2.4))
                { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(pulse, 30);
            HomeGlow.BeginAnimation(OpacityProperty, pulse);
        }
    }

    private void CloseChromeMovie()
    {
        ChromeMovie.Close();
        ChromeMovie.Source = null;
        ChromeMovie.Visibility = Visibility.Collapsed;
        _movieReady = false;
    }

    private void StopInterfaceMotion()
    {
        if (_moviePlaying) { ChromeMovie.Pause(); _moviePlaying = false; }
        HomeGlow.BeginAnimation(OpacityProperty, null);
        ClearPanelAnimations();
        if (BackdropStage.RenderTransform == _glassZoom) TrackGlassTransition(0);
    }

    private void Chrome_Opened(object sender, RoutedEventArgs args)
    {
        if (!_materialSmoke)
        {
            CloseChromeMovie();
            return;
        }
        _movieReady = true;
        if (_materialPosition > TimeSpan.Zero)
        {
            ChromeMovie.Position = _materialPosition;
            _materialPosition = TimeSpan.Zero;
        }
        UpdateInterfaceMotion();
    }

    private void Chrome_Ended(object sender, RoutedEventArgs args)
    {
        if (!_materialSmoke || _movieFailed || !CanAnimateInterface || _armed)
        {
            _moviePlaying = false;
            return;
        }
        ChromeMovie.Position = TimeSpan.Zero;
        ChromeMovie.Play();
        _moviePlaying = true;
    }

    private void Chrome_Failed(object sender, ExceptionRoutedEventArgs args)
    {
        _movieFailed = true;
        _moviePlaying = false;
        CloseChromeMovie();
    }

    private void ClearPanelAnimations()
    {
        foreach (var panel in new[] { HomePanel, SettingsPanel, LibraryPanel })
        {
            MotionCraft.Springs.Cancel(panel, "PanelFade");
            MotionCraft.Springs.Cancel(panel, "PanelSlide");
            panel.Opacity = 1;
            ((TranslateTransform)panel.RenderTransform).Y = 0;
        }
    }

    private static void CloseOpenToolTips()
    {
        foreach (PresentationSource source in PresentationSource.CurrentSources)
        {
            if (source.RootVisual is not DependencyObject root)
                continue;

            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (current is System.Windows.Controls.ToolTip { IsOpen: true } tip)
                    tip.IsOpen = false;
                if (current is System.Windows.Controls.Primitives.Popup { Child: System.Windows.Controls.ToolTip { IsOpen: true } popupTip })
                    popupTip.IsOpen = false;

                var count = VisualTreeHelper.GetChildrenCount(current);
                for (var i = 0; i < count; i++)
                    stack.Push(VisualTreeHelper.GetChild(current, i));
            }
        }
    }

    private void ShowPanel(string panel)
    {
        var target = panel switch
        {
            "settings" => SettingsPanel,
            "library" => LibraryPanel,
            _ => HomePanel
        };
        if (target.Visibility == Visibility.Visible)
            return;

        if (target != LibraryPanel) StopQuickPreview();
        CloseOpenToolTips();
        SetMaterialView(target == HomePanel ? "home" : "overlay");
        ClearPanelAnimations();
        HomePanel.Visibility = target == HomePanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = target == SettingsPanel ? Visibility.Visible : Visibility.Collapsed;
        LibraryPanel.Visibility = target == LibraryPanel ? Visibility.Visible : Visibility.Collapsed;
        TitleBarLogo.Visibility = Visibility.Visible;
        if (_homeActive || _settings.GlassStyle==GlassStyleProfile.AppleLiquidGlass) SyncDesktopGlass();
        HomeNav.Style = (Style)FindResource(target == HomePanel ? "ActiveNavButton" : "NavButton");
        LibraryNav.Style = (Style)FindResource(target == LibraryPanel ? "ActiveNavButton" : "NavButton");
        SettingsNav.Style = (Style)FindResource(target == SettingsPanel ? "ActiveNavButton" : "NavButton");
        SyncActiveNavThumb(animate: true);
        _appleNavController?.NotifyTabSelected(target == SettingsPanel ? 2 : target == LibraryPanel ? 1 : 0, animate: CanAnimateInterface && _settings.SmoothTransitions);
        if (target == HomePanel)
            CenterReplayLength();
        if (target == SettingsPanel)
        {
            EnsureAudioControlsSeeded();
            if (!_homeManual && MicrophoneDevice.Items.Count <= 1)
                _ = LoadAudioControlsAsync(_settings.Audio);
            UpdateSettingsScrollFadeMask();
            Dispatcher.InvokeAsync(UpdateSettingsScrollFadeMask, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        if (!CanAnimateInterface || !_settings.SmoothTransitions)
            return;

        var slide = (TranslateTransform)target.RenderTransform;
        target.Opacity = 0.55;
        slide.Y = 8;
        MotionCraft.Springs.AnimateOpacity(target, "PanelFade", target.Opacity, 1.0, GlassMotion.SettleOpacity,
            value => target.Opacity = value);
        MotionCraft.Springs.Animate(target, "PanelSlide", slide.Y, 0.0, GlassMotion.Unfold,
            value =>
            {
                slide.Y = value;
                QueueHome();
                TrackGlassTransition(Math.Abs(value) / 8);
            });

        // #13 Text reveal for active view heading
        var heading = target == SettingsPanel ? SettingsHeading : target == LibraryPanel ? LibraryHeading : CoreTitleText;
        MotionCraft.AnimateTextReveal(heading);
    }

    private void SettingsScroll_ScrollChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs args)
        => UpdateSettingsScrollFadeMask();

    private void UpdateSettingsScrollFadeMask()
    {
        if (SettingsFadeTop is null || SettingsFadeBottom is null || SettingsScroll is null)
            return;
        var scrollable = SettingsScroll.ScrollableHeight;
        var topFade = scrollable > 1 ? Math.Clamp(SettingsScroll.VerticalOffset / 28.0, 0.0, 1.0) : 0.0;
        var bottomFade = scrollable > 1 ? Math.Clamp((scrollable - SettingsScroll.VerticalOffset) / 28.0, 0.0, 1.0) : 0.0;
        SettingsFadeTop.Color = System.Windows.Media.Color.FromArgb((byte)Math.Round(255.0 * (1.0 - topFade)), 0, 0, 0);
        SettingsFadeBottom.Color = System.Windows.Media.Color.FromArgb((byte)Math.Round(255.0 * (1.0 - bottomFade)), 0, 0, 0);
    }

    private readonly ScaleTransform _glassZoom = new();

    private void TrackGlassTransition(double amount)
    {
        if (!AppleLiquidGlassSession.TryGet(BackdropStage, out var session) || session is null ||
            session.RenderMode != AppleGlassRenderMode.Interactive || MotionCraft.CaptureActive ||
            ChromeGlass.ActiveStyleProfile != GlassStyleProfile.AppleLiquidGlass) return;
        // Move the actual backdrop and sample its inverse transform in the
        // same tick. No per-frame CPU rasterization of the window.
        _glassZoom.CenterX = BackdropStage.ActualWidth * 0.5;
        _glassZoom.CenterY = BackdropStage.ActualHeight * 0.5;
        _glassZoom.ScaleX = _glassZoom.ScaleY = 1 + 0.045 * Math.Clamp(amount, 0, 1);
        BackdropStage.RenderTransform = amount > 0 ? _glassZoom : Transform.Identity;
        if (session.BackdropMoving != (amount > 0))
            session.SetBackdropMotion(amount > 0);
        else
            ChromeGlass.TrackStage(session);
    }

    private string MaterialPath => Path.Combine(AppContext.BaseDirectory, "Assets",
        _materialView == "home" ? "ChromeLoop.mp4" : "ChromeLoopOverlay.mp4");

    private void SetMaterialView(string view)
    {
        if (_materialView == view) return;
        _materialView = view;
        if (!_materialSmoke)
            return;
        var poster = view == "home" ? "ChromePoster.png" : "ChromePosterOverlay.png";
        ChromePoster.Source = new BitmapImage(new Uri($"pack://application:,,,/Assets/{poster}"));
    }

    private void ReplayLength_MouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs args)
    {
        if (ReplayLength.Items.Count == 0 || args.Delta == 0)
            return;

        var nextIdx = Math.Clamp(
            ReplayLength.SelectedIndex - Math.Sign(args.Delta), 0, ReplayLength.Items.Count - 1);
        if (ReplayLength.Items[nextIdx] is DurationStopOption opt)
            SelectReplayDuration(opt.Seconds, commit: true);
        args.Handled = true;
    }

    private void ReplayLength_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (_suppressDurationSelection)
            return;
        if (ReplayLength.SelectedItem is DurationStopOption opt)
            SelectReplayDuration(opt.Seconds, commit: !DurationPillHost.IsMouseCaptured);
    }

    private void ReplayLength_SizeChanged(object sender, SizeChangedEventArgs args)
        => UpdateDurationLensOverlay(animate: false);

    private void CenterReplayLength()
    {
        LayoutHomeElements();
        Dispatcher.InvokeAsync(LayoutHomeElements, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void UpdateDurationPill(bool animate = false) => UpdateDurationLensOverlay(animate);

    private void Home_Click(object sender, RoutedEventArgs args) => ShowPanel("home");
    private void Library_Click(object sender, RoutedEventArgs args) => ShowPanel("library");
    private void Settings_Click(object sender, RoutedEventArgs args)
    {
        ShowPanel("settings");
        if (MicrophoneDevice.Items.Count == 0)
            _ = LoadAudioControlsAsync(_settings.Audio);
    }

    private void SettingsTab_Click(object sender, RoutedEventArgs args)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag } active)
            return;

        foreach (var tab in new[] { SettingsTabCapture, SettingsTabSharing, SettingsTabAppearance, SettingsTabAudio, SettingsTabArchive })
            tab.Style = (Style)FindResource(ReferenceEquals(tab, active) ? "ActiveSettingsTabButton" : "SettingsTabButton");

        FrameworkElement section = tag switch
        {
            "Sharing" => SettingsSharingSection,
            "Appearance" => SettingsAppearanceSection,
            "Audio" => SettingsAudioSection,
            "Archive" => ArchiveSettings,
            _ => SettingsCaptureSection
        };
        if (tag == "Archive")
            ArchiveSettings.IsExpanded = true;
        section.BringIntoView();
    }
    private void Minimize_Click(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs args) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs args) => Close();
    private void CopySavedClip_Click(object sender, RoutedEventArgs args)
    {
        var copy = CopySavedClip.IsChecked == true;
        SaveClipActions(_settings.AutoUpload && !copy, copy);
    }

    private void AutoUpload_Click(object sender, RoutedEventArgs args)
    {
        var upload = AutoUpload.IsChecked == true;
        SaveClipActions(upload, _settings.CopySavedClip && !upload);
    }

    private void SaveClipActions(bool upload, bool copy)
    {
        try
        {
            var settings = _settings with { AutoUpload = upload, CopySavedClip = copy };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            StatusMessage.Text = upload
                ? T("Otomatik yükleme açık.", "Automatic upload is on.")
                : copy
                    ? T("Kaydedilen MP4 panoya kopyalanacak.", "Saved MP4 files will be copied to the clipboard.")
                    : T("Klipler yerel olarak kaydedilecek.", "Clips will be saved locally.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            StatusMessage.Text = T("Paylaşım ayarı kaydedilemedi.", "Could not save the sharing preference.") + " " + error.Message;
        }
        RefreshClipActionControls();
    }

    private void RefreshClipActionControls()
    {
        AutoUpload.IsChecked = _settings.AutoUpload && !_settings.CopySavedClip;
        CopySavedClip.IsChecked = _settings.CopySavedClip;
    }

    private void Motion_Click(object sender, RoutedEventArgs args)
    {
        var enabled = MotionEnabled.IsChecked == true;
        try
        {
            var settings = _settings with { Motion = enabled };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            UpdateInterfaceMotion();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MotionEnabled.IsChecked = _settings.Motion;
            StatusMessage.Text = T("Arka plan hareket ayarı kaydedilemedi. ", "Could not save background motion preference. ") + error.Message;
        }
    }

    private void LanguageChoice_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (_initializingLanguage || _store is null || LanguageChoice.SelectedIndex < 0)
            return;
        var english = LanguageChoice.SelectedIndex == 0;
        if (_settings.English == english)
            return;
        try
        {
            var settings = _settings with { English = english };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            EnglishUi.ApplyLanguage(english);
            ApplyDynamicLanguageRefresh();
            StatusMessage.Text = EnglishUi.Choose(english, "Dil Türkçe olarak güncellendi.", "Language updated to English.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _initializingLanguage = true;
            LanguageChoice.SelectedIndex = _settings.English ? 0 : 1;
            _initializingLanguage = false;
            StatusMessage.Text = T("Dil ayarı kaydedilemedi. ", "Could not save language setting. ") + error.Message;
        }
    }

    private GlassStyleProfile SelectedGlassStyle =>
        GlassStyleChoice.SelectedIndex is >= 0 and <= 4 && Enum.IsDefined((GlassStyleProfile)GlassStyleChoice.SelectedIndex)
            ? (GlassStyleProfile)GlassStyleChoice.SelectedIndex
            : GlassStyleProfile.Default;

    private void SyncGlassStyle()
        => SyncDesktopGlass();

    private void GlassStyleChoice_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (_initializingAppearance || _store is null || GlassStyleChoice.SelectedIndex < 0)
            return;
        var nextStyle = SelectedGlassStyle;
        if (_settings.GlassStyle == nextStyle)
            return;
        try
        {
            var settings = _settings with { GlassStyle = nextStyle };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            SyncGlassStyle();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _initializingAppearance = true;
            GlassStyleChoice.SelectedIndex = Enum.IsDefined(_settings.GlassStyle) ? (int)_settings.GlassStyle : 0;
            _initializingAppearance = false;
            StatusMessage.Text = T("Cam stili ayarı kaydedilemedi. ", "Could not save glass material preference. ") + error.Message;
        }
    }

    private void ReduceTransparency_Click(object sender, RoutedEventArgs args)
    {
        var reduced = ReduceTransparency.IsChecked == true;
        try
        {
            var settings = _settings with { ReduceTransparency = reduced };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            SyncGlassStyle();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ReduceTransparency.IsChecked = _settings.ReduceTransparency;
            StatusMessage.Text = T("Saydamlık ayarı kaydedilemedi. ", "Could not save transparency preference. ") + error.Message;
        }
    }

    private void SmoothTransitions_Click(object sender, RoutedEventArgs args)
    {
        var enabled = SmoothTransitions.IsChecked == true;
        try
        {
            var settings = _settings with { SmoothTransitions = enabled };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            SyncMotionCraft();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SmoothTransitions.IsChecked = _settings.SmoothTransitions;
            StatusMessage.Text = T("Geçiş ayarı kaydedilemedi. ", "Could not save transition preference. ") + error.Message;
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Loaded -= OnLoaded;
        try
        {
            if (Path.IsPathFullyQualified(_clipsPath) is false)
                throw new IOException("Windows Videos folder could not be found.");
            Directory.CreateDirectory(_clipsPath);
            var settingsPath = Path.Combine(_root, "settings.json");
            var hadSettingsFile = File.Exists(settingsPath);
            _settings = AtomicJson.Read<ClipSettings>(settingsPath) ?? new ClipSettings();
            _capturePreferencesLoaded = true;
            _micMuted = _settings.MicrophoneMuted || !_settings.Microphone;
            _loadedAudio = _settings.Audio ?? new CaptureAudio();
            SystemGain.Value = Math.Clamp(_loadedAudio.SystemPercent, 0, 200);
            MicrophoneGain.Value = Math.Clamp(_loadedAudio.MicrophonePercent, 0, 200);
            ProviderChoice.SelectedIndex = _settings.Provider switch { Provider.Gofile => 1, Provider.Catbox => 2, _ => 0 };
            SpeedLimit.Text = _settings.SpeedLimit.ToString(CultureInfo.InvariantCulture);
            RefreshClipActionControls();
            _initializingAppearance = true;
            SmoothTransitions.IsChecked = _settings.SmoothTransitions;
            GlassStyleChoice.SelectedIndex = Enum.IsDefined(_settings.GlassStyle) ? (int)_settings.GlassStyle : 0;
            ReduceTransparency.IsChecked = _settings.ReduceTransparency;
            _initializingAppearance = false;
            SyncMotionCraft();
            SyncGlassStyle();
            AutoCopy.IsChecked = _settings.AutoCopy;
            AutoFallback.IsChecked = _settings.AutoFallback;
            StorageLimit.Text = (_settings.QuotaBytes / 1_000_000_000d).ToString("0.###", CultureInfo.CurrentCulture);
            AutoCleanup.IsChecked = _settings.AutoCleanup;
            KeepUnshared.IsChecked = _settings.KeepUnshared;
            AutoUpdates.IsChecked = _settings.AutoUpdates;
            IncludePreviews.IsChecked = _settings.IncludePreviews;
            CurrentVersionLabel.Text = "RollClip " + InstalledVersion.ToString(3);
            if (_smokeMarker is null)
            {
                try { StartWithWindows.IsChecked = ReadAndMigrateStartup(); }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    StatusMessage.Text = T("Windows başlangıç ayarı güncellenemedi. ", "Could not update Windows startup setting. ") + error.Message;
                }
            }
            EnglishUi.ApplyLanguage(_settings.English);
            PopulateReplayDurationItems(_settings.ReplaySeconds);
            DesktopAudio.IsChecked = _settings.DesktopAudio;
            Microphone.IsChecked = _settings.Microphone;
            GameOnlyAudio.IsChecked = _settings.GameOnlyAudio;
            AutoGame.IsChecked = _settings.AutoGame;
            EditorOnly.IsChecked = _settings.EditorOnly;
            AutoKills.IsChecked = !_settings.EditorOnly && _settings.AutoKills;
            ApplyEditorLock();
            KillThreshold.SelectedIndex = _settings.ClutchOnly ? 4 : _settings.AceOnly ? 3 : Math.Clamp(_settings.KillMinimum, 1, 3) - 1;
            KillLength.SelectedIndex = _settings.DynamicRound && KillThreshold.SelectedIndex >= 3 ? 2 : _settings.KillLong ? 1 : 0;
            KillGap.SelectedIndex = _settings.KillGapSeconds switch { 5 => 1, 7 => 2, _ => 0 };
            KillName.Text = _settings.KillAlias ?? "";
            UpdateImportFolderLabel();
            CaptureMethodChoice.SelectedIndex = Enum.IsDefined(_settings.Method) ? (int)_settings.Method : 0;
            SaveSound.IsChecked = _settings.SaveSound;
            InterfaceSounds.IsChecked = UiSounds.Enabled = _settings.InterfaceSounds;
            _initializingLanguage = true;
            LanguageChoice.SelectedIndex = _settings.English ? 0 : 1;
            _initializingLanguage = false;
            LoadGameProfiles();
            GameName.Text = _settings.Game ?? "";
            MotionEnabled.IsChecked = _settings.Motion;
            ArchiveFolderBox.Text = _settings.ArchiveFolder ?? "";
            RefreshArchiveControls();
            RefreshIgnoredAppsUi();
            RecordingQualityChoice.SelectedIndex = Enum.IsDefined(_settings.Quality) ? (int)_settings.Quality : 0;
            ApplyCustomQualityControls(_settings.CustomQuality);
            ApplyReplayBufferControls(_settings.BufferMode, _settings.ManualRamLimitMb);
            ReplayKeyChoice.ItemsSource = Enumerable.Range(6, 7).Select(key => $"F{key}").ToArray();
            ReplayKeyChoice.SelectedIndex = _settings.ReplayKey is >= 6 and <= 12 ? _settings.ReplayKey - 6 : 2;
            InitializeShortcuts();
            InitializeLiveTools();
            UpdateReplayKeyLabel();
            _store = new ClipStore(Path.Combine(_root, "library.json"));
            InitializeGallery();
            var migratedStage = OnboardingPolicy.ResolveExistingUserMigration(
                hadSettingsFile, _store.Snapshot().Count > 0, _settings.OnboardingStage);
            if (migratedStage != _settings.OnboardingStage)
            {
                _settings = _settings with { OnboardingStage = migratedStage };
                try { AtomicJson.Write(settingsPath, _settings); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            _queue = new UploadQueue(_store,
                [new FreeUploadProvider(_http, Provider.Litterbox), new FreeUploadProvider(_http, Provider.Gofile), new FreeUploadProvider(_http, Provider.Catbox)],
                () => Volatile.Read(ref _settings).SpeedLimit);
            _queue.Changed += clip =>
            {
                var changedAt = Stopwatch.GetTimestamp();
                _ = Dispatcher.InvokeAsync(() => OnClipChanged(clip, changedAt));
            };
            _queue.Progress += (id, percent) => _ = Dispatcher.InvokeAsync(() =>
            {
                if (_progressId != id)
                    return;
                UploadProgress.Value = percent;
                if (percent >= 100)
                    StatusMessage.Text = T("Dosya gönderildi. Servisten bağlantı bekleniyor…", "File uploaded. Waiting for share link…");
                else if (_store?.Find(id) is { } active && Stopwatch.GetElapsedTime(_uploadStarted).TotalSeconds > 0.5)
                {
                    var elapsed = Stopwatch.GetElapsedTime(_uploadStarted).TotalSeconds;
                    var sent = active.Bytes * Math.Clamp(percent, 0, 100) / 100;
                    var rate = sent / elapsed;
                    var unit = T("sn", "s");
                    var remaining = rate > 0 ? $" · ~{(active.Bytes - sent) / rate:F0} {unit}" : "";
                    StatusMessage.Text = T($"{active.Provider} · %{percent:F0} · {rate / 1024:F0} KiB/sn{remaining}",
                        $"{active.Provider} · {percent:F0}% · {rate / 1024:F0} KiB/s{remaining}");
                }
            });
            RefreshLibrary();
            UpdateHomeCoreVisuals();
            Dispatcher.InvokeAsync(() => { LayoutHomeElements(); SyncActiveNavThumb(animate: false); },
                System.Windows.Threading.DispatcherPriority.Loaded);
            if (_smokeMarker is not null)
                return;
            if (OnboardingPolicy.ShouldShowOnboarding(_settings.OnboardingStage, _settings.EditorOnly, _armed || _sessionRecording))
                StartOnboardingScene();
            UpdateInterfaceMotion();
            CreateTrayIcon();
            _windowSource = PresentationSource.FromVisual(this) as HwndSource;
            _windowSource?.AddHook(WindowMessage);
            RefreshWindows_Click(this, new RoutedEventArgs());
            _queueTask = RunQueueAsync(_queue);
            _backgroundTimer.Tick += BackgroundTick;
            _backgroundTimer.Start();
            if (_settings.ArchiveFolder is { } archiveFolder)
            {
                var pending = _store.Snapshot().Where(clip => clip.PendingArchiveFolder == archiveFolder).ToArray();
                if (pending.Length > 0)
                    _ = BackupClipsAsync(pending, archiveFolder);
            }
            _ = RecoverInterruptedSessionsAsync(automatic: true, onlyBeforeLaunch: true);
            if (Environment.GetCommandLineArgs().Contains("--tray"))
                Hide();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or FormatException or System.Security.SecurityException)
        {
            _diagnostics.CaptureFailed(error);
            StatusMessage.Text = T("Klip arşivi veya ayarlar açılamadı. ", "Could not open clip library or settings. ") + error.Message;
            RefreshButtons();
        }
    }

    private async Task RunQueueAsync(UploadQueue queue)
    {
        try { await Task.Run(() => queue.RunAsync(_shutdown.Token)).ConfigureAwait(false); }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException && _shutdown.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            _ = Dispatcher.InvokeAsync(() =>
                StatusMessage.Text = T("Yükleme kuyruğu arşivi güncelleyemedi. ", "Upload queue could not update the library. ") + error.Message);
        }
    }

    private nint WindowMessage(nint window, int message, nint parameter, nint data, ref bool handled)
    {
        if (message == WmHotkey && (_armed || _sessionRecording))
        {
            if (parameter == ReplayHotkey && _armed && _hotkeyRegistered)
            {
                handled = true;
                _ = SaveReplayAsync(viaHotkey: true);
            }
            else if (parameter == MarkerHotkey && _markerHotkeyRegistered)
            {
                handled = true;
                DropLiveMarker();
            }
            else if (parameter == ScreenshotHotkey && _armed && !_sessionRecording && _screenshotHotkeyRegistered)
            {
                handled = true;
                _ = TakeInstantScreenshotAsync();
            }
            else if (_armed && _activeShortcuts.TryGetValue((int)parameter, out var shortcut))
            {
                handled = true;
                _ = SaveReplayAsync(viaHotkey: true, requestedSeconds: shortcut.Seconds);
            }
        }
        return 0;
    }

    private void EditorOnly_Checked(object sender, RoutedEventArgs args)
    {
        if (AutoKills is null) return;
        AutoKills.IsEnabled = EditorOnly.IsChecked != true;
        if (!AutoKills.IsEnabled) AutoKills.IsChecked = false;
    }

    private void ApplyEditorLock()
    {
        bool locked = _settings.EditorOnly;
        if (locked)
        {
            _selectedTarget = null;
            _sourceLost = false;
            _permissionDenied = false;
        }
        UpdateHomeCoreVisuals();
    }

    private void RefreshWindows_Click(object sender, RoutedEventArgs args)
    {
        if (_settings.EditorOnly) return;
        var previous = _selectedTarget?.Handle;
        var windows = WindowsCapture.Windows(_windowSource?.Handle ?? 0);
        if (previous is { } prevHandle && windows.FirstOrDefault(w => w.Handle == prevHandle) is { } matched)
            _selectedTarget = matched with { ProcessName = WindowsCapture.ProcessName(matched.Handle), ProcessId = WindowsCapture.ProcessId(matched.Handle) };
        else if (previous is not null)
            _selectedTarget = null;
        UpdateHomeCoreVisuals();
    }

    private async void Arm_Click(object sender, RoutedEventArgs args)
    {
        _autoGamePaused = _capture is not null;
        _pausedByUser = _capture is not null;
        await ToggleCaptureAsync();
    }

    private async Task ToggleCaptureAsync(bool automatic = false, CaptureProfile? resumeProfile = null)
    {
        if (_settings.EditorOnly || _captureBusy || _recovering || _isFinalizing || _store is null)
            return;
        if (_sessionRecording)
        {
            if (!automatic)
                ShowErrorFeedback(T("Önce tam kaydı durdurun.", "Stop full recording first."));
            return;
        }
        if (_capture is null && EditorOnly.IsChecked == true)
        {
            if (!automatic) StatusMessage.Text = T("Önce Yalnızca editör ayarını kaydet veya kaldır.", "Save or uncheck Editor only first.");
            return;
        }
        if (_capture is { } active)
        {
            _captureGuard.Next();
            SetCaptureBusy(true);
            _capture = null;
            SetReplayArmed(false);
            try
            {
                await active.DisposeAsync();
                _diagnostics.CaptureStopped();
                StatusMessage.Text = T("Pencere kaydı durdu.", "Window capture stopped.");
            }
            catch (Exception error) when (IsReplayError(error))
            {
                _diagnostics.CaptureFailed(error);
                ShowReplayStatus(error.Message, Forms.ToolTipIcon.Warning);
            }
            finally
            {
                SetCaptureBusy(false);
                UpdateHomeCoreVisuals();
            }
            return;
        }
        _diagnostics.BeginCapture();
        if (_selectedTarget is not { } target)
        {
            _diagnostics.CaptureFailed(new CaptureException("Select an open, non-minimized window."));
            if (!automatic)
                ShowErrorFeedback(T("Merkez menüden bir oyun penceresi seçin.", "Select a game window from the status menu first."));
            return;
        }
        if (!automatic && !SaveSettings())
        {
            _diagnostics.CaptureFailed(new CaptureException("Could not save capture settings."));
            return;
        }

        var profile = resumeProfile ?? ProfileFor(target.Handle);
        var dxgiOutput = profile.DxgiOutputIndex;
        if (profile.Method == CaptureMethod.Dxgi && (automatic || MessageBox.Show(this,
            EnglishUi.Choose(_settings.English,
                $"DXGI, ekran {dxgiOutput + 1} üzerindeki masaüstü ve diğer pencereleri de kaydeder. Devam edilsin mi?",
                $"DXGI records the entire display {dxgiOutput + 1}, including the desktop and other windows. Continue?"),
            "RollClip · DXGI", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes))
            return;

        var gen = _captureGuard.Next();
        _sourceLost = false;
        _permissionDenied = false;
        _captureHasError = false;
        _lastCaptureErrorText = null;
        SetCaptureBusy(true);
        var capture = new WindowsCapture();
        try
        {
            StatusMessage.Text = T("Windows pencere kaydı başlatılıyor…", "Starting Windows capture…");
            _activeDefaultDuration = _selectedReplaySeconds > 0 ? _selectedReplaySeconds : profile.Seconds;
            var bufferSeconds = Math.Max(_activeDefaultDuration, (_settings.Shortcuts ?? []).Select(item => item.Seconds).DefaultIfEmpty().Max());
            if (_settings.AutoKills && (_settings.AceOnly || _settings.ClutchOnly) && _settings.DynamicRound &&
                string.Equals(WindowsCapture.ProcessName(target.Handle), "valorant-win64-shipping", StringComparison.OrdinalIgnoreCase))
                bufferSeconds = Math.Max(bufferSeconds, AceTracker.RoundSeconds);
            var targetPid = WindowsCapture.ProcessId(target.Handle);
            var bufferSettings = new ReplayBufferSettings(_settings.BufferMode, _settings.ManualRamLimitMb).Normalize();
            await capture.StartAsync(target.Handle, Path.Combine(_root, "replay"), bufferSeconds,
                profile.DesktopAudio, profile.Microphone, _shutdown.Token, profile.Quality, profile.GameOnlyAudio,
                profile.Method, profile.Audio, profile.Custom, _settings.English, bufferSettings,
                notice => _ = Dispatcher.InvokeAsync(() => OnBufferNotice(capture, notice)), dxgiOutput, microphoneMuted: _micMuted);
            if (!_captureGuard.IsCurrent(gen) || targetPid == 0 || targetPid != WindowsCapture.ProcessId(target.Handle))
            {
                await capture.DisposeAsync();
                throw new CaptureException(T("Seçilen oyun penceresi kapandı.", "The selected game window closed."));
            }
            _candidateEvaluator.ResetBackoff();
            _activeCapturePid = targetPid;
            _activeProfile = profile;
            _lastFreshFrame = Stopwatch.GetTimestamp();
            AudioDeviceStatus.Text = capture.AudioStatus;
            _capture = capture;
            _activeCaptureWindow = target.Handle;
            _activeGameLabel = ResolveFriendlyGameLabel(profile.Label, target.Handle);
            _liveMarkers.Clear();
            _diagnostics.CaptureStarted(capture.Source, capture.Encoder, capture.FallbackDetails, capture.VideoFormat,
                $"{capture.BufferStorage} ({capture.BufferReason})");
            SetReplayArmed(true);
            TriggerCorePulse(650);
            var bufferTag = capture.BufferStorage switch
            {
                ReplayBufferStorage.Ram => "RAM",
                ReplayBufferStorage.DiskFallback => T("Disk (bellek koruması)", "Disk (memory guard)"),
                _ => "Disk"
            };
            StatusMessage.Text = capture.BufferStorage == ReplayBufferStorage.DiskFallback
                ? ReplayBufferPlanner.DescribeFallback(capture.BufferReason, _settings.English)
                : T(
                    $"Kayıt hazır · {capture.Source} · {capture.Encoder} · {capture.FormatLabel} · {bufferTag} {_activeDefaultDuration} sn. " +
                    (_hotkeyRegistered ? $"Klip için {ReplayKeyLabel}." : "Menüden Son anı kaydet'i kullanın."),
                    $"Capture ready · {capture.Source} · {capture.Encoder} · {capture.FormatLabel} · {bufferTag} {_activeDefaultDuration}s. " +
                    (_hotkeyRegistered ? $"Press {ReplayKeyLabel} to save a clip." : "Use Save last moment from the menu."));
            _ = WatchCaptureAsync(capture);
        }
        catch (Exception error) when (IsReplayError(error))
        {
            if (_capture != capture)
                try { await capture.DisposeAsync(); }
                catch (Exception cleanupError) when (IsReplayError(cleanupError)) { }
            _diagnostics.CaptureFailed(error, capture.FallbackDetails);
            if (_captureGuard.IsCurrent(gen))
            {
                _candidateEvaluator.RecordStartFailure(DateTimeOffset.UtcNow);
                _captureHasError = true;
                _lastCaptureErrorText = ReplayErrorMessage(error);
            }
            if (!_shutdown.IsCancellationRequested)
                ShowReplayStatus(ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
        }
        finally
        {
            SetCaptureBusy(false);
            UpdateHomeCoreVisuals();
        }
    }

    private async Task WatchCaptureAsync(WindowsCapture capture)
    {
        try { await capture.Completion; }
        catch (Exception error) when (IsReplayError(error))
        {
            if (_capture != capture)
                return;
            var wasSession = _sessionRecording;
            var partialPath = wasSession ? capture.SessionPartialPath : null;
            if (wasSession)
                PersistActiveSessionMetadata(capture);
            _captureCleanupCount++;
            _capture = null;
            _captureHasError = true;
            _lastCaptureErrorText = ReplayErrorMessage(error);
            _diagnostics.CaptureFailed(error);
            if (wasSession)
            {
                _sessionPendingPath = null;
                _sessionPendingName = null;
                _sessionPendingId = Guid.Empty;
                SetSessionRecordingState(false);
            }
            else
                SetReplayArmed(false);
            ShowReplayStatus(T("Pencere kaydı durdu. ", "Window capture stopped. ") + ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
            try { await capture.DisposeAsync(); }
            catch (Exception cleanupError) when (IsReplayError(cleanupError)) { }
            finally
            {
                _captureCleanupCount--;
                if (!_shutdown.IsCancellationRequested) SyncDesktopGlass();
            }
            if (wasSession && !string.IsNullOrEmpty(partialPath) && !_shutdown.IsCancellationRequested &&
                SessionRecorder.IsRecoverableFragmentedMp4(partialPath))
            {
                _ = RecoverInterruptedSessionsAsync(automatic: true, onlyBeforeLaunch: false);
            }
            UpdateHomeCoreVisuals();
        }
    }

    private async void SaveReplay_Click(object sender, RoutedEventArgs args) => await SaveReplayAsync();

    private async Task SaveReplayAsync(bool viaHotkey = false, bool test = false, int? requestedSeconds = null, KillHighlight? highlight = null)
    {
        if (_captureBusy)
        {
            if (viaHotkey && _armed)
            {
                if (_pendingReplays.Count < 3)
                {
                    _pendingReplays.Enqueue(requestedSeconds ?? _activeDefaultDuration);
                    StatusMessage.Text = T("Klip isteği sıraya alındı.", "Clip request queued.");
                }
                else
                    ShowErrorFeedback(T("Klip sırası dolu.", "Clip queue is full."));
            }
            return;
        }
        if (!_armed || _store is null || _capture is not { } capture)
            return;
        var copyToClipboard = highlight is null && !test && _settings.CopySavedClip;
        var saveStartedAt = Stopwatch.GetTimestamp();
        var segmentLag = capture.LatestSegmentAge is { } age ? Math.Clamp(age.TotalSeconds, 0, 2.0) : 0;
        var markerAnchorAt = saveStartedAt - (long)(segmentLag * Stopwatch.Frequency);
        var clipSeq = _recentClipState.AllocateSequence();
        _diagnostics.BeginSave(viaHotkey, ReplayKeyLabel);
        var mp4Ready = false;
        Clip? testClip = null;
        SetCaptureBusy(true);
        try
        {
            var effectiveSeconds = requestedSeconds ?? _activeDefaultDuration;
            var saveTimeoutSeconds = Math.Clamp(45 + effectiveSeconds / 2, 45, 360);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(saveTimeoutSeconds));
            var id = Guid.NewGuid();
            var name = (highlight is not null ? $"{_killGame} · {highlight.Label} · " : test ? T("Test klibi ", "Test clip ") : T("Klip ", "Clip ")) + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            var destination = Path.Combine(_clipsPath, $"{name}-{id:N}.mp4");
            StatusMessage.Text = T("Klip kaydediliyor…", "Saving clip…");
            var path = await capture.SaveAsync(destination, timeout.Token, effectiveSeconds);
            _diagnostics.Mp4Ready(id, saveStartedAt, Stopwatch.GetTimestamp());
            mp4Ready = true;
            if (highlight is null) NotifyClipSaved(test);
            FlashHud(highlight is not null ? $"{highlight.Label}" : T("KLİP KAYDEDİLDİ", "CLIP SAVED"));
            var savedDurationSeconds = Mp4.ReadDuration(path)?.TotalSeconds ?? effectiveSeconds;
            var liveMarks = _liveMarkers.ExtractForClip(savedDurationSeconds, markerAnchorAt);
            var combinedBookmarks = highlight is not null
                ? RecordedHud.MergeMarkers(highlight.Markers(savedDurationSeconds), liveMarks, savedDurationSeconds)
                : (liveMarks.Length > 0 ? liveMarks : null);
            var saved = await AddClipAsync(path, name, id, _activeGameLabel,
                allowUpload: highlight is null && !test && !copyToClipboard, separateMicrophone: capture.SeparateMicrophone,
                bookmarks: combinedBookmarks, highlight: highlight, selectInLibrary: highlight is null);
            if (!test)
                RecordVerifiedRecentClip(saved, clipSeq);
            if (copyToClipboard)
            {
                var copied = await TryCopySavedClipAsync(saved.FilePath);
                if (copied)
                    ShowSuccessFeedback(T("MP4 panoda. Sohbette Ctrl+V ile ekleyin.", "MP4 copied. Press Ctrl+V in any chat to attach it."));
                else
                    ShowErrorFeedback(T("Klip kaydedildi ancak dosya panoya kopyalanamadı.", "Clip saved, but the file could not be copied to the clipboard."));
            }
            else if (!test)
            {
                ShowSuccessFeedback(highlight is null ? T("Klip kaydedildi.", "Clip saved.")
                    : $"{highlight.Label} · " + T("Otomatik klip kaydedildi.", "Auto clip saved."));
            }
            if (test)
                testClip = saved;
        }
        catch (Exception error) when (IsReplayError(error))
        {
            _diagnostics.SaveFailed(error, mp4Ready);
            if (!_shutdown.IsCancellationRequested)
                ShowReplayStatus(mp4Ready
                    ? T("MP4 diskte, arşive eklenemedi. Klip klasörünü tarayın.", "MP4 saved to disk, but could not be added to library. Use Recover clips.")
                    : ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
        }
        finally
        {
            SetCaptureBusy(false);
            if (_armed && !_shutdown.IsCancellationRequested && _pendingReplays.TryDequeue(out var next))
                _ = Dispatcher.InvokeAsync(() => SaveReplayAsync(viaHotkey: true, requestedSeconds: next));
        }
        if (testClip is not null)
            await EditClipAsync(testClip);
    }

    private void SetReplayArmed(bool armed)
    {
        _armed = armed;
        RestartKillMonitor();
        MotionCraft.CaptureActive = armed || _sessionRecording;
        UpdateReplayKeyLabel();
        if (_windowSource is not null)
        {
            if (armed && !_hotkeyRegistered)
            {
                _hotkeyRegistered = RegisterHotKey(_windowSource.Handle, ReplayHotkey, 0x4000, (uint)(0x70 + _activeReplayKey - 1));
                _hotkeyConflict = !_hotkeyRegistered;
            }
            else if (!armed && _hotkeyRegistered)
            {
                UnregisterHotKey(_windowSource.Handle, ReplayHotkey);
                _hotkeyRegistered = false;
                _hotkeyConflict = false;
            }
            else if (!armed)
            {
                _hotkeyConflict = false;
            }
        }
        RegisterExtraShortcuts(armed);
        RegisterAuxHotkeys(armed || _sessionRecording);
        SyncLiveServices(armed || _sessionRecording);
        if (!armed)
        {
            _pendingReplays.Clear();
            _pendingDurationApply = false;
            DurationPendingLabel.Visibility = Visibility.Collapsed;
        }
        TestClipButton.IsEnabled = !_captureBusy && _armed;
        if (armed || _sessionRecording)
            _bufferTimer.Start();
        else
            _bufferTimer.Stop();
        RefreshCaptureStatus();
        UpdateInterfaceMotion();
        UpdateHomeCoreVisuals();
    }

    private void UpdateReplayKeyLabel()
    {
        _activeReplayKey = _settings.ReplayKey is >= 6 and <= 12 ? _settings.ReplayKey : 8;
        if (_onboardingActive && !_onboardingSampleVerified)
            OnboardingPromptText.Text = T($"Denemek için {ReplayKeyLabel} tuşuna bas", $"Press {ReplayKeyLabel} to try");
    }

    private void OnBufferNotice(WindowsCapture capture, ReplayBufferNotice notice)
    {
        if (_capture != capture || _shutdown.IsCancellationRequested)
            return;
        _diagnostics.BufferStorageChanged(notice.Storage, notice.Reason);
        ShowReplayStatus(ReplayBufferPlanner.DescribeFallback(notice.Reason, _settings.English), Forms.ToolTipIcon.Warning);
        FlashHud(T("BELLEK KORUMASI → DİSK", "MEMORY GUARD → DISK"), isWarning: true);
        RefreshCaptureStatus();
    }

    private void RefreshCaptureStatus()
    {
        UpdateSessionRecordButtonLabel();
        if (_sessionRecording)
        {
            var elapsed = _capture?.SessionElapsed ?? TimeSpan.Zero;
            var clock = FormatSessionClock(elapsed);
            var recStatus = T($"Tam kayıt · {clock}", $"Full recording · {clock}");
            var trayRec = "RollClip · " + recStatus;
            if (_tray is not null && _tray.Text != trayRec)
                _tray.Text = trayRec.Length > 127 ? trayRec[..127] : trayRec;
            UpdateHudStatus();
            UpdateHomeCoreVisuals();
            return;
        }

        var buffered = _armed ? _capture?.BufferedDuration : null;
        string bufferInfo = "";
        if (_armed && _capture is { } activeCapture)
        {
            bufferInfo = activeCapture.BufferStorage switch
            {
                ReplayBufferStorage.Ram => activeCapture.RamBytesInUse > 0
                    ? $" · RAM {ReplayBufferPlanner.FormatBytes(activeCapture.RamBytesInUse, _settings.English)}"
                    : " · RAM",
                ReplayBufferStorage.DiskFallback => T(" · Disk (yedek)", " · Disk (fallback)"),
                _ => " · Disk"
            };
        }
        var status = _settings.EditorOnly ? T("Yalnızca editör", "Editor only")
            : _pausedByUser ? T("Duraklatıldı", "Paused")
            : !_armed ? T("Oyun bekleniyor", "Waiting for game")
            : buffered is { } duration
                ? (_capture?.IsHistoryFilled == true
                    ? T($"Hazır · {Math.Floor(duration.TotalSeconds):0} sn{bufferInfo}", $"Ready · {Math.Floor(duration.TotalSeconds):0}s{bufferInfo}")
                    : T($"Geçmiş doluyor · {Math.Floor(duration.TotalSeconds):0} sn{bufferInfo}", $"Filling history · {Math.Floor(duration.TotalSeconds):0}s{bufferInfo}"))
                : T("Yeni görüntü gelmiyor", "No new frames");
        if (_armed && !_hotkeyRegistered)
            status += T($" · {ReplayKeyLabel} kullanılamıyor", $" · {ReplayKeyLabel} unavailable");
        if (_capture is { } current && AudioDeviceStatus.Text != current.AudioStatus)
            AudioDeviceStatus.Text = current.AudioStatus;
        var trayText = "RollClip · " + status;
        if (trayText.Length > 127)
            trayText = trayText[..127];
        if (_tray is not null && _tray.Text != trayText)
            _tray.Text = trayText;
        UpdateHudStatus();
        UpdateHomeCoreVisuals();
    }

    private void SetCaptureBusy(bool busy)
    {
        _captureBusy = busy;
        if (busy)
        {
            StopGalleryPreview();
            StopInterfaceMotion();
        }
        UpdateInterfaceMotion();
        TestClipButton.IsEnabled = !busy && _armed;
        UpdateHomeCoreVisuals();
        if (!busy && _exit && _shutdown.IsCancellationRequested)
            _ = Dispatcher.InvokeAsync(Close);
    }

    private static bool IsReplayError(Exception error) => error is CaptureException or COMException
        or OperationCanceledException or IOException or UnauthorizedAccessException or Win32Exception
        or ArgumentException or InvalidOperationException;

    private string ReplayErrorMessage(Exception error)
    {
        if (error is OperationCanceledException)
            return T("Kayıt işlemi zaman aşımına uğradı.", "Capture operation timed out.");
        if (_settings.English)
            return error.Message;
        return error.Message switch
        {
            "FFmpeg not found. Use the full RollClip package from GitHub Releases."
                => "FFmpeg bulunamadı. GitHub Releases üzerindeki tam RollClip paketini kullanın.",
            "Select an open, non-minimized window."
                => "Açık ve küçültülmemiş bir pencere seçin.",
            "Launcher or anti-cheat windows cannot be captured."
                => "Başlatıcı veya anti-cheat pencereleri kaydedilemez.",
            "Wait for the first replay segment to finish."
                => "İlk kayıt parçasının tamamlanmasını bekleyin.",
            "No new frames from the window. Restore the window."
                => "Pencereden yeni görüntü gelmiyor. Pencereyi geri açın.",
            "The replay was incomplete or unreadable and was not saved."
                => "Klip eksik olduğu veya okunamadığı için kaydedilmedi.",
            var message when message.StartsWith("Could not save MP4.", StringComparison.Ordinal)
                => "MP4 kaydedilemedi." + message["Could not save MP4.".Length..],
            "Windows video stream stopped."
                => "Windows görüntü akışı durdu.",
            "Unsupported Windows audio device PCM format."
                => "Windows ses aygıtının PCM biçimi desteklenmiyor.",
            _ => error.Message
        };
    }

    private void ShowReplayStatus(string message, Forms.ToolTipIcon icon)
    {
        _ = icon;
        if (!string.IsNullOrWhiteSpace(message))
            StatusMessage.Text = message;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint handle, int id);

    private async Task<Clip> AddClipAsync(string path, string name, Guid id, string? game = null,
        bool allowUpload = true, bool separateMicrophone = false, string? importKey = null, double[]? bookmarks = null,
        bool selectInLibrary = true, KillHighlight? highlight = null, KillCue[]? cues = null)
    {
        var settings = _settings;
        var upload = allowUpload && settings.AutoUpload;
        var store = _store ?? throw new InvalidOperationException("Clip library is not ready.");
        var clip = await Task.Run(() =>
        {
            var duration = Mp4.ReadDuration(path) ?? throw new IOException("Clip could not be read.");
            var saved = new Clip(id, path, name, DateTimeOffset.UtcNow, new FileInfo(path).Length, duration,
                Game: game, Provider: settings.Provider, State: upload ? UploadState.Queued : UploadState.Local,
                FallbackProvider: settings.FallbackProvider, PendingArchiveFolder: settings.ArchiveFolder,
                SeparateMicrophone: separateMicrophone, ImportKey: importKey, Bookmarks: bookmarks ?? highlight?.Markers(duration.TotalSeconds),
                KillCues: highlight?.Cues(duration.TotalSeconds) ?? cues);
            store.Add(saved);
            return saved;
        }, _shutdown.Token);
        _diagnostics.ClipChanged(clip, Stopwatch.GetTimestamp());
        RefreshLibrary(selectInLibrary ? clip.Id : null);
        StatusMessage.Text = upload
            ? T("Klip kaydedildi, yükleme sıraya alındı.", "Clip saved and queued for upload.")
            : T("Klip yerel arşive kaydedildi.", "Clip saved to local library.");
        if (upload)
            _queue?.Signal();
        if (clip.PendingArchiveFolder is { } folder)
            _ = BackupClipsAsync([clip], folder);
        return clip;
    }

    private void OnClipChanged(Clip clip, long changedAt)
    {
        if (_store?.Find(clip.Id)?.State != clip.State)
            return;
        _diagnostics.ClipChanged(clip, changedAt);
        RefreshLibrary();
        if (clip.State == UploadState.Uploading)
        {
            _progressId = clip.Id;
            _uploadStarted = changedAt;
            UploadProgress.Value = 0;
            UploadProgress.Visibility = Visibility.Visible;
            StatusMessage.Text = T("Yerel MP4 hazır. Yükleniyor…", "Local MP4 ready. Uploading…");
        }
        else if (_progressId == clip.Id)
        {
            _progressId = null;
            UploadProgress.Visibility = Visibility.Collapsed;
        }

        if (clip.State == UploadState.Uploaded)
        {
            var copied = _settings.AutoCopy && TryCopyAutomaticLink(clip.ShareUrl);
            var unit = T("sn", "s");
            var timing = clip.Timing is null ? "" : $" · {clip.Timing.LinkReady.TotalSeconds:F1} {unit}";
            var lifetime = clip.Provider == Provider.Litterbox ? T(" · Litterbox: 24 saat", " · Litterbox: 24 hours") : "";
            StatusMessage.Text = (copied
                ? T("Bağlantı panoya kopyalandı", "Link copied to clipboard")
                : T("Paylaşım bağlantısı hazır", "Share link ready")) + timing + lifetime;
            NotifyStatus(StatusMessage.Text);
        }
        else if (clip.State == UploadState.Cancelled)
            StatusMessage.Text = T("Yükleme iptal edildi.", "Upload cancelled.");
        else if (clip.Error is not null)
        {
            StatusMessage.Text = clip.Error + (clip.NextAttempt is null ? "" : T(" Otomatik yeniden denenecek.", " Will retry automatically."));
            if (clip.State == UploadState.Failed)
                NotifyStatus(StatusMessage.Text, Forms.ToolTipIcon.Warning);
        }
    }

    private void ChooseArchiveFolder_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = T("Drive ile eşitlenen arşiv klasörünü seçin", "Choose a Drive-synced backup folder") };
        if (dialog.ShowDialog(this) == true)
        {
            if (IsInside(dialog.FolderName, _clipsPath) || IsInside(_clipsPath, dialog.FolderName))
            {
                StatusMessage.Text = T("Yedek klasörü RollClip klip klasörüyle çakışamaz.", "Backup folder cannot overlap RollClip's clip folder.");
                return;
            }
            if (_settings.ImportFolder is { } watched && (IsInside(dialog.FolderName, watched) || IsInside(watched, dialog.FolderName)))
            {
                StatusMessage.Text = T("Yedek klasörü izlenen klasörle çakışamaz.", "Backup folder cannot overlap the watched folder.");
                return;
            }
            ArchiveFolderBox.Text = dialog.FolderName;
            RefreshArchiveControls();
        }
    }

    private void ClearArchiveFolder_Click(object sender, RoutedEventArgs args)
    {
        ArchiveFolderBox.Text = "";
        RefreshArchiveControls();
    }

    private void RefreshArchiveControls()
    {
        var saved = _settings.ArchiveFolder ?? "";
        var changed = !string.Equals(saved, ArchiveFolderBox.Text, StringComparison.Ordinal);
        ArchiveState.Text = changed ? T("Değişikliği uygulamak için ayarları kaydedin.", "Save settings to apply this change.")
            : saved.Length > 0 ? T("Otomatik kopya açık", "Automatic backup on") : T("Otomatik kopya kapalı", "Automatic backup off");
        OpenArchiveButton.IsEnabled = !changed && saved.Length > 0;
        ArchiveExistingButton.IsEnabled = OpenArchiveButton.IsEnabled && !_archiveBulkRunning;
    }

    private void OpenArchiveFolder_Click(object sender, RoutedEventArgs args)
    {
        if (_settings.ArchiveFolder is { } folder && Path.IsPathFullyQualified(folder) && Directory.Exists(folder))
            OpenPath(folder);
    }

    private async void ArchiveExisting_Click(object sender, RoutedEventArgs args)
    {
        if (_archiveBulkRunning || _store is null || _settings.ArchiveFolder is not { } folder)
            return;
        _archiveBulkRunning = true;
        ArchiveExistingButton.IsEnabled = false;
        try { await BackupClipsAsync(_store.Snapshot(), folder); }
        finally
        {
            _archiveBulkRunning = false;
            RefreshArchiveControls();
        }
    }

    private async Task BackupClipsAsync(IReadOnlyList<Clip> clips, string folder)
    {
        var token = _shutdown.Token;
        try
        {
            await _archiveGate.WaitAsync(token);
            try
            {
                if (_settings.ArchiveFolder != folder)
                    return;
                ArchiveStatus.Text = T("Klipler arşiv klasörüne kopyalanıyor…", "Copying clips to backup folder…");
                var english = _settings.English;
                var (copied, existing, failed, reason) = await Task.Run(async () =>
                {
                    var copied = 0;
                    var existing = 0;
                    var failed = 0;
                    string? reason = null;
                    foreach (var candidate in clips)
                    {
                        if (_store?.Find(candidate.Id) is not { LocalRemovedAt: null } clip)
                            continue;
                        if (Volatile.Read(ref _settings).ArchiveFolder != folder)
                            break;
                        try
                        {
                            var wasCopied = await ClipArchive.CopyAsync(folder, clip, token);
                            _store?.Change(clip.Id, current =>
                            {
                                var verified = current.WithVerifiedBackup(folder, DateTimeOffset.UtcNow, wasCopied);
                                return verified == current ? null : verified;
                            });
                            if (wasCopied)
                                copied++;
                            else
                                existing++;
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
                        {
                            failed++;
                            reason ??= error is DirectoryNotFoundException
                                ? EnglishUi.Choose(english, "Arşiv klasörünü ve Drive bağlantısını kontrol edin.", "Check the backup folder and Drive connection.")
                                : error is FileNotFoundException
                                    ? EnglishUi.Choose(english, "Yerel klip dosyası bulunamadı.", "Local clip file not found.")
                                    : error is UnauthorizedAccessException
                                        ? EnglishUi.Choose(english, "Dosyaya veya klasöre erişim yok.", "Access denied to file or folder.")
                                        : EnglishUi.Choose(english, "Dosya kopyalanamadı. Boş alanı ve mevcut kopyayı kontrol edin.", "Could not copy file. Check free space and existing copy.");
                        }
                    }
                    return (copied, existing, failed, reason);
                }, token);
                RefreshLibrary();
                if (_settings.ArchiveFolder != folder)
                    return;
                ArchiveStatus.Text = copied + existing + failed == 0
                    ? T("Yedeklenecek klip yok.", "No clips to back up.")
                    : T($"{copied} kopyalandı · {existing} doğrulandı · {failed} başarısız. {reason}",
                        $"{copied} copied · {existing} verified · {failed} failed. {reason}").TrimEnd();
                if (failed > 0)
                    StatusMessage.Text = T("Bazı klipler yedeklenemedi. Ayarlardan yeniden deneyebilirsiniz.",
                        "Some clips could not be backed up. You can retry from Settings.");
            }
            finally { ReleaseArchiveGate(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void ReleaseArchiveGate()
    {
        try { _archiveGate.Release(); }
        catch (ObjectDisposedException) { }
    }

    private void InterfaceSounds_Click(object sender, RoutedEventArgs args)
    {
        var enabled = InterfaceSounds.IsChecked == true;
        try
        {
            var settings = _settings with { InterfaceSounds = enabled };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            UiSounds.Enabled = enabled;
            if (enabled)
                UiSounds.Play("button/InterfaceSounds/on");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            InterfaceSounds.IsChecked = UiSounds.Enabled = _settings.InterfaceSounds;
            StatusMessage.Text = T("Arayüz sesi ayarı kaydedilemedi.", "Could not save the interface sound preference.") + " " + error.Message;
        }
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs args) => SaveSettings();

    private bool SaveSettings()
    {
        var lockCapture = EditorOnly.IsChecked == true;
        if (lockCapture && (_armed || _captureBusy))
        {
            ShowErrorFeedback(T("Önce kaydı durdur.", "Stop capture first."), EditorOnly);
            return false;
        }
        if (!int.TryParse(SpeedLimit.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int limit) ||
            limit is < 0 or > 100000)
        {
            ShowErrorFeedback(T("Hız sınırı için 0–100000 arasında bir sayı girin.", "Enter a rate limit between 0 and 100000."), SpeedLimit);
            return false;
        }
        if (!double.TryParse(StorageLimit.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out var storageGb)
            || !double.IsFinite(storageGb) || storageGb is < 0 or > 100000)
        {
            ShowErrorFeedback(T("Depolama sınırı geçersiz. 0 sınırsızdır.", "Invalid storage limit. 0 is unlimited."), StorageLimit);
            return false;
        }
        var archiveFolder = string.IsNullOrWhiteSpace(ArchiveFolderBox.Text) ? null : ArchiveFolderBox.Text.Trim();
        if (archiveFolder is not null)
        {
            if (IsInside(archiveFolder, _clipsPath) || IsInside(_clipsPath, archiveFolder))
            {
                ShowErrorFeedback(T("Yedek klasörü RollClip klip klasörüyle çakışamaz.", "Backup folder cannot overlap RollClip's clip folder."), ArchiveFolderBox);
                return false;
            }
            if (_pendingImportFolder is { } importFolder && (IsInside(archiveFolder, importFolder) || IsInside(importFolder, archiveFolder)))
            {
                ShowErrorFeedback(T("Yedek klasörü izlenen klasörle çakışamaz.", "Backup folder cannot overlap the watched folder."), ArchiveFolderBox);
                return false;
            }
        }
        var primaryKey = ReplayKeyChoice.SelectedIndex is >= 0 and <= 6 ? ReplayKeyChoice.SelectedIndex + 6 : 8;
        var primaryVk = 0x70 + primaryKey - 1;
        if (_shortcutDraft.Any(item => !item.Ctrl && !item.Shift && item.Key == primaryVk))
        {
            ShowErrorFeedback(T($"Ana kısayol (F{primaryKey}) bir ek kısayol ile çakışıyor.",
                $"Primary hotkey (F{primaryKey}) conflicts with an extra shortcut."), ReplayKeyChoice);
            return false;
        }
        if (AutoCleanup.IsChecked == true && !_settings.AutoCleanup &&
            MessageBox.Show(this, T("Favori olmayan, yerel yedeği doğrulanmış eski klipler sınır aşılınca silinebilir. Etkinleştirilsin mi?",
                "Older non-favorite clips with a verified local backup may be deleted when over the limit. Enable?"),
                "RollClip", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            AutoCleanup.IsChecked = false;
        var selectedQuality = SelectedRecordingQuality;
        if (selectedQuality == RecordingQuality.Custom && CustomBitrateMode.SelectedIndex == 1 &&
            (!int.TryParse(CustomBitrateBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var manualMbps) ||
             manualMbps is < CustomRecordingSettings.MinManualMbps or > CustomRecordingSettings.MaxManualMbps))
        {
            ShowErrorFeedback(T(
                $"Bit hızı için {CustomRecordingSettings.MinManualMbps}–{CustomRecordingSettings.MaxManualMbps} Mbps arasında bir sayı girin.",
                $"Enter a bitrate between {CustomRecordingSettings.MinManualMbps} and {CustomRecordingSettings.MaxManualMbps} Mbps."),
                CustomBitrateBox);
            return false;
        }
        var selectedBufferMode = ReplayBufferModeChoice.SelectedIndex is >= 0 and <= 2
            ? (ReplayBufferMode)ReplayBufferModeChoice.SelectedIndex
            : ReplayBufferMode.Auto;
        int? manualRamLimitMb = null;
        if (selectedBufferMode != ReplayBufferMode.Disk && RamLimitModeChoice.SelectedIndex == 1)
        {
            if (!int.TryParse(ManualRamLimitBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedRamMb) ||
                parsedRamMb is < ReplayBufferSettings.MinManualRamLimitMb or > ReplayBufferSettings.MaxManualRamLimitMb)
            {
                ShowErrorFeedback(T(
                    $"RAM sınırı için {ReplayBufferSettings.MinManualRamLimitMb}–{ReplayBufferSettings.MaxManualRamLimitMb} MB arasında bir sayı girin.",
                    $"Enter a RAM limit between {ReplayBufferSettings.MinManualRamLimitMb} and {ReplayBufferSettings.MaxManualRamLimitMb} MB."),
                    ManualRamLimitBox);
                return false;
            }
            manualRamLimitMb = parsedRamMb;
        }
        try
        {
            var seconds = ReplayDurations.Options.Contains(_selectedReplaySeconds) ? _selectedReplaySeconds : ReplayDurations.Default;
            var game = GameName.Text.Trim();
            var selectedProcess = lockCapture ? null : WindowsCapture.ProcessName(_selectedTarget?.Handle ?? 0);
            var autoGameProcess = AutoGame.IsChecked == true && selectedProcess is not null && !CaptureTargets.IsExcluded(selectedProcess)
                ? selectedProcess
                : _settings.AutoGameProcess;
            var customQuality = selectedQuality == RecordingQuality.Custom
                ? ReadCustomRecordingSettings()
                : _settings.CustomQuality;
            var hudCorner = HudCornerChoice.SelectedIndex is >= 0 and <= 3 ? (HudCorner)HudCornerChoice.SelectedIndex : HudCorner.TopRight;
            var gamepadPreset = GamepadPresetChoice.SelectedIndex is >= 0 and <= 2 ? (GamepadComboPreset)GamepadPresetChoice.SelectedIndex : GamepadComboPreset.ViewAndMenu;
            var settings = new ClipSettings(ProviderChoice.SelectedIndex switch { 1 => Provider.Gofile, 2 => Provider.Catbox, _ => Provider.Litterbox },
                AutoUpload.IsChecked == true && CopySavedClip.IsChecked != true, AutoCopy.IsChecked == true, limit, seconds,
                game.Length == 0 ? null : game, AutoFallback.IsChecked == true, DesktopAudio.IsChecked == true,
                Microphone.IsChecked == true, MotionEnabled.IsChecked == true,
                selectedQuality,
                primaryKey,
                archiveFolder,
                _pendingImportFolder, _pendingImportSince, GameOnlyAudio.IsChecked == true, AutoGame.IsChecked == true,
                autoGameProcess, SelectedCaptureMethod, SaveSound.IsChecked == true,
                false, LanguageChoice.SelectedIndex == 0, _shortcutDraft.ToArray(), ReadAudioControls(), (long)(storageGb * 1_000_000_000),
                AutoCleanup.IsChecked == true, KeepUnshared.IsChecked == true,
                AutoUpdates.IsChecked == true, IncludePreviews.IsChecked == true, InterfaceSounds.IsChecked == true,
                CopySavedClip.IsChecked == true, SmoothTransitions.IsChecked == true,
                SelectedGlassStyle, ReduceTransparency.IsChecked == true,
                !lockCapture && AutoKills.IsChecked == true, Math.Min(3, KillThreshold.SelectedIndex + 1), KillLength.SelectedIndex == 1, KillName.Text.Trim(),
                KillGap.SelectedIndex switch { 1 => 5, 2 => 7, _ => 3 }, lockCapture, KillThreshold.SelectedIndex == 3,
                KillThreshold.SelectedIndex == 4, KillThreshold.SelectedIndex >= 3 && KillLength.SelectedIndex == 2,
                customQuality, selectedBufferMode, manualRamLimitMb,
                SelectedDxgiOutputIndex, ReadAuxKeyChoice(MarkerKeyChoice), ReadAuxKeyChoice(ScreenshotKeyChoice),
                HudEnabled.IsChecked == true, hudCorner, GamepadEnabled.IsChecked == true, gamepadPreset,
                !lockCapture && AutoKnownGames.IsChecked == true, RecycleBinDelete.IsChecked != false,
                _settings.OnboardingStage, _settings.FirstRealClipCompleted, _settings.LastRealClipUtc,
                _settings.LastActiveUtc, _settings.IgnoredProcesses, _micMuted);
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            if (_settings.ArchiveFolder != settings.ArchiveFolder)
                ArchiveStatus.Text = "";
            var lockChanged = _settings.EditorOnly != lockCapture;
            var languageChanged = _settings.English != settings.English;
            var restartKills = settings.ClutchOnly != _settings.ClutchOnly || settings.DynamicRound != _settings.DynamicRound ||
                settings.AceOnly != _settings.AceOnly || settings.AutoKills != _settings.AutoKills || settings.KillAlias != _settings.KillAlias ||
                settings.English != _settings.English;
            Volatile.Write(ref _settings, settings);
            if (lockChanged || languageChanged)
            {
                ApplyEditorLock();
                if (lockChanged && !lockCapture && _smokeMarker is null)
                    RefreshWindows_Click(this, new RoutedEventArgs());
            }
            if (_armed && restartKills) RestartKillMonitor();
            SyncMotionCraft();
            SyncGlassStyle();
            SyncLiveServices(_armed || _sessionRecording);
            UiSounds.Enabled = settings.InterfaceSounds;
            if (languageChanged)
            {
                EnglishUi.ApplyLanguage(settings.English);
                ApplyDynamicLanguageRefresh();
            }
            RefreshArchiveControls();
            UpdateImportFolderLabel();
            if (_armed || _sessionRecording)
                RebindArmedHotkeys();
            else
                UpdateReplayKeyLabel();
            UpdateInterfaceMotion();
            if (_smokeMarker is null)
                SaveStartupPreference(StartWithWindows.IsChecked == true);
            var message = languageChanged
                ? EnglishUi.Choose(settings.English, "Dil Türkçe olarak güncellendi.", "Language updated to English.")
                : _armed
                    ? T("Ayarlar kaydedildi ve kısayollar anlık güncellendi.", "Settings saved and hotkeys updated.")
                    : T("Ayarlar kaydedildi.", "Settings saved.");
            ShowSuccessFeedback(message);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException
            or FormatException)
        {
            ShowErrorFeedback(T("Ayarlar kaydedilirken hata oluştu. ", "Could not save settings. ") + error.Message);
            return false;
        }
    }

    private void ApplyDynamicLanguageRefresh()
    {
        PopulateReplayDurationItems(_selectedReplaySeconds);
        UpdateSessionRecordButtonLabel();
        RefreshAuxKeyChoices();
        RefreshDisplays(SelectedDxgiOutputIndex);
        UpdateReplayKeyLabel();
        UpdateQualitySummary();
        RefreshCaptureStatus();
        UpdateHomeCoreVisuals();
        RefreshIgnoredAppsUi();
        RefreshArchiveControls();
        UpdateImportFolderLabel();
        RefreshGalleryFilterLabels();
        RefreshLibrary();
        if (QuickPreviewBar.Visibility == Visibility.Visible)
            RefreshQuickPreviewLabels();
        if (_capturingShortcut)
            ShortcutCaptureButton.Content = T("Tuşa basın… (Esc iptal)", "Press key… (Esc cancels)");
        else
            ShortcutCaptureButton.SetResourceReference(System.Windows.Controls.ContentControl.ContentProperty, "Str_PressKey");
        RefreshMicrophonePlaceholderLanguage();
        if (!_homeManual && MicrophoneDevice.Items.Count > 0)
            _ = LoadAudioControlsAsync(ReadAudioControls());
        if (!string.IsNullOrEmpty(UpdateStatus.Text))
            UpdateStatus.Text = _availableTag is null
                ? T("Daha yeni sürüm bulunamadı.", "No newer release found.")
                : T($"Yeni sürüm hazır · {_availableTag}", $"New release available · {_availableTag}");
        if (!string.IsNullOrEmpty(StorageStatus.Text))
            _ = RefreshStorageUsageAsync();
        ArchiveStatus.Text = "";
        ShortcutStatus.Text = "";
        if (_tray?.ContextMenuStrip is { Items.Count: > 0 } menu)
            menu.Items[0].Text = T("Çıkış", "Exit");
        RefreshStageGlassAfterResourceChange();
        Dispatcher.InvokeAsync(() => SyncActiveNavThumb(animate: false), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void RefreshGalleryFilterLabels()
    {
        var dateIndex = Math.Max(0, GalleryDate.SelectedIndex);
        var uploadIndex = Math.Max(0, GalleryUpload.SelectedIndex);
        var sortIndex = Math.Max(0, GallerySort.SelectedIndex);
        _refreshingLibrary = true;
        try
        {
            GalleryDate.ItemsSource = new[] { T("Tüm tarihler", "All dates"), T("Son 7 gün", "Last 7 days"), T("Son 30 gün", "Last 30 days") };
            GalleryUpload.ItemsSource = new[]
            {
                T("Tüm yüklemeler", "All uploads"), T("Yerel", "Local"), T("Sırada", "Queued"),
                T("Yükleniyor", "Uploading"), T("Yüklendi", "Uploaded"), T("Başarısız", "Failed"), T("İptal", "Cancelled")
            };
            GallerySort.ItemsSource = new[] { T("En yeni", "Newest"), T("En eski", "Oldest"), T("En uzun", "Longest"), T("En büyük", "Largest"), T("Kopyalar", "Copies") };
            GalleryDate.SelectedIndex = dateIndex;
            GalleryUpload.SelectedIndex = uploadIndex;
            GallerySort.SelectedIndex = sortIndex;
        }
        finally { _refreshingLibrary = false; }
    }

    private static bool ReadAndMigrateStartup()
    {
        using var readOnly = Registry.CurrentUser.OpenSubKey(StartupKey, writable: false);
        if (readOnly is null)
            return false;
        if (readOnly.GetValue(LegacyProductName) is string)
        {
            using var startup = Registry.CurrentUser.OpenSubKey(StartupKey, writable: true);
            if (startup is not null)
            {
                if (startup.GetValue(ProductName) is not string)
                    SetStartupCommand(startup);
                startup.DeleteValue(LegacyProductName, throwOnMissingValue: false);
                return startup.GetValue(ProductName) is string;
            }
        }
        return readOnly.GetValue(ProductName) is string;
    }

    private static void SaveStartupPreference(bool enabled)
    {
        using var startup = Registry.CurrentUser.CreateSubKey(StartupKey);
        if (enabled)
            SetStartupCommand(startup);
        else
            startup.DeleteValue(ProductName, throwOnMissingValue: false);
        startup.DeleteValue(LegacyProductName, throwOnMissingValue: false);
    }

    private static void SetStartupCommand(RegistryKey startup)
    {
        var exe = Environment.ProcessPath ?? throw new IOException("Application path could not be found.");
        startup.SetValue(ProductName, $"\"{exe}\" --tray");
    }

    private void RebindArmedHotkeys()
    {
        // The new primary may still be registered as an extra from the previous settings.
        RegisterExtraShortcuts(false);
        RegisterAuxHotkeys(false);
        if (_windowSource is not null && _hotkeyRegistered)
        {
            UnregisterHotKey(_windowSource.Handle, ReplayHotkey);
            _hotkeyRegistered = false;
        }
        UpdateReplayKeyLabel();
        if (_armed && _windowSource is not null)
            _hotkeyRegistered = RegisterHotKey(_windowSource.Handle, ReplayHotkey, 0x4000, (uint)(0x70 + _activeReplayKey - 1));
        if (_armed)
            RegisterExtraShortcuts(true);
        RegisterAuxHotkeys(_armed || _sessionRecording);
        RefreshCaptureStatus();
    }

    internal void BringToFront() => ShowWindow();

    internal void RequestExit()
    {
        _exit = true;
        Close();
    }

    private void RefreshButtons()
    {
        PreviewButton.IsEnabled = OpenButton.IsEnabled = SelectedClip is { LocalRemovedAt: null } && !_galleryMutating;
        FavoriteButton.IsEnabled = LibraryMoreButton.IsEnabled = SelectedClip is not null && !_galleryMutating;
        EditMetadataButton.IsEnabled = SelectedClip is not null && !_galleryMutating && !_editing;
        CopyOriginalButton.IsEnabled = PrepareDiscordButton.IsEnabled = ShowLocationButton.IsEnabled = OpenButton.IsEnabled;
        DeleteClipButton.IsEnabled = SelectedClip is not null && !_galleryMutating && SelectedClip?.State is not (UploadState.Queued or UploadState.Uploading);
        FavoriteButton.Content = SelectedClip?.Favorite == true ? T("Favoriden çıkar", "Unfavorite") : T("Favori", "Favorite");
        var clip = SelectedClip;
        CopyButton.IsEnabled = clip?.ShareUrl is not null && !clip.LinkExpired(DateTimeOffset.UtcNow);
        UploadButton.IsEnabled = !_galleryMutating && _queue is not null && clip is { LocalRemovedAt: null } &&
            clip.State is UploadState.Local or UploadState.Failed or UploadState.Cancelled or UploadState.Uploaded;
        CancelUploadButton.Visibility = clip?.State is UploadState.Queued or UploadState.Uploading ? Visibility.Visible : Visibility.Collapsed;
        CancelUploadButton.IsEnabled = !_galleryMutating && _queue is not null;
        UploadButton.Content = clip?.State == UploadState.Uploaded ? T("Yeni bağlantı oluştur", "Create new link") :
            clip?.State is UploadState.Failed or UploadState.Cancelled ? T("Yeniden dene", "Retry") : T("Bağlantı oluştur", "Create link");
        var localCount = _store?.Snapshot().Count(item => item.LocalRemovedAt is null) ?? 0;
        MergeClipsButton.IsEnabled = !_galleryMutating && !_editing && localCount >= ClipMerge.MinClips;
    }

    private async void Open_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is { } clip)
            await EditClipAsync(clip);
    }

    private async void LatestClip_Click(object sender, RoutedEventArgs args) => await EditLatestClipAsync();

    private async Task EditLatestClipAsync()
    {
        if (_store?.Snapshot().FirstOrDefault(clip => clip.LocalRemovedAt is null) is { } clip)
            await EditClipAsync(clip);
        else
            StatusMessage.Text = T("Henüz paylaşılacak bir klip yok.", "No clips to share yet.");
    }

    private void Folder_Click(object sender, RoutedEventArgs args) => OpenPath(_clipsPath);

    private async void RecoverClips_Click(object sender, RoutedEventArgs args)
    {
        if (_busy || _store is not { } store)
            return;
        if (_armed || _sessionRecording || _captureBusy)
        {
            StatusMessage.Text = T("Klip klasörünü taramak için önce kaydı durdurun.", "Stop capture before scanning the clip folder.");
            return;
        }
        _busy = _recovering = true;
        RecoverClipsButton.IsEnabled = false;
        UpdateHomeCoreVisuals();
        try
        {
            var recoveredSessions = await RecoverInterruptedSessionsAsync(automatic: false, onlyBeforeLaunch: false);
            StatusMessage.Text = T("Klip klasörü taranıyor…", "Scanning clip folder…");
            var added = await Task.Run(() => store.RecoverLocalClips(_clipsPath, _shutdown.Token, _sessionStartedUtc));
            var total = recoveredSessions + added;
            RefreshLibrary();
            StatusMessage.Text = total == 0
                ? T("Arşiv dışında yeni klip bulunamadı.", "No unindexed clips found.")
                : T($"{total} klip yerel arşive eklendi.", $"{total} clip(s) added to the local library.");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusMessage.Text = T("Klip klasörü taranamadı. ", "Could not scan the clip folder. ") + error.Message;
        }
        finally
        {
            _busy = _recovering = false;
            RecoverClipsButton.IsEnabled = true;
            UpdateHomeCoreVisuals();
        }
    }

    private void OpenPath(string path)
    {
        try { using var shell = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Win32Exception error) { StatusMessage.Text = T("Dosya veya klasör açılamadı. ", "Could not open file or folder. ") + error.Message; }
    }

    private void Copy_Click(object sender, RoutedEventArgs args) =>
        StatusMessage.Text = SelectedClip is { } clip && clip.LinkExpired(DateTimeOffset.UtcNow)
            ? T("Bağlantının süresi doldu. Yeni bağlantı oluşturabilirsiniz.", "This link has expired. You can create a new link.")
            : TryCopy(SelectedClip?.ShareUrl)
                ? T("Bağlantı panoya kopyalandı.", "Link copied to clipboard.")
                : T("Panoya erişilemedi.", "Could not access the clipboard.");

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs args)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version ?? new Version(0, 0, 0);
        StatusMessage.Text = TryCopy(_diagnostics.BuildReport(version, _hotkeyRegistered, ReplayKeyLabel))
            ? T("Tanılama raporu panoya kopyalandı.", "Diagnostics report copied to clipboard.")
            : T("Tanılama raporu kopyalanamadı.", "Could not copy diagnostics report.");
    }

    private static async Task<bool> TryCopySavedClipAsync(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetFileDropList(new StringCollection { path });
                return true;
            }
            catch (ExternalException)
            {
                if (attempt < 2)
                    await Task.Delay(50);
            }
        }
        return false;
    }

    private static bool TryCopyAutomaticLink(string? url)
    {
        try { return !Clipboard.ContainsFileDropList() && TryCopy(url); }
        catch (ExternalException) { return false; }
    }

    private static bool TryCopy(string? text)
    {
        if (text is null)
            return false;
        try { Clipboard.SetText(text); return true; }
        catch (ExternalException) { return false; }
    }

    private async void CancelUpload_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { } clip || _queue is not { } queue)
            return;
        try { await Task.Run(() => queue.Cancel(clip.Id)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { StatusMessage.Text = error.Message; }
    }

    private void Upload_Click(object sender, RoutedEventArgs args)
    {
        if (SelectedClip is not { } clip)
            return;
        try
        {
            if (_queue?.Enqueue(clip.Id, _settings.Provider, _settings.FallbackProvider, renew: true) is not null)
                StatusMessage.Text = T("Klip yükleme sırasına alındı.", "Clip queued for upload.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusMessage.Text = T("Kuyruk kaydedilemedi. ", "Could not save upload queue. ") + error.Message;
        }
    }

    private void ApplyWindowCorners() =>
        WindowBackdrop.Apply(this, enableSystemBackdrop: false);

    private void CreateTrayIcon()
    {
        if (_tray is not null)
            return;
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("Çıkış", "Exit"), null, (_, _) =>
        {
            UiSounds.Play("tray/exit");
            RequestExit();
        });
        System.Drawing.Icon? appIcon = null;
        try
        {
            if (Application.GetResourceStream(new Uri("pack://application:,,,/Assets/RollClip.ico"))?.Stream is { } iconStream)
            {
                using (iconStream)
                    appIcon = new System.Drawing.Icon(iconStream);
            }
            else if (Environment.ProcessPath is { } exe && File.Exists(exe))
                appIcon = System.Drawing.Icon.ExtractAssociatedIcon(exe);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }

        _trayIcon = appIcon;
        _tray = new Forms.NotifyIcon
        {
            Icon = appIcon ?? System.Drawing.SystemIcons.Application,
            Text = "RollClip",
            ContextMenuStrip = menu,
            Visible = true
        };
        _tray.DoubleClick += (_, _) =>
        {
            UiSounds.Play("tray/double-click");
            ShowWindow();
        };
        RefreshCaptureStatus();
    }

    private void ShowWindow()
    {
        ShowInTaskbar = true;
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs args)
    {
        if (!_exit && _tray is not null)
        {
            args.Cancel = true;
            ShowInTaskbar = false;
            Hide();
        }
        if (!args.Cancel && _captureBusy)
        {
            args.Cancel = true;
            _exit = true;
            _shutdown.Cancel();
            ShowInTaskbar = false;
            Hide();
        }
        base.OnClosing(args);
        if (!args.Cancel && _windowSource is not null)
        {
            SetReplayArmed(false);
            if (_sessionRecording)
            {
                PersistActiveSessionMetadata();
                SetSessionRecordingState(false);
            }
            _windowSource.RemoveHook(WindowMessage);
        }
    }

    protected override void OnClosed(EventArgs args)
    {
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
        MotionCraft.Springs.CancelAll();
        StopInterfaceMotion();
        StopOnboardingOrbLoop();
        CleanupOnboardingTempSample();
        _shortcutReminderTimer?.Stop();
        _recentClipTimer?.Stop();
        if (_smokeMarker is null && _capturePreferencesLoaded)
        {
            try
            {
                var updated = _settings with { LastActiveUtc = DateTimeOffset.UtcNow };
                AtomicJson.Write(Path.Combine(_root, "settings.json"), updated);
                Volatile.Write(ref _settings, updated);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        ShutdownDesktopGlass();
        StopGalleryPreview();
        StopQuickPreview();
        DisposeLiveServices();
        ChromeMovie.Close();
        _bufferTimer.Stop();
        _backgroundTimer.Stop();
        _toastTimer?.Stop();
        _shutdown.Cancel();
        foreach (var request in _thumbnailRequests.Values.ToArray())
            try { request.Cancel(); }
            catch (ObjectDisposedException) { }
        _thumbnailRequests.Clear();
        var capture = _capture;
        _capture = null;
        if (capture is not null)
        {
            try { Task.Run(async () => await capture.DisposeAsync()).GetAwaiter().GetResult(); }
            catch (Exception error) when (IsReplayError(error)) { }
        }
        try { Task.Run(() => Task.WhenAll(_queueTask, _killWorker)).Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception error) when (error is AggregateException or OperationCanceledException) { }
        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.ContextMenuStrip?.Dispose();
            _tray.Dispose();
            _tray = null;
        }
        _trayIcon?.Dispose();
        _trayIcon = null;
        _queue?.Dispose();
        _queue = null;
        _http.Dispose();
        _archiveGate.Dispose();
        _shutdown.Dispose();
        base.OnClosed(args);
        if (_exit)
            Application.Current.Shutdown();
    }

    private sealed record ClipSettings(Provider Provider = Provider.Litterbox, bool AutoUpload = false,
        bool AutoCopy = true, int SpeedLimit = 0, int ReplaySeconds = ReplayDurations.Default,
        string? Game = null, bool AutoFallback = false, bool DesktopAudio = true, bool Microphone = false, bool Motion = true,
        RecordingQuality Quality = RecordingQuality.High, int ReplayKey = 8, string? ArchiveFolder = null,
        string? ImportFolder = null, DateTimeOffset? ImportSince = null, bool GameOnlyAudio = false,
        bool AutoGame = false, string? AutoGameProcess = null, CaptureMethod Method = CaptureMethod.Auto,
        bool SaveSound = true, bool SaveNotice = false, bool English = true, ReplayShortcut[]? Shortcuts = null, CaptureAudio? Audio = null,
        long QuotaBytes = 0, bool AutoCleanup = false, bool KeepUnshared = true, bool AutoUpdates = false, bool IncludePreviews = false, bool InterfaceSounds = true,
        bool CopySavedClip = false, bool SmoothTransitions = true, GlassStyleProfile GlassStyle = GlassStyleProfile.Default, bool ReduceTransparency = false,
        [property: System.Text.Json.Serialization.JsonPropertyName("VideoAutoKills")] bool AutoKills = false, int KillMinimum = 1, bool KillLong = false, string? KillAlias = null, int KillGapSeconds = 3, bool EditorOnly = false, bool AceOnly = false, bool ClutchOnly = false, bool DynamicRound = false,
        CustomRecordingSettings? CustomQuality = null,
        ReplayBufferMode BufferMode = ReplayBufferMode.Auto,
        int? ManualRamLimitMb = null,
        int DxgiOutputIndex = 0,
        int MarkerKey = 7,
        int ScreenshotKey = 10,
        bool HudEnabled = false,
        HudCorner HudCorner = HudCorner.TopRight,
        bool GamepadEnabled = false,
        GamepadComboPreset GamepadPreset = GamepadComboPreset.ViewAndMenu,
        bool AutoKnownGames = false,
        bool RecycleBinDelete = true,
        OnboardingStage OnboardingStage = OnboardingStage.NotStarted,
        bool FirstRealClipCompleted = false,
        DateTimeOffset? LastRealClipUtc = null,
        DateTimeOffset? LastActiveUtc = null,
        string[]? IgnoredProcesses = null,
        bool MicrophoneMuted = false)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public Provider? FallbackProvider => AutoFallback
            ? (Provider switch { Provider.Catbox => Provider.Litterbox, Provider.Litterbox => Provider.Gofile, _ => Provider.Litterbox }) : null;
    }

    private sealed record ClipRow(Clip Clip, bool English)
    {
        public string Title => Clip.Name;
        public string Details => $"{Duration} · {Size} · {Date}";
        public string GalleryStatus => string.Join(" · ", new[]
        {
            Clip.Game,
            Clip.Tags is { Length: > 0 } tags ? string.Join(" ", tags.Take(3).Select(t => "#" + t)) : null,
            Clip.State == UploadState.Local ? Status : $"{Clip.Provider}: {Status}",
            Clip.LocalRemovedAt is not null ? EnglishUi.Choose(English, "Yalnız yedek kopya", "Backup copy only") : null,
            Clip.PendingArchiveFolder is not null ? EnglishUi.Choose(English, "Yedek bekliyor", "Backup pending") :
            Clip.BackupCopiedAt is not null ? EnglishUi.Choose(English, "Arşive kopyalandı", "Copied to backup folder") : null
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        public string Date => English
            ? Clip.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : Clip.CreatedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        public string Duration => Clip.Duration?.ToString(@"m\:ss") ?? "—";
        public string Size => $"{Clip.Bytes / 1_000_000d:F1} MB";
        public string? ShareLabel => Clip.ShareUrl is not { } url ? null
            : Clip.LinkExpired(DateTimeOffset.UtcNow)
                ? EnglishUi.Choose(English, "Bağlantının süresi doldu. Yeni bağlantı oluşturabilirsiniz.", "Link expired. You can create a new link.")
            : Clip.LinkExpiresAt is { } expiry
                ? EnglishUi.Choose(English, $"Bağlantı sonu: {expiry.ToLocalTime():dd.MM HH:mm} · {url}", $"Expires: {expiry.ToLocalTime():yyyy-MM-dd HH:mm} · {url}")
            : Clip.Provider == Provider.Litterbox
                ? EnglishUi.Choose(English, $"Litterbox · 24 saatlik bağlantı · {url}", $"Litterbox · 24-hour link · {url}")
            : Clip.Provider == Provider.Catbox
                ? EnglishUi.Choose(English, $"Catbox · kalıcı bağlantı · {url}", $"Catbox · permanent link · {url}")
            : url;
        public string Status => Clip.State switch
        {
            UploadState.Local => EnglishUi.Choose(English, "Yerel", "Local"),
            UploadState.Queued => Clip.NextAttempt is null ? EnglishUi.Choose(English, "Sırada", "Queued") : EnglishUi.Choose(English, "Yeniden denenecek", "Retry scheduled"),
            UploadState.Uploading => EnglishUi.Choose(English, "Yükleniyor", "Uploading"),
            UploadState.Cancelled => EnglishUi.Choose(English, "İptal edildi", "Cancelled"),
            UploadState.Uploaded => EnglishUi.Choose(English, "Bağlantı hazır", "Link ready"),
            _ => Clip.Error ?? EnglishUi.Choose(English, "Yüklenemedi", "Upload failed")
        };
    }
}
