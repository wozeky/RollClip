using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public partial class ClipEditor : Window
{
    private Mp4FrameTiming _timing = new(1.0 / 60, null);
    private static readonly string Ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
    private readonly Clip _clip;
    private readonly string _folder;
    private readonly string _dataRoot;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private CancellationTokenSource? _export;
    private double _duration;
    private bool _updating;
    private bool _playing;
    private double? _previewEnd;
    private bool _mediaReady;
    private bool _pendingInitialExport;
    private string? _lastExportPath;
    private Uri? _discordMessage;
    private static readonly Uri DiscordHome = new("https://discord.com/channels/@me");
    private static readonly HttpClient DiscordClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3),
        MaxResponseContentBufferSize = 256 * 1024
    };
    private HwndSource? _windowSource;
    private readonly Action<double[]> _storeBookmarks;
    private readonly bool _english;
    private double[] _bookmarks;
    private KillCue[] _cues;
    internal KillCue[] SavedCues { get; private set; } = [];
    private bool _refreshingBookmarks;
    private readonly List<TimeSegment> _cuts = [];
    private WaveformData? _waveform;
    private CancellationTokenSource? _waveformCts;
    private readonly TaskCompletionSource<bool> _mediaOpenedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal async Task WaitForPreviewFrameAsync(TimeSpan seekTo, TimeSpan timeout)
    {
        try { await _mediaOpenedTcs.Task.WaitAsync(timeout); }
        catch (TimeoutException) { return; }
        if (!_mediaReady || _duration <= 0)
            return;
        var target = TimeSpan.FromSeconds(Math.Clamp(seekTo.TotalSeconds, 0, Math.Max(0, _duration - 0.05)));
        _updating = true;
        Timeline.Value = target.TotalSeconds;
        PositionText.Text = FormatPosition(target.TotalSeconds);
        _updating = false;
        Preview.Position = target;
        Preview.Play();
        await Task.Delay(180);
        Preview.Pause();
        Preview.Position = target;
        await Task.Delay(140);
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    internal ClipEditor(Clip clip, string folder, string dataRoot, bool english, Action<double[]> storeBookmarks, string? feedName = null)
    {
        InitializeComponent();
        _clip = clip;
        ReplaceOriginal.IsEnabled = clip.CanReplaceLocal;
        _folder = folder;
        _dataRoot = dataRoot;
        _english = english;
        _storeBookmarks = storeBookmarks;
        _cues = clip.KillCues ?? [];
        _bookmarks = clip.Bookmarks ?? [];
        EnglishUi.ApplyLanguage(_english);
        PositionText.Text = FormatPosition(0);
        foreach (var preset in ClipExport.SizePresets)
            ExportSizeChoice.Items.Add(new ComboBoxItem { Content = preset.Label, Tag = preset.Bytes });
        ExportSizeChoice.Items.Add(new ComboBoxItem
        {
            Content = EnglishUi.Choose(_english, "Orijinal kalite", "Original quality"),
            Tag = 0L
        });
        ExportSizeChoice.SelectedIndex = 0;
        _duration = clip.Duration?.TotalSeconds ?? 0;
        MicPanel.Visibility = clip.SeparateMicrophone ? Visibility.Visible : Visibility.Collapsed;
        MoreExport.Content = EnglishUi.Choose(english, "Dışa aktar ▾", "Export ▾");
        MainMute.ToolTip = EnglishUi.Choose(english, "Çıktıda ana sesi kapat/aç", "Mute or restore main audio in export");
        MicMute.ToolTip = EnglishUi.Choose(english, "Çıktıda mikrofonu kapat/aç", "Mute or restore microphone in export");
        System.Windows.Automation.AutomationProperties.SetName(MainMute, (string)MainMute.ToolTip);
        System.Windows.Automation.AutomationProperties.SetName(MicMute, (string)MicMute.ToolTip);
        Timeline.ToolTip = EnglishUi.Choose(english, "← → Kare adımı · I / O Kırpma sınırları · B İşaret · X Aralığı çıkar", "← → Step frame · I / O Trim limits · B Bookmark · X Cut out selection");
        MainLabel.Text = EnglishUi.Choose(english, "Ana ses", "Main");
        System.Windows.Automation.AutomationProperties.SetName(MainGain, MainLabel.Text);
        FindKills.Content = EnglishUi.Choose(english, "Kill bul", "Find kills");
        FindKills.ToolTip = EnglishUi.Choose(english, "Yalnızca bu MP4’ü yerel olarak tara ve işaretle", "Scan only this MP4 locally and add bookmarks");
        ScanVideo.Content = EnglishUi.Choose(english, "Taramayı başlat", "Start scan");
        ScanName.Text = feedName ?? "";
        DetailedScan.Content = EnglishUi.Choose(english, "Hassas", "Detailed");
        DetailedScan.ToolTip = EnglishUi.Choose(english, "Saniyede 4 kare · Ses taramasında daha duyarlı", "4 fps OCR · Higher sensitivity for audio spikes");
        ScanRange.Content = EnglishUi.Choose(english, "Seçili aralık", "Trim range");
        PreviewKill.Content = EnglishUi.Choose(english, "İzle", "Preview");
        SkipKill.Content = EnglishUi.Choose(english, "Çıkar", "Skip");
        AcceptKills.Content = EnglishUi.Choose(english, "İşaretleri kaydet", "Save markers");
        UndoScan.Content = EnglishUi.Choose(english, "Geri al", "Undo");
        UndoScan.ToolTip = EnglishUi.Choose(english, "Son taramanın eklediği işaretleri kaldır", "Remove bookmarks added by the last scan");
        ScanGame.SelectionChanged += (_, _) => ScanName.IsEnabled = ScanGame.SelectedIndex is not (2 or 3);
        ScanGame.SelectedIndex = clip.Game?.ToLowerInvariant() switch
        {
            "cs2" or "counter-strike 2" => 1, "league of legends" or "lol" => 2, _ => 0
        };
        PhoneButton.Content = EnglishUi.Choose(english, "Telefona · QR", "Phone · QR");
        PhoneButton.ToolTip = EnglishUi.Choose(english, "Seçili süre ve boyutla 5 dakika paylaş", "Share selected range and size for 5 minutes");
        LayoutChoice.ItemsSource = english ? new[] { "Original frame", "9:16 · Crop", "9:16 · Fit" }
            : new[] { "Orijinal kadraj", "9:16 · Kırp", "9:16 · Sığdır" };
        LayoutChoice.SelectionChanged += (_, _) => UpdateViewport();
        LayoutChoice.SelectedIndex = 0;
        MoreExport.ToolTip = EnglishUi.Choose(english, "MP4 dışa aktarma ayarları", "MP4 export settings");
        Timeline.Maximum = _duration;
        RefreshBookmarks();
        StartBox.Text = "0";
        EndBox.Text = Seconds(_duration);
        if (Uri.TryCreate(clip.FilePath, UriKind.Absolute, out var sourceUri))
        {
            Preview.Source = sourceUri;
            Preview.Play();
        }
        else
        {
            Feedback.Text = EnglishUi.Choose(_english, "Video yolu açılamadı.", "Could not open video path.");
        }
        _timer.Tick += (_, _) =>
        {
            if (!_mediaReady || Timeline.IsMouseCaptureWithin)
                return;
            _updating = true;
            var currentPos = Preview.Position.TotalSeconds;
            if (_playing && _cuts.Count > 0 && ClipTimeline.NextPlaybackPosition(currentPos, _cuts) is { } skipTo)
            {
                if (_previewEnd is { } limitEnd && skipTo >= limitEnd)
                {
                    SetPlaying(false);
                    Preview.Position = TimeSpan.FromSeconds(limitEnd);
                }
                else if (skipTo >= _duration - 0.05)
                {
                    SetPlaying(false);
                    Preview.Position = TimeSpan.FromSeconds(_duration);
                }
                else
                {
                    Preview.Position = TimeSpan.FromSeconds(skipTo);
                    currentPos = skipTo;
                }
            }
            if (_playing && _previewEnd is { } end && currentPos >= end)
            {
                SetPlaying(false);
                Preview.Position = TimeSpan.FromSeconds(end);
            }
            Timeline.Value = Preview.Position.TotalSeconds;
            PositionText.Text = FormatPosition(Timeline.Value);
            _updating = false;
        };
        _timer.Start();
        Loaded += (_, _) =>
        {
            if (ChromeGlass.ActiveStyleProfile == GlassStyleProfile.AppleLiquidGlass && !ChromeGlass.ReduceTransparency)
            {
                // Supply a subtle warm obsidian-coffee tone underneath the edit bar.
                // Boundary: WPF MediaElement video frames are never captured into ChromeGlass
                // (avoids CPU readback and duplicate decoders). Only this static layer is sampled.
                if (!SystemParameters.HighContrast)
                {
                    var ribbon = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0.9), EndPoint = new Point(1, 0.64)
                    };
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(10, 8, 7), 0));
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(68, 46, 28), 0.17));
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(16, 12, 10), 0.29));
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(22, 17, 14), 0.64));
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(58, 39, 24), 0.76));
                    ribbon.GradientStops.Add(new GradientStop(Color.FromRgb(7, 6, 5), 1));
                    ribbon.Freeze();
                    EditorBackdrop.Background = ribbon;
                    // Never capture the media surface as a glass backdrop.
                    if (!MotionCraft.CaptureActive) EditGlass.Visibility = Visibility.Visible;
                }
                var session = AppleLiquidGlassSession.GetOrCreate(EditorBackdrop);
                session.SetRenderMode(MotionCraft.CaptureActive ? AppleGlassRenderMode.Stopped : AppleGlassRenderMode.Interactive);
                if (session.RenderMode == AppleGlassRenderMode.Interactive)
                    session.EnsureBackdrop();
                _editorMergeHost ??= new LiquidGlassMergeHost(
                    EditorMetaballCanvas,
                    EditorBackdrop,
                    LiquidGlassMergeHost.MergeClusterKind.TriadMetaball,
                    legacyPathsToHide: [EditorMetaballShadow, EditorMetaballBody, EditorMetaballGloss],
                    interactiveButtons: [PreviewRangeButton, PlayButton, AddBookmarkButton],
                    padDip: 12.0);
                _editorMergeHost.SyncStyle();
            }
        };
        Closed += (_, _) =>
        {
            _editorMergeHost?.Dispose();
            _editorMergeHost = null;
            AppleLiquidGlassSession.DisposeFor(EditorBackdrop);
        };
    }

    private LiquidGlassMergeHost? _editorMergeHost;

    private string TimeUnit => _english ? "s" : "sn";
    private string FormatPosition(double seconds) => $"{Seconds(seconds)} {TimeUnit}";

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        WindowBackdrop.Apply(this, enableSystemBackdrop: false);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _windowSource = source;
            source.AddHook(PlayCaptionSound);
        }
    }

    private void Minimize_Click(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs args) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs args) => Close();

    private void Editor_KeyDown(object sender, KeyEventArgs args)
    {
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem ||
            (Keyboard.FocusedElement is Slider && !Timeline.IsKeyboardFocusWithin) ||
            (args.Key == Key.Space && Keyboard.FocusedElement is Button or CheckBox))
            return;
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (args.Key)
        {
            case Key.Space when _mediaReady:
                SetPlaying(!_playing);
                args.Handled = true;
                break;
            case Key.Left when _mediaReady:
                StepBy(shift ? -1.0 : -_timing.FrameSeconds);
                args.Handled = true;
                break;
            case Key.Right when _mediaReady:
                StepBy(shift ? 1.0 : _timing.FrameSeconds);
                args.Handled = true;
                break;
            case Key.OemOpenBrackets:
            case Key.I:
                StartBox.Text = Seconds(Timeline.Value);
                args.Handled = true;
                break;
            case Key.OemCloseBrackets:
            case Key.O:
                EndBox.Text = Seconds(Timeline.Value);
                args.Handled = true;
                break;
            case Key.B:
                AddBookmark_Click(this, new RoutedEventArgs());
                args.Handled = true;
                break;
            case Key.X:
                CutOut_Click(this, new RoutedEventArgs());
                args.Handled = true;
                break;
        }
    }

    private void PreviewSpeed_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (sender is ComboBox { SelectedItem: ComboBoxItem { Tag: string rate } })
            Preview.SpeedRatio = double.Parse(rate, CultureInfo.InvariantCulture);
    }


    private void StepBy(double deltaSeconds)
    {
        if (!_mediaReady || _duration <= 0)
            return;
        if (_playing)
            SetPlaying(false);
        var next = Math.Clamp(Timeline.Value + deltaSeconds, 0, _duration);
        Timeline.Value = next;
        Preview.Position = TimeSpan.FromSeconds(next);
        PositionText.Text = FormatPosition(next);
    }

    private static IntPtr PlayCaptionSound(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int systemCommand = 0x0112;
        if (message != systemCommand)
            return IntPtr.Zero;
        var cue = (wParam.ToInt64() & 0xfff0) switch
        {
            0xf020 => "editor/minimize",
            0xf030 => "editor/maximize",
            0xf060 => "editor/close",
            0xf120 => "editor/restore",
            _ => null
        };
        if (cue is not null)
            UiSounds.Play(cue);
        return IntPtr.Zero;
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);
    private async void Preview_Opened(object sender, RoutedEventArgs args)
    {
        _mediaReady = true;
        Preview.Pause();
        if (_duration <= 0 && Preview.NaturalDuration.HasTimeSpan)
        {
            _duration = Preview.NaturalDuration.TimeSpan.TotalSeconds;
            Timeline.Maximum = _duration;
            EndBox.Text = Seconds(_duration);
            DrawBookmarkRail();
        }
        PlayButton.IsEnabled = PreviewRangeButton.IsEnabled = true;
        _mediaOpenedTcs.TrySetResult(true);
        _ = LoadWaveformAsync();
        var step = await Task.Run(() => Mp4FrameTiming.Read(_clip.FilePath));
        if (!_mediaReady)
            return;
        _timing = step ?? _timing;
        FrameButton.IsEnabled = _export is null;
        if (_pendingInitialExport)
        {
            _pendingInitialExport = false;
            await ExportAsync(discord: true);
        }
    }

    private async Task LoadWaveformAsync()
    {
        if (!File.Exists(Ffmpeg) || _duration <= 0)
            return;
        _waveformCts?.Cancel();
        _waveformCts?.Dispose();
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        _waveformCts = cts;
        try
        {
            var data = await Task.Run(() => AudioWaveform.ExtractAsync(Ffmpeg, _clip.FilePath, 220, token, 0, _duration), token);
            if (token.IsCancellationRequested || _waveformCts != cts || !_mediaReady || data is null || data.Peaks.Length == 0)
                return;
            _waveform = data;
            WaveformCanvas.Visibility = Visibility.Visible;
            DrawWaveform();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Trace.WriteLine("Waveform load skipped: " + error.Message);
        }
    }

    private void WaveformCanvas_Resized(object sender, SizeChangedEventArgs args) => DrawWaveform();

    private void DrawWaveform()
    {
        WaveformCanvas.Children.Clear();
        if (_waveform is not { Peaks.Length: > 0 } data || _duration <= 0 || WaveformCanvas.ActualWidth <= 4)
            return;

        var width = WaveformCanvas.ActualWidth;
        var height = WaveformCanvas.ActualHeight > 0 ? WaveformCanvas.ActualHeight : 22.0;
        var barStep = width / data.Peaks.Length;
        var barWidth = Math.Max(1.2, barStep * 0.68);
        var normalBrush = new SolidColorBrush(Color.FromArgb(0x68, 0xD4, 0xDC, 0xE8));
        var cutBrush = new SolidColorBrush(Color.FromArgb(0x64, 0xF8, 0x71, 0x71));
        var cutFill = new SolidColorBrush(Color.FromArgb(0x28, 0xEF, 0x44, 0x44));
        normalBrush.Freeze();
        cutBrush.Freeze();
        cutFill.Freeze();

        foreach (var cut in _cuts)
        {
            var left = Math.Clamp(cut.Start / _duration * width, 0, width);
            var right = Math.Clamp(cut.End / _duration * width, left, width);
            var span = new System.Windows.Shapes.Rectangle
            {
                Width = Math.Max(2, right - left),
                Height = height,
                Fill = cutFill,
                RadiusX = 3,
                RadiusY = 3
            };
            Canvas.SetLeft(span, left);
            Canvas.SetTop(span, 0);
            WaveformCanvas.Children.Add(span);
        }

        for (var i = 0; i < data.Peaks.Length; i++)
        {
            var time = (i + 0.5) / data.Peaks.Length * _duration;
            var inCut = _cuts.Any(c => time >= c.Start && time <= c.End);
            var barH = Math.Max(2.0, data.Peaks[i] * (height - 2.0));
            var bar = new System.Windows.Shapes.Rectangle
            {
                Width = barWidth,
                Height = barH,
                Fill = inCut ? cutBrush : normalBrush,
                RadiusX = 0.8,
                RadiusY = 0.8
            };
            Canvas.SetLeft(bar, i * barStep);
            Canvas.SetTop(bar, height - barH);
            WaveformCanvas.Children.Add(bar);
        }
    }

    private void CutOut_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null || _duration <= 0 || !TryReadRange(out var start, out var end))
            return;
        if (_cuts.Count >= ClipTimeline.MaxCuts)
        {
            Feedback.Text = EnglishUi.Choose(_english, $"En fazla {ClipTimeline.MaxCuts} kesim aralığı eklenebilir.", $"Up to {ClipTimeline.MaxCuts} cut ranges are supported.");
            return;
        }

        var candidate = new List<TimeSegment>(_cuts) { new(start, end) };
        var kept = ClipTimeline.KeptSegments(0, _duration, candidate);
        var keptTotal = ClipTimeline.TotalDuration(kept);
        if (keptTotal < ClipTimeline.MinimumKeptTotalSeconds)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Kesim sonrası en az 0,25 saniye video kalmalıdır.", "At least 0.25 seconds of video must remain after cuts.");
            return;
        }

        _cuts.Clear();
        _cuts.AddRange(ClipTimeline.NormalizeCuts(0, _duration, candidate));
        StartBox.Text = "0";
        EndBox.Text = Seconds(_duration);
        ClearCutsButton.Visibility = Visibility.Visible;
        DrawBookmarkRail();
        DrawWaveform();
        Feedback.Text = EnglishUi.Choose(_english,
            $"{_cuts.Count} kesim eklendi · Kalan süre: {Seconds(keptTotal)} sn",
            $"{_cuts.Count} cut(s) added · Kept duration: {Seconds(keptTotal)} s");
    }

    private void ClearCuts_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null || _cuts.Count == 0)
            return;
        _cuts.Clear();
        ClearCutsButton.Visibility = Visibility.Collapsed;
        DrawBookmarkRail();
        DrawWaveform();
        Feedback.Text = EnglishUi.Choose(_english, "Kesimler temizlendi.", "Cuts cleared.");
    }

    private void Preview_Failed(object sender, ExceptionRoutedEventArgs args)
    {
        _mediaReady = false;
        _mediaOpenedTcs.TrySetResult(false);
        FrameButton.IsEnabled = PlayButton.IsEnabled = PreviewRangeButton.IsEnabled = false;
        Feedback.Text = EnglishUi.Choose(_english, "Windows bu videonun önizlemesini açamadı. Saniyeleri girerek dışa aktarmayı deneyebilirsiniz.", "Windows could not preview this video. Enter the time range to try exporting.");
    }

    private void Preview_Ended(object sender, RoutedEventArgs args)
    {
        SetPlaying(false);
        Preview.Position = TimeSpan.Zero;
    }

    private void Play_Click(object sender, RoutedEventArgs args) => SetPlaying(!_playing);

    private void PreviewRange_Click(object sender, RoutedEventArgs args)
    {
        if (!_mediaReady || !TryReadRange(out var start, out var end))
            return;
        Preview.Position = TimeSpan.FromSeconds(start);
        _previewEnd = end;
        SetPlaying(true);
    }

    private void SetPlaying(bool playing)
    {
        _playing = playing;
        if (playing)
            Preview.Play();
        else
        {
            _previewEnd = null;
            Preview.Pause();
        }
        PlayButton.Content = playing ? EnglishUi.Choose(_english, "Duraklat", "Pause") : EnglishUi.Choose(_english, "Oynat", "Play");
        MotionCraft.AnimateIconSwap(PlayButton);
    }

    private void Timeline_Changed(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_updating)
            return;
        PositionText.Text = FormatPosition(args.NewValue);
        if (_mediaReady)
            Preview.Position = TimeSpan.FromSeconds(args.NewValue);
    }

    private void AddBookmark_Click(object sender, RoutedEventArgs args)
    {
        if (_duration <= 0 || _bookmarks.Length >= 100)
            return;
        var at = Math.Round(Timeline.Value, 2);
        if (!_bookmarks.Any(value => Math.Abs(value - at) < 0.05))
            StoreBookmarks([.. _bookmarks.Append(at).Order()]);
    }

    private void RemoveBookmark_Click(object sender, RoutedEventArgs args)
    {
        if ((BookmarkChoice.SelectedIndex - 1) is var index && index >= 0 && index < _bookmarks.Length)
            StoreBookmarks([.. _bookmarks.Where((_, item) => item != index)]);
    }

    private bool StoreBookmarks(double[] bookmarks)
    {
        try
        {
            _storeBookmarks(bookmarks);
            _bookmarks = bookmarks;
            _cues = _cues.Where(c => bookmarks.Contains(c.Time)).ToArray();
            _lastScanAdds = _lastScanAdds.Intersect(bookmarks).ToArray();
            if (_lastScanAdds.Length == 0) UndoScan.Visibility = Visibility.Collapsed;
            RefreshBookmarks();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Yer imleri kaydedilemedi.", "Could not save bookmarks.");
            return false;
        }
    }

    private string MarkerText(double time)
    {
        var cue = _cues.FirstOrDefault(c => c.Time == time);
        if (cue is null) return FormatPosition(time);
        string label = cue.Clutch ? "CLUTCH" : cue.Ace ? (_english ? "ACE" : "BELA") : "";
        if (cue.Kills > 0) label += (cue.Ace || cue.Clutch ? " · " : "") + (cue.Kills == 1 ? "Kill" : $"{cue.Kills}K");
        if (cue.Headshot) label += " · HS?";
        return $"{label} · {FormatPosition(time)}";
    }

    private void RefreshBookmarks()
    {
        BookmarkTools.Visibility = _bookmarks.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        _refreshingBookmarks = true;
        var label = EnglishUi.Choose(_english, "İşaretler", "Markers");
        BookmarkChoice.ItemsSource = _bookmarks.Select(MarkerText).Prepend($"{label} · {_bookmarks.Length}").ToArray();
        BookmarkChoice.SelectedIndex = 0;
        DeleteBookmark.Visibility = Visibility.Collapsed;
        _refreshingBookmarks = false;
        DrawBookmarkRail();
    }

    private void Bookmark_Changed(object sender, SelectionChangedEventArgs args)
    {
        DeleteBookmark.Visibility = BookmarkChoice.SelectedIndex > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (!_refreshingBookmarks && (BookmarkChoice.SelectedIndex - 1) is var index && index >= 0 && index < _bookmarks.Length)
            Timeline.Value = _bookmarks[index];
    }

    private void BookmarkRail_Resized(object sender, SizeChangedEventArgs args)
    {
        if (_bookmarks is not null)
            DrawBookmarkRail();
    }

    private void DrawBookmarkRail()
    {
        BookmarkRail.Children.Clear();
        double railHeight = _cues.Length > 0 ? 16 : 7;
        var lanes = new List<double>();
        if (_duration <= 0) BookmarkRail.Height = railHeight;
        if (_duration <= 0)
            return;
        List<System.Windows.Shapes.Rectangle>? cutSpans = null;
        if (_cuts.Count > 0 && BookmarkRail.ActualWidth > 0)
        {
            cutSpans = new List<System.Windows.Shapes.Rectangle>(_cuts.Count);
            var cutBrush = new SolidColorBrush(Color.FromArgb(0x78, 0xEF, 0x44, 0x44));
            cutBrush.Freeze();
            foreach (var cut in _cuts)
            {
                var left = Math.Clamp(cut.Start / _duration * BookmarkRail.ActualWidth, 0, BookmarkRail.ActualWidth);
                var right = Math.Clamp(cut.End / _duration * BookmarkRail.ActualWidth, left, BookmarkRail.ActualWidth);
                var span = new System.Windows.Shapes.Rectangle
                {
                    Width = Math.Max(3, right - left),
                    Height = railHeight,
                    Fill = cutBrush,
                    RadiusX = 2,
                    RadiusY = 2,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(span, left);
                cutSpans.Add(span);
                BookmarkRail.Children.Add(span);
            }
        }
        var bookmarkBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.White;
        foreach (var time in _bookmarks)
        {
            var cue = _cues.FirstOrDefault(c => c.Time == time);
            string? symbol = cue is null ? null : cue.Clutch ? "CLUTCH" : cue.Ace ? (_english ? "ACE" : "BELA") : cue.Kills > 1 ? $"{cue.Kills}K" : cue.Headshot ? "HS?" : "◆";
            var mark = new Button { Width = cue is null ? 3.5 : cue.Clutch ? 52 : cue.Ace ? 36 : cue.Headshot ? 25 : 19, Height = cue is null ? 7 : 16,
                Padding = new Thickness(0), Background = cue is null ? bookmarkBrush : Brushes.Transparent,
                Content = symbol, FontSize = 10, FontWeight = FontWeights.Bold,
                Foreground = cue is { Ace: true } or { Clutch: true } ? Brushes.Gold : Brushes.Turquoise,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0), MinHeight = 7,
                ToolTip = MarkerText(time), Focusable = false };
            System.Windows.Automation.AutomationProperties.SetName(mark, MarkerText(time));
            if (cue is not null)
            {
                mark.Template = (ControlTemplate)BookmarkRail.FindResource("KillMarkerTemplate");
                Panel.SetZIndex(mark, cue.Ace || cue.Clutch ? 2 : 1);
            }
            UiSounds.SetCue(mark, "editor/bookmark/" + time.ToString("R", CultureInfo.InvariantCulture));
            mark.Click += (_, _) => Timeline.Value = time;
            double left = Math.Clamp(time / _duration * BookmarkRail.ActualWidth - mark.Width / 2, 0, Math.Max(0, BookmarkRail.ActualWidth - mark.Width));
            Canvas.SetLeft(mark, left);
            if (cue is not null && BookmarkRail.ActualWidth > 0)
            {
                int lane = lanes.FindIndex(right => right <= left);
                if (lane < 0 && lanes.Count < 3) { lane = lanes.Count; lanes.Add(0); }
                if (lane < 0) lane = 2;
                lanes[lane] = left + mark.Width + 1;
                Canvas.SetTop(mark, 16.0 * lane);
                railHeight = Math.Max(railHeight, 16.0 * (lane + 1));
            }
            BookmarkRail.Children.Add(mark);
        }
        if (cutSpans is not null)
        {
            foreach (var span in cutSpans)
                span.Height = railHeight;
        }
        BookmarkRail.Height = railHeight;
    }

    private void SetStart_Click(object sender, RoutedEventArgs args) => StartBox.Text = Seconds(Timeline.Value);
    private void SetEnd_Click(object sender, RoutedEventArgs args) => EndBox.Text = Seconds(Timeline.Value);
    private void OpenCopy_Click(object sender, RoutedEventArgs args)
    {
        if (_lastExportPath is null)
            return;
        try { using var shell = Process.Start(new ProcessStartInfo(_lastExportPath) { UseShellExecute = true }); }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Dosya açılamadı. ", "Could not open file. ") + error.Message;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs args) => _export?.Cancel();
    private async void Discord_Click(object sender, RoutedEventArgs args) => await ExportAsync(discord: true);
    private async void Save_Click(object sender, RoutedEventArgs args) => await ExportAsync(discord: false);

    private async void SendDiscord_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null || !TryReadRange(out _, out _))
            return;
        var dialog = new DiscordShareDialog(_english, _dataRoot) { Owner = this };
        if (dialog.ShowDialog() == true)
            await ExportAsync(discord: true, webhook: dialog.Endpoint, openDiscord: dialog.Endpoint is null);
    }

    private void OpenDiscordMessage_Click(object sender, RoutedEventArgs args)
    {
        if (_discordMessage is not null)
            OpenDiscord(_discordMessage);
    }

    private void OpenDiscord(Uri url)
    {
        if (url.Scheme != Uri.UriSchemeHttps || !string.Equals(url.Host, "discord.com", StringComparison.OrdinalIgnoreCase))
            return;
        try { using var shell = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Sohbet bağlantısı açılamadı.", "Chat link could not be opened.");
        }
    }

    internal string? SavedPath { get; private set; }
    internal Guid SavedId { get; private set; }
    internal bool ReplaceRequested { get; private set; }
    internal double[] SavedBookmarks { get; private set; } = [];

    private bool TryReadRange(out double start, out double end)
    {
        if (!ClipRange.TryRead(StartBox.Text, EndBox.Text, _duration, out start, out end))
        {
            Feedback.Text = EnglishUi.Choose(_english, "Klip içinde en az 0,25 saniyelik geçerli bir aralık seçin.", "Select at least 0.25 seconds within the clip.");
            MotionCraft.ShakeError(StartBox);
            MotionCraft.ShakeError(EndBox);
            return false;
        }

        return true;
    }

    internal void PrepareDiscordOnOpen() => ContentRendered += PrepareInitialExport;

    private async void PrepareInitialExport(object? sender, EventArgs args)
    {
        ContentRendered -= PrepareInitialExport;
        if (_duration <= 0)
        {
            _pendingInitialExport = true;
            return;
        }
        await ExportAsync(discord: true);
    }

    private static async Task<bool> TrySetClipboardFileAsync(string path)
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

    private void SetExportState(CancellationTokenSource? cancellation)
    {
        _export = cancellation;
        var idle = cancellation is null;
        FrameButton.IsEnabled = idle && _mediaReady;
        GifButton.IsEnabled = SendDiscordButton.IsEnabled = DiscordButton.IsEnabled = SaveButton.IsEnabled = idle;
        ScanOptions.IsEnabled = OutputOptions.IsEnabled = ExportSizeChoice.IsEnabled = idle;
        ExportPanel.IsEnabled = MoreExport.IsEnabled = idle;
        ReplaceOriginal.IsEnabled = idle && _clip.CanReplaceLocal;
        CancelButton.Visibility = idle ? Visibility.Collapsed : Visibility.Visible;
        if (idle)
            ExportProgress.Visibility = Visibility.Collapsed;
        else if (_mediaReady)
            SetPlaying(false);
    }

    private IProgress<double> StartProgress(CancellationTokenSource cancellation)
    {
        ExportProgress.Value = 0;
        ExportProgress.Visibility = Visibility.Visible;
        return new Progress<double>(fraction =>
        {
            if (_export == cancellation)
                ExportProgress.Value = fraction * 100;
        });
    }

    private readonly List<double> _suggestions = [];
    private double[] _lastScanAdds = [];

    private void Track_Click(object sender, RoutedEventArgs args)
    {
        MainGain.IsEnabled = MainMute.IsChecked != true;
        MicGain.IsEnabled = MicMute.IsChecked != true;
    }

    private (ExportMix Mix, bool Mic, bool Silent) AudioPlan()
    {
        int main = MainMute.IsChecked == true ? 0 : (int)MainGain.Value;
        bool mic = _clip.SeparateMicrophone && MicMute.IsChecked != true && MicGain.Value > 0;
        return (new ExportMix((VideoLayout)LayoutChoice.SelectedIndex, main, (int)MicGain.Value), mic, main == 0 && !mic);
    }

    private void MoreExport_Click(object sender, RoutedEventArgs args)
    {
        if (ScanOptions.Visibility == Visibility.Visible) Feedback.Text = "";
        ScanOptions.Visibility = Visibility.Collapsed;
        ExportPanel.Visibility = ExportPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    private void FindKills_Click(object sender, RoutedEventArgs args)
    {
        ExportPanel.Visibility = Visibility.Collapsed;
        ScanOptions.Visibility = ScanOptions.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        Feedback.Text = "";
    }

    internal void VerifyCompactEditor()
    {
        if (BookmarkTools.Visibility != Visibility.Collapsed || !string.IsNullOrEmpty(Feedback.Text) ||
            CancelButton.Visibility != Visibility.Collapsed || ScanOptions.Visibility != Visibility.Collapsed ||
            ExportPanel.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Unexpected editor clutter.");
        MoreExport_Click(this, new RoutedEventArgs());
        if (ExportPanel.Visibility != Visibility.Visible) throw new InvalidOperationException("Missing export options.");
    }

    internal void VerifyKillReview()
    {
        var args = new RoutedEventArgs();
        if (CancelButton.Visibility != Visibility.Collapsed || ScanOptions.Visibility != Visibility.Collapsed ||
            ExportPanel.Visibility != Visibility.Collapsed) throw new InvalidOperationException("Editor should open compact.");
        MainMute.IsChecked = true;
        Track_Click(this, args);
        if (!AudioPlan().Mic || AudioPlan().Silent || AudioPlan().Mix.MainPercent != 0)
            throw new InvalidOperationException("Mic-only export failed.");
        MicMute.IsChecked = true;
        if (!AudioPlan().Silent) throw new InvalidOperationException("Silent export failed.");
        MainMute.IsChecked = false;
        if (AudioPlan().Mic || AudioPlan().Silent) throw new InvalidOperationException("Main-only export failed.");
        MicMute.IsChecked = false;
        Track_Click(this, args);
        MoreExport_Click(this, args);
        FindKills_Click(this, args);
        if (ExportPanel.Visibility != Visibility.Collapsed || ScanOptions.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Panels overlap.");
        DetailedScan.IsChecked = true;
        _suggestions.AddRange([0.25, 1.5]);
        ShowSuggestions();
        SkipKill_Click(this, new RoutedEventArgs());
        AcceptKills_Click(this, new RoutedEventArgs());
        if (!_bookmarks.SequenceEqual(new[] { 0.8, 1.5, 2.0 }))
            throw new InvalidOperationException("Review added a skipped marker.");
        UndoScan_Click(this, new RoutedEventArgs());
        _suggestions.AddRange([0.25, 1.5]);
        ShowSuggestions();
    }

    private void ShowSuggestions(int selected = 0)
    {
        ReviewHint.Text = EnglishUi.Choose(_english, "Yanlışları çıkar, kalanları kaydet.", "Skip false matches and save the rest.");
        ReviewHint.Visibility = ReviewPanel.Visibility = _suggestions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Suggestion.ItemsSource = _suggestions.Select((t, i) => $"{i+1}/{_suggestions.Count}  ·  {FormatPosition(t)}").ToArray();
        Suggestion.SelectedIndex = Math.Min(selected, _suggestions.Count - 1);
    }

    private void PreviewKill_Click(object sender, RoutedEventArgs args)
    {
        var index = Suggestion.SelectedIndex;
        if (_export is not null || index < 0) return;
        if (!_mediaReady)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Video önizlemesi hazır değil.", "Video preview is unavailable.");
            return;
        }
        var at = _suggestions[index];
        var start = Math.Max(0, at - 3);
        Timeline.Value = start;
        Preview.Position = TimeSpan.FromSeconds(start);
        _previewEnd = Math.Min(_duration, at + 2);
        SetPlaying(true);
    }

    private void SkipKill_Click(object sender, RoutedEventArgs args)
    {
        var index = Suggestion.SelectedIndex;
        if (index < 0 || _export is not null) return;
        _suggestions.RemoveAt(index);
        ShowSuggestions(index);
        if (_suggestions.Count == 0)
            Feedback.Text = EnglishUi.Choose(_english, "Öneriler temizlendi.", "Suggestions cleared.");
    }

    private void AcceptKills_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null || _suggestions.Count == 0) return;
        var merged = RecordedHud.MergeMarkers(_bookmarks, _suggestions, _duration);
        var added = merged.Except(_bookmarks).ToArray();
        if (added.Length == 0)
        {
            Feedback.Text = EnglishUi.Choose(_english, "İşaretler zaten mevcut veya sınır dolu.", "Already marked or bookmark limit reached.");
            return;
        }
        if (!StoreBookmarks(merged)) return;
        _lastScanAdds = added;
        UndoScan.Visibility = Visibility.Visible;
        _suggestions.Clear();
        ShowSuggestions();
        Feedback.Text = EnglishUi.Choose(_english, $"{added.Length} işaret kaydedildi.", $"Saved {added.Length} bookmarks.");
    }

    private void UndoScan_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null || _lastScanAdds.Length == 0) return;
        if (!StoreBookmarks([.. _bookmarks.Except(_lastScanAdds)])) return;
        _lastScanAdds = [];
        UndoScan.Visibility = Visibility.Collapsed;
        Feedback.Text = EnglishUi.Choose(_english, "Son taramanın işaretleri kaldırıldı.", "Removed the last scan’s bookmarks.");
    }

    private async void ScanVideo_Click(object sender, RoutedEventArgs args)
    {
        if (_export is not null) return;
        var audioSpikes = ScanGame.SelectedIndex == 3;
        string game = ScanGame.SelectedIndex switch { 1 => "CS2", 2 => "LoL", _ => "VALORANT" };
        string name = ScanName.Text.Split('#', 2)[0].Trim();
        if (!audioSpikes && !RecordedHud.CanScan(game, name))
        {
            Feedback.Text = EnglishUi.Choose(_english, "En az 3 harf veya rakam gir.", "Enter at least three letters or digits.");
            return;
        }
        if (_duration <= 0 || _bookmarks.Length >= 100)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Video hazır değil veya 100 işaret sınırına ulaşıldı.", "Video unavailable or 100 bookmarks reached.");
            return;
        }
        double from = 0, until = _duration;
        if (ScanRange.IsChecked == true && !TryReadRange(out from, out until)) return;
        var existing = _bookmarks;
        using var stop = new CancellationTokenSource();
        SetExportState(stop);
        var progress = StartProgress(stop);
        Feedback.Text = audioSpikes
            ? EnglishUi.Choose(_english, "Ses zirveleri yerel olarak taranıyor…", "Scanning audio spikes locally…")
            : EnglishUi.Choose(_english, "Video yerel olarak taranıyor…", "Scanning video locally…");
        try
        {
            List<double> markers;
            if (audioSpikes)
            {
                var sensitivity = DetailedScan.IsChecked == true ? 2.0 : AudioWaveform.DefaultSensitivity;
                var minGap = DetailedScan.IsChecked == true ? 2.5 : AudioWaveform.DefaultMinGapSeconds;
                var cached = _waveform;
                markers = await Task.Run(async () =>
                {
                    progress.Report(0.25);
                    var waveform = cached ?? await AudioWaveform.ExtractAsync(Ffmpeg, _clip.FilePath, 240, stop.Token, 0, _duration);
                    progress.Report(0.8);
                    if (waveform is null)
                        return new List<double>();
                    var detected = AudioWaveform.DetectSpikes(waveform.Peaks, _duration, sensitivity, minGap, from, until);
                    progress.Report(1.0);
                    return detected.Where(at => existing.All(t => Math.Abs(t - at) >= 0.25)).Take(Math.Max(0, 100 - existing.Length)).ToList();
                }, stop.Token);
            }
            else
            {
                var plan = new ScanWindow(from, until, _duration, DetailedScan.IsChecked == true);
                markers = await Task.Run(async () =>
                {
                    var scanner = new RecordedFeed(game, name);
                    var found = new List<double>();
                    long ms = 0;
                    await foreach (var frame in KillSources.FramesAsync(_clip.FilePath, false, stop.Token, plan))
                    {
                        if (await scanner.ObserveAsync(frame, ms) > 0 &&
                            plan.Marker(scanner.EventTime) is double at &&
                            existing.All(t => Math.Abs(t - at) >= 0.25) && !found.Contains(at))
                            found.Add(at);
                        ms += 1000 / plan.Fps;
                        progress.Report(Math.Min(1, ms / (plan.Length * 1000)));
                        if (found.Count + existing.Length >= 100) break;
                    }
                    return found;
                }, stop.Token);
            }
            stop.Token.ThrowIfCancellationRequested();
            _suggestions.Clear();
            _suggestions.AddRange(markers);
            ShowSuggestions();
            Feedback.Text = markers.Count > 0 ? ""
                : audioSpikes
                    ? EnglishUi.Choose(_english, "Belirgin ses zirvesi bulunamadı.", "No prominent audio spikes found.")
                    : EnglishUi.Choose(_english, "Yeni kill işareti bulunamadı.", "No new kill bookmarks found.");
        }
        catch (Exception ex)
        {
            Feedback.Text = stop.IsCancellationRequested
                ? EnglishUi.Choose(_english, "Tarama iptal edildi.", "Scan cancelled.")
                : ex is NotSupportedException
                    ? EnglishUi.Choose(_english, "Windows OCR dili bulunamadı.", "Install a Windows OCR language.")
                    : EnglishUi.Choose(_english, "Yerel MP4 taranamadı.", "Could not scan the local MP4.");
        }
        finally { SetExportState(null); }
    }

    private async void Frame_Click(object sender, RoutedEventArgs args) => await SaveImageAsync(gif: false);
    private async void Gif_Click(object sender, RoutedEventArgs args) => await SaveImageAsync(gif: true);

    private async Task SaveImageAsync(bool gif)
    {
        if (_export is not null || (!gif && !_mediaReady))
            return;

        var start = gif ? 0 : _timing.FrameStart(Preview.Position.TotalSeconds);
        var end = 0d;
        if (gif && !TryReadRange(out start, out end))
            return;
        if (gif && end - start > ImageExport.MaxGifSeconds)
        {
            Feedback.Text = EnglishUi.Choose(_english, $"GIF için en fazla {ImageExport.MaxGifSeconds} saniye seçin.",
                $"Select up to {ImageExport.MaxGifSeconds} seconds for a GIF.");
            return;
        }

        using var cancellation = new CancellationTokenSource();
        SetExportState(cancellation);
        var format = gif ? "GIF" : "PNG";
        try
        {
            var destination = Path.Combine(_folder, $"RollClip-{Guid.NewGuid():N}.{format.ToLowerInvariant()}");
            Feedback.Text = EnglishUi.Choose(_english, $"{format} hazırlanıyor…", $"Preparing {format}…");
            if (gif)
                await ImageExport.SaveGifAsync(Ffmpeg, _clip.FilePath, destination, start, end, cancellation.Token, StartProgress(cancellation));
            else
                await ImageExport.SaveFrameAsync(Ffmpeg, _clip.FilePath, destination, start, cancellation.Token);

            _lastExportPath = destination;
            OpenCopyButton.IsEnabled = true;
            OpenCopyButton.Visibility = Visibility.Visible;
            Feedback.Text = await TrySetClipboardFileAsync(destination)
                ? EnglishUi.Choose(_english, $"{format} kaydedildi ve panoya kopyalandı.", $"{format} saved and copied to the clipboard.")
                : EnglishUi.Choose(_english, $"{format} kaydedildi ancak panoya kopyalanamadı.", $"{format} saved but could not be copied.");
        }
        catch (OperationCanceledException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Dışa aktarma iptal edildi.", "Export cancelled.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
        {
            Feedback.Text = EnglishUi.Choose(_english, $"{format} kaydedilemedi. ", $"Could not save {format}. ") + error.Message;
        }
        finally { SetExportState(null); }
    }

    private void VideoArea_Changed(object sender, SizeChangedEventArgs args) => UpdateViewport();

    private void UpdateViewport()
    {
        if (Preview is null || LayoutChoice is null) return;
        var portrait = LayoutChoice.SelectedIndex > 0;
        Preview.Width = portrait ? Math.Min(VideoArea.ActualWidth, VideoArea.ActualHeight * 9 / 16) : double.NaN;
        Preview.Height = portrait ? Preview.Width * 16 / 9 : double.NaN;
        Preview.Stretch = LayoutChoice.SelectedIndex == 1 ? Stretch.UniformToFill : Stretch.Uniform;
        Preview.ClipToBounds = true;
    }

    private async void Phone_Click(object sender, RoutedEventArgs args) => await ExportAsync(true, phone: true);

    private async void Replace_Click(object sender, RoutedEventArgs args) => await ExportAsync(false, replace: true);

    private async Task ExportAsync(bool discord, Uri? webhook = null, bool openDiscord = false, bool phone = false, bool replace = false)
    {
        if (_export is not null)
            return;
        if (!TryReadRange(out var start, out var end))
            return;
        if (replace && (discord || !_clip.CanReplaceLocal)) return;
        if (replace && MessageBox.Show(this,
                EnglishUi.Choose(_english, "Yerel orijinal bu düzenlemeyle değiştirilsin mi?", "Replace the local original with this edit?"),
                "RollClip", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        using var cancellation = new CancellationTokenSource();
        SetExportState(cancellation);
        var id = Guid.NewGuid();
        try
        {
            var source = new FileInfo(_clip.FilePath);
            var selectedPreset = (ExportSizeChoice.SelectedItem as ComboBoxItem)?.Tag as long? ?? ClipExport.DiscordBytes;
            var limit = ClipExport.ShareLimit(selectedPreset, webhook is not null);
            var sizeConstrained = discord && limit.HasValue;
            var (mix, includeMic, silent) = AudioPlan();
            var activeCuts = ClipTimeline.NormalizeCuts(start, end, _cuts);
            var hasCuts = activeCuts.Count > 0;
            var keptSegments = ClipTimeline.KeptSegments(start, end, activeCuts);
            var copy = !hasCuts && mix == ExportMix.Original && discord && start == 0 && Math.Abs(end - _duration) < 0.001 &&
                !_clip.SeparateMicrophone && !silent && (limit is null || source.Length <= limit.Value);
            var filePrefix = discord
                ? EnglishUi.Choose(_english, "Paylaşım", "Share")
                : EnglishUi.Choose(_english, "Kırpılmış klip", "Trimmed clip");
            var destination = copy ? source.FullName : Path.Combine(_folder, $"{filePrefix}-{id:N}.mp4");
            if (!copy)
            {
                Feedback.Text = EnglishUi.Choose(_english, "Video hazırlanıyor…", "Preparing video…");
                Directory.CreateDirectory(_folder);
                var progress = StartProgress(cancellation);
                await ClipExport.CreateAsync(Ffmpeg, _clip.FilePath, destination, start, end,
                    sizeConstrained, includeMic, silent, cancellation.Token,
                    maxBytes: limit, progress: progress, copyWholeClip: true, mix: mix,
                    encoders: ClipExport.HardwareFallbackEncoders, cuts: hasCuts ? activeCuts : null);
            }
            if (discord)
            {
                _lastExportPath = destination;
                OpenCopyButton.IsEnabled = true;
                OpenCopyButton.Visibility = Visibility.Visible;
                if (phone)
                {
                    ExportProgress.Visibility = Visibility.Collapsed;
                    try
                    {
                        var window = new PhoneWindow(destination, _english) { Owner = this };
                        try { window.ShowDialog(); }
                        finally { await window.StopAsync(); }
                        Feedback.Text = EnglishUi.Choose(_english, "Telefon paylaşımı kapatıldı.", "Phone sharing stopped.");
                    }
                    catch (Exception error)
                    {
                        Feedback.Text = EnglishUi.Choose(_english, "Paylaşım hatası. ", "Sharing error. ") + error.Message;
                    }
                }
                else if (webhook is not null)
                {
                    _discordMessage = null;
                    OpenDiscordMessage.Visibility = Visibility.Collapsed;
                    ExportProgress.Visibility = Visibility.Collapsed;
                    Feedback.Text = EnglishUi.Choose(_english, "Kanala yükleniyor…", "Uploading to channel…");
                    await using var video = File.OpenRead(destination);
                    _discordMessage = await DiscordWebhook.SendAsync(DiscordClient, webhook, video, cancellation.Token);
                    OpenDiscordMessage.Visibility = Visibility.Visible;
                    Feedback.Text = EnglishUi.Choose(_english, "Klip kanala gönderildi.", "Clip sent to the channel.");
                    MotionCraft.LaunchConfetti(SendDiscordButton, EditorFxCanvas);
                }
                else
                {
                    var copied = await TrySetClipboardFileAsync(destination);
                    Feedback.Text = copied
                        ? EnglishUi.Choose(_english, "Dosya panoda. Ctrl+V ile ekleyebilirsiniz.", "File copied. Press Ctrl+V to attach it.")
                        : EnglishUi.Choose(_english, "Dosya hazır ancak panoya kopyalanamadı.", "File is ready, but could not be copied to the clipboard.");
                    if (copied && openDiscord)
                        OpenDiscord(DiscordHome);
                }
            }
            else
            {
                ReplaceRequested = replace;
                SavedPath = destination;
                SavedId = id;
                SavedCues = ClipTimeline.MapCues(_cues, keptSegments);
                SavedBookmarks = ClipTimeline.MapBookmarks(_bookmarks, keptSegments);
                Feedback.Text = EnglishUi.Choose(_english, "Kırpılmış kopya kaydedildi.", "Trimmed copy saved.");
            }
        }
        catch (OperationCanceledException) when (webhook is not null)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Gönderim doğrulanamadı. Tekrar denemeden önce kanalı kontrol et.", "Delivery was not confirmed. Check the channel before retrying.");
        }
        catch (OperationCanceledException) { Feedback.Text = EnglishUi.Choose(_english, "Dışa aktarma iptal edildi.", "Export cancelled."); }
        catch (Exception error) when (error is HttpRequestException or JsonException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Kanal gönderimi doğrulanamadı. Tekrar denemeden önce kanalı kontrol et.", "Channel delivery could not be confirmed. Check the channel before retrying.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException or ArgumentException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Klip hazırlanamadı. ", "Could not prepare clip. ") + error.Message;
        }
        finally
        {
            SetExportState(null);
        }
        if (SavedPath is not null)
            DialogResult = true;
    }

    protected override void OnClosing(CancelEventArgs args)
    {
        if (_export is not null)
        {
            _export.Cancel();
            args.Cancel = true;
        }
        base.OnClosing(args);
    }

    protected override void OnClosed(EventArgs args)
    {
        _mediaReady = false;
        _timer.Stop();
        _waveformCts?.Cancel();
        _waveformCts?.Dispose();
        _waveformCts = null;
        _windowSource?.RemoveHook(PlayCaptionSound);
        _windowSource = null;
        Preview.Close();
        base.OnClosed(args);
    }
}
