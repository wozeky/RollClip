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
    private const double FrameStepSeconds = 1.0 / 60.0;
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
    private string? _discordPath;
    private Uri? _discordMessage;
    private static readonly Uri DiscordHome = new("https://discord.com/channels/@me");
    private static readonly HttpClient DiscordClient = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromMinutes(3)
    };
    private readonly Action<double[]> _storeBookmarks;
    private readonly bool _english;
    private double[] _bookmarks;
    private bool _refreshingBookmarks;

    internal ClipEditor(Clip clip, string folder, string dataRoot, bool english, Action<double[]> storeBookmarks)
    {
        InitializeComponent();
        _clip = clip;
        ReplaceOriginal.IsEnabled = clip.CanReplaceLocal;
        _folder = folder;
        _dataRoot = dataRoot;
        _english = english;
        _storeBookmarks = storeBookmarks;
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
        IncludeMic.Visibility = clip.SeparateMicrophone ? Visibility.Visible : Visibility.Collapsed;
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
            if (_playing && _previewEnd is { } end && Preview.Position.TotalSeconds >= end)
            {
                SetPlaying(false);
                Preview.Position = TimeSpan.FromSeconds(end);
            }
            Timeline.Value = Preview.Position.TotalSeconds;
            PositionText.Text = FormatPosition(Timeline.Value);
            _updating = false;
        };
        _timer.Start();
    }

    private string TimeUnit => _english ? "s" : "sn";
    private string FormatPosition(double seconds) => $"{Seconds(seconds)} {TimeUnit}";

    protected override void OnSourceInitialized(EventArgs args)
    {
        base.OnSourceInitialized(args);
        WindowBackdrop.Apply(this, enableSystemBackdrop: false);
        if (PresentationSource.FromVisual(this) is HwndSource source)
            source.AddHook(PlayCaptionSound);
    }

    private void Minimize_Click(object sender, RoutedEventArgs args) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs args) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs args) => Close();

    private void Editor_KeyDown(object sender, KeyEventArgs args)
    {
        if (Keyboard.FocusedElement is TextBox)
            return;
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        switch (args.Key)
        {
            case Key.Space when _mediaReady:
                SetPlaying(!_playing);
                args.Handled = true;
                break;
            case Key.Left when _mediaReady:
                StepBy(shift ? -1.0 : -FrameStepSeconds);
                args.Handled = true;
                break;
            case Key.Right when _mediaReady:
                StepBy(shift ? 1.0 : FrameStepSeconds);
                args.Handled = true;
                break;
            case Key.I:
                StartBox.Text = Seconds(Timeline.Value);
                args.Handled = true;
                break;
            case Key.O:
                EndBox.Text = Seconds(Timeline.Value);
                args.Handled = true;
                break;
            case Key.B:
                AddBookmark_Click(this, new RoutedEventArgs());
                args.Handled = true;
                break;
        }
    }

    private void StepBack_Click(object sender, RoutedEventArgs args) => StepBy(-FrameStepSeconds);
    private void StepForward_Click(object sender, RoutedEventArgs args) => StepBy(FrameStepSeconds);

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
        PlayButton.IsEnabled = PreviewRangeButton.IsEnabled = StepBackButton.IsEnabled = StepForwardButton.IsEnabled = true;
        if (_pendingInitialExport)
        {
            _pendingInitialExport = false;
            await ExportAsync(discord: true);
        }
    }

    private void Preview_Failed(object sender, ExceptionRoutedEventArgs args)
    {
        _mediaReady = false;
        PlayButton.IsEnabled = PreviewRangeButton.IsEnabled = StepBackButton.IsEnabled = StepForwardButton.IsEnabled = false;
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
        if (BookmarkChoice.SelectedIndex is var index && index >= 0 && index < _bookmarks.Length)
            StoreBookmarks([.. _bookmarks.Where((_, item) => item != index)]);
    }

    private void StoreBookmarks(double[] bookmarks)
    {
        try
        {
            _storeBookmarks(bookmarks);
            _bookmarks = bookmarks;
            RefreshBookmarks();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Yer imleri kaydedilemedi.", "Could not save bookmarks.");
        }
    }

    private void RefreshBookmarks()
    {
        _refreshingBookmarks = true;
        BookmarkChoice.ItemsSource = _bookmarks.Select(FormatPosition).ToArray();
        _refreshingBookmarks = false;
        DrawBookmarkRail();
    }

    private void Bookmark_Changed(object sender, SelectionChangedEventArgs args)
    {
        if (!_refreshingBookmarks && BookmarkChoice.SelectedIndex is var index && index >= 0 && index < _bookmarks.Length)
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
        if (_duration <= 0)
            return;
        var bookmarkBrush = TryFindResource("AccentBrush") as Brush ?? Brushes.White;
        foreach (var time in _bookmarks)
        {
            var mark = new Button { Width = 3.5, Height = 7, Padding = new Thickness(0), Background = bookmarkBrush,
                BorderBrush = Brushes.Transparent, BorderThickness = new Thickness(0), MinHeight = 7,
                ToolTip = FormatPosition(time), Focusable = false };
            UiSounds.SetCue(mark, "editor/bookmark/" + time.ToString("R", CultureInfo.InvariantCulture));
            mark.Click += (_, _) => Timeline.Value = time;
            Canvas.SetLeft(mark, Math.Clamp(time / _duration, 0, 1) * Math.Max(0, BookmarkRail.ActualWidth - mark.Width));
            BookmarkRail.Children.Add(mark);
        }
    }

    private void SetStart_Click(object sender, RoutedEventArgs args) => StartBox.Text = Seconds(Timeline.Value);
    private void SetEnd_Click(object sender, RoutedEventArgs args) => EndBox.Text = Seconds(Timeline.Value);
    private void OpenCopy_Click(object sender, RoutedEventArgs args)
    {
        if (_discordPath is null)
            return;
        try { Process.Start(new ProcessStartInfo(_discordPath) { UseShellExecute = true }); }
        catch (Exception error) when (error is IOException or Win32Exception)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Paylaşım kopyası açılamadı. ", "Could not open share copy. ") + error.Message;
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
        try { Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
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
        end = 0;
        if (!double.TryParse(StartBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out start) ||
            !double.TryParse(EndBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out end) ||
            !double.IsFinite(start) || !double.IsFinite(end) || start < 0 || end > _duration + 0.001 || end - start < 0.25)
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

    private async Task ExportAsync(bool discord, Uri? webhook = null, bool openDiscord = false)
    {
        if (_export is not null)
            return;
        if (!TryReadRange(out var start, out var end))
            return;
        var replace = !discord && ReplaceOriginal.IsEnabled && ReplaceOriginal.IsChecked == true;
        if (replace && MessageBox.Show(this,
                EnglishUi.Choose(_english, "Yerel orijinal bu düzenlemeyle değiştirilsin mi?", "Replace the local original with this edit?"),
                "RollClip", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        using var cancellation = new CancellationTokenSource();
        _export = cancellation;
        SendDiscordButton.IsEnabled = DiscordButton.IsEnabled = SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        if (_mediaReady)
            SetPlaying(false);
        var id = Guid.NewGuid();
        try
        {
            var source = new FileInfo(_clip.FilePath);
            var selectedPreset = (ExportSizeChoice.SelectedItem as ComboBoxItem)?.Tag as long? ?? ClipExport.DiscordBytes;
            var originalQuality = selectedPreset == 0 && webhook is null;
            var limit = originalQuality ? ClipExport.DiscordBytes : selectedPreset;
            if (webhook is not null)
                limit = Math.Min(limit, ClipExport.DiscordBytes);
            var sizeConstrained = discord && !originalQuality;
            var copy = discord && start == 0 && Math.Abs(end - _duration) < 0.001 &&
                !_clip.SeparateMicrophone && Mute.IsChecked != true && (originalQuality || source.Length <= limit);
            var filePrefix = discord
                ? EnglishUi.Choose(_english, "Paylaşım", "Share")
                : EnglishUi.Choose(_english, "Kırpılmış klip", "Trimmed clip");
            var destination = copy ? source.FullName : Path.Combine(_folder, $"{filePrefix}-{id:N}.mp4");
            if (!copy)
            {
                Feedback.Text = EnglishUi.Choose(_english, "Video hazırlanıyor…", "Preparing video…");
                Directory.CreateDirectory(_folder);
                var ffmpeg = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin", "ffmpeg.exe");
                ExportProgress.Value = 0;
                ExportProgress.Visibility = Visibility.Visible;
                var progress = new Progress<double>(fraction =>
                {
                    if (_export == cancellation)
                        ExportProgress.Value = fraction * 100;
                });
                await ClipExport.CreateAsync(ffmpeg, _clip.FilePath, destination, start, Math.Min(end, _duration),
                    sizeConstrained, _clip.SeparateMicrophone && IncludeMic.IsChecked == true, Mute.IsChecked == true, cancellation.Token,
                    maxBytes: limit, progress: progress, copyWholeClip: true);
            }
            if (discord)
            {
                _discordPath = destination;
                OpenCopyButton.IsEnabled = true;
                if (webhook is not null)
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
                SavedBookmarks = [.. _bookmarks.Where(value => value >= start && value <= end).Select(value => value - start)];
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
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ExternalException)
        {
            Feedback.Text = EnglishUi.Choose(_english, "Klip hazırlanamadı. ", "Could not prepare clip. ") + error.Message;
        }
        finally
        {
            _export = null;
            SendDiscordButton.IsEnabled = DiscordButton.IsEnabled = SaveButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            ExportProgress.Visibility = Visibility.Collapsed;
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
        _timer.Stop();
        Preview.Close();
        base.OnClosed(args);
    }
}
