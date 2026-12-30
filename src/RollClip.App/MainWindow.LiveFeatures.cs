using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using RollClip.Core;
using Forms = System.Windows.Forms;

namespace RollClip.App;

public partial class MainWindow
{
    private const int MarkerHotkey = 20;
    private const int ScreenshotHotkey = 21;
    private bool _markerHotkeyRegistered;
    private bool _screenshotHotkeyRegistered;
    private readonly LiveMarkerTracker _liveMarkers = new();
    private CaptureHudWindow? _hud;
    private XInputMonitor? _gamepad;
    private IReadOnlyList<DisplayOutput> _displays = [];
    private bool _sessionRecording;
    private string? _sessionPendingPath;
    private Guid _sessionPendingId;
    private string? _sessionPendingName;
    private bool _screenshotBusy;

    private int SelectedDxgiOutputIndex =>
        DxgiDisplayChoice.SelectedIndex >= 0 ? DxgiDisplayChoice.SelectedIndex : 0;

    private int ReadAuxKeyChoice(System.Windows.Controls.ComboBox box) =>
        box.SelectedIndex is >= 1 and <= 7 ? box.SelectedIndex + 5 : 0;

    private void InitializeLiveTools()
    {
        RefreshAuxKeyChoices();
        ApplyLiveToolControls();
        RefreshDisplays(_settings.DxgiOutputIndex);
        _gamepad ??= new XInputMonitor(_settings.GamepadPreset, OnGamepadAction);
    }

    private void RefreshAuxKeyChoices()
    {
        var offLabel = T("Kapalı", "Off");
        var options = Enumerable.Range(6, 7).Select(key => $"F{key}").Prepend(offLabel).ToArray();
        var prevMarker = MarkerKeyChoice.Items.Count > 0 ? MarkerKeyChoice.SelectedIndex : (_settings.MarkerKey is >= 6 and <= 12 ? _settings.MarkerKey - 5 : 0);
        var prevShot = ScreenshotKeyChoice.Items.Count > 0 ? ScreenshotKeyChoice.SelectedIndex : (_settings.ScreenshotKey is >= 6 and <= 12 ? _settings.ScreenshotKey - 5 : 0);
        MarkerKeyChoice.ItemsSource = options;
        ScreenshotKeyChoice.ItemsSource = options;
        MarkerKeyChoice.SelectedIndex = Math.Clamp(prevMarker, 0, options.Length - 1);
        ScreenshotKeyChoice.SelectedIndex = Math.Clamp(prevShot, 0, options.Length - 1);
    }

    private void ApplyLiveToolControls()
    {
        MarkerKeyChoice.SelectedIndex = _settings.MarkerKey is >= 6 and <= 12 ? _settings.MarkerKey - 5 : 0;
        ScreenshotKeyChoice.SelectedIndex = _settings.ScreenshotKey is >= 6 and <= 12 ? _settings.ScreenshotKey - 5 : 0;
        HudEnabled.IsChecked = _settings.HudEnabled;
        HudCornerChoice.SelectedIndex = Enum.IsDefined(_settings.HudCorner) ? (int)_settings.HudCorner : 0;
        GamepadEnabled.IsChecked = _settings.GamepadEnabled;
        GamepadPresetChoice.SelectedIndex = Enum.IsDefined(_settings.GamepadPreset) ? (int)_settings.GamepadPreset : 0;
        AutoKnownGames.IsChecked = _settings.AutoKnownGames;
        RecycleBinDelete.IsChecked = _settings.RecycleBinDelete;
        UpdateLiveToolVisibility();
    }

    private void UpdateLiveToolVisibility()
    {
        if (DxgiDisplayPanel is not null)
            DxgiDisplayPanel.Visibility = SelectedCaptureMethod == CaptureMethod.Dxgi ? Visibility.Visible : Visibility.Collapsed;
        if (HudCornerChoice is not null)
            HudCornerChoice.Visibility = HudEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (GamepadPresetChoice is not null)
            GamepadPresetChoice.Visibility = GamepadEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshDisplays(int? selectIndex = null)
    {
        _displays = WindowsCapture.EnumerateDisplays();
        var labels = _displays.Select(d => d.FormatLabel(_settings.English)).ToArray();
        var target = selectIndex ?? (DxgiDisplayChoice.SelectedIndex >= 0 ? DxgiDisplayChoice.SelectedIndex : _settings.DxgiOutputIndex);
        DxgiDisplayChoice.ItemsSource = labels;
        if (labels.Length > 0)
            DxgiDisplayChoice.SelectedIndex = DisplayTopology.ClampOutputIndex(target, labels.Length);
        UpdateLiveToolVisibility();
    }

    private void CaptureMethod_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args) =>
        UpdateLiveToolVisibility();

    private void RefreshDisplays_Click(object sender, RoutedEventArgs args) =>
        RefreshDisplays(SelectedDxgiOutputIndex);

    private void LiveToolsToggle_Changed(object sender, RoutedEventArgs args) =>
        UpdateLiveToolVisibility();

    private void RegisterAuxHotkeys(bool active)
    {
        if (_windowSource is not { } source)
            return;
        if (_markerHotkeyRegistered)
        {
            UnregisterHotKey(source.Handle, MarkerHotkey);
            _markerHotkeyRegistered = false;
        }
        if (_screenshotHotkeyRegistered)
        {
            UnregisterHotKey(source.Handle, ScreenshotHotkey);
            _screenshotHotkeyRegistered = false;
        }

        if (!active)
            return;

        var primaryVk = 0x70 + _activeReplayKey - 1;
        var usedVks = new HashSet<int> { primaryVk };
        foreach (var extra in _activeShortcuts.Values)
        {
            if (!extra.Ctrl && !extra.Shift)
                usedVks.Add(extra.Key);
        }

        if (_settings.MarkerKey is >= 6 and <= 12)
        {
            var vk = 0x70 + _settings.MarkerKey - 1;
            if (usedVks.Add(vk))
                _markerHotkeyRegistered = RegisterHotKey(source.Handle, MarkerHotkey, 0x4000, (uint)vk);
        }

        if (_settings.ScreenshotKey is >= 6 and <= 12)
        {
            var vk = 0x70 + _settings.ScreenshotKey - 1;
            if (usedVks.Add(vk))
                _screenshotHotkeyRegistered = RegisterHotKey(source.Handle, ScreenshotHotkey, 0x4000, (uint)vk);
        }
    }

    private void SyncLiveServices(bool active)
    {
        if (_gamepad is not null)
        {
            _gamepad.Configure(_settings.GamepadPreset);
            _gamepad.SetActive(active && _settings.GamepadEnabled && _smokeMarker is null);
        }

        if (_smokeMarker is not null)
            return;

        if (active && _settings.HudEnabled)
        {
            _hud ??= new CaptureHudWindow();
            _hud.Configure(_settings.HudCorner);
            UpdateHudStatus();
        }
        else
        {
            _hud?.HideHud();
        }
    }

    private void UpdateHudStatus()
    {
        if (_hud is null || !_settings.HudEnabled || (!_armed && !_sessionRecording))
            return;
        var duration = _sessionRecording ? _capture?.SessionElapsed : _capture?.BufferedDuration;
        var storage = _capture?.BufferStorage ?? ReplayBufferStorage.Disk;
        var ramBytes = _capture?.RamBytesInUse ?? 0;
        var label = HudPlacement.FormatStatus(_sessionRecording, duration, storage, ramBytes, _settings.English);
        _hud.ShowStatus(label, _sessionRecording);
    }

    private void FlashHud(string message, bool isWarning = false)
    {
        if (_hud is not null && _settings.HudEnabled && (_armed || _sessionRecording))
            _hud.FlashEvent(message, isWarning);
    }

    private void DropMarker_Click(object sender, RoutedEventArgs args) => DropLiveMarker();

    private void DropLiveMarker()
    {
        if (!_armed && !_sessionRecording)
            return;
        if (!_liveMarkers.Mark())
            return;
        var count = _liveMarkers.Count;
        var text = T($"Canlı işaret #{count} eklendi.", $"Live marker #{count} dropped.");
        StatusMessage.Text = text;
        FlashHud(T($"İŞARET #{count}", $"MARKER #{count}"));
        if (_settings.SaveSound)
            UiSounds.Play("AddBookmark1");
    }

    private async void InstantScreenshot_Click(object sender, RoutedEventArgs args) =>
        await TakeInstantScreenshotAsync();

    private async Task TakeInstantScreenshotAsync()
    {
        if (!_armed || _sessionRecording || _capture is not { } capture || _screenshotBusy || _captureBusy)
            return;
        _screenshotBusy = true;
        InstantScreenshotButton.IsEnabled = false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var screenshotsDir = Path.Combine(_clipsPath, "Screenshots");
            var fileName = $"Screenshot {DateTime.Now:yyyy-MM-dd HH-mm-ss}-{Guid.NewGuid().ToString("N")[..6]}.png";
            var destination = Path.Combine(screenshotsDir, fileName);
            await capture.CaptureScreenshotAsync(destination, timeout.Token);
            var copied = await TryCopySavedClipAsync(destination);
            var message = copied
                ? T("Ekran görüntüsü kaydedildi ve panoya kopyalandı.", "Screenshot saved and copied to clipboard.")
                : T("Ekran görüntüsü Screenshots klasörüne kaydedildi.", "Screenshot saved to Screenshots folder.");
            ShowSuccessFeedback(message, InstantScreenshotButton);
            FlashHud(T("PNG KAYDEDİLDİ", "PNG SAVED"));
            if (_settings.SaveSound)
                UiSounds.PlayClipSaved();
        }
        catch (Exception error) when (IsReplayError(error))
        {
            if (!_shutdown.IsCancellationRequested)
                ShowReplayStatus(T("Ekran görüntüsü alınamadı. ", "Screenshot failed. ") + ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
        }
        finally
        {
            _screenshotBusy = false;
            InstantScreenshotButton.IsEnabled = _armed && !_sessionRecording && !_captureBusy;
        }
    }

    private void OnGamepadAction(GamepadAction action)
    {
        if (_shutdown.IsCancellationRequested)
            return;
        switch (action)
        {
            case GamepadAction.SaveClip when _armed && !_sessionRecording:
                _ = SaveReplayAsync(viaHotkey: true);
                break;
            case GamepadAction.DropMarker when _armed || _sessionRecording:
                DropLiveMarker();
                break;
            case GamepadAction.TakeScreenshot when _armed && !_sessionRecording:
                _ = TakeInstantScreenshotAsync();
                break;
        }
    }

    private async void SessionRecord_Click(object sender, RoutedEventArgs args) =>
        await ToggleSessionRecordAsync();

    private async Task ToggleSessionRecordAsync()
    {
        if (_settings.EditorOnly || _captureBusy || _recovering || _store is null)
            return;

        if (_sessionRecording && _capture is { } activeSession)
        {
            SetCaptureBusy(true);
            var pendingPath = _sessionPendingPath;
            var pendingId = _sessionPendingId;
            var pendingName = _sessionPendingName;
            var startedAt = activeSession.SessionStartedAtTimestamp;
            var separateMic = activeSession.SeparateMicrophone;
            var gameLabel = _activeGameLabel;
            _capture = null;
            SetSessionRecordingState(false);
            try
            {
                StatusMessage.Text = T("Tam kayıt sonlandırılıyor…", "Finalizing full recording…");
                using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
                stopTimeout.CancelAfter(TimeSpan.FromSeconds(20));
                var result = await activeSession.StopSessionAsync(stopTimeout.Token);
                var markers = _liveMarkers.ExtractForSession(startedAt, result.Duration.TotalSeconds);
                _liveMarkers.Clear();
                var saved = await AddClipAsync(
                    result.FilePath,
                    pendingName ?? T("Tam kayıt", "Full recording"),
                    pendingId == Guid.Empty ? Guid.NewGuid() : pendingId,
                    gameLabel,
                    allowUpload: false,
                    separateMicrophone: separateMic,
                    bookmarks: markers.Length > 0 ? markers : null,
                    selectInLibrary: true);
                _diagnostics.CaptureStopped();
                ShowSuccessFeedback(
                    T($"Tam kayıt arşive eklendi ({saved.Duration?.ToString(@"m\:ss") ?? "—"}).",
                      $"Full recording saved to library ({saved.Duration?.ToString(@"m\:ss") ?? "—"})."),
                    SessionRecordButton);
                if (_settings.SaveSound)
                    UiSounds.PlayClipSaved();
            }
            catch (Exception error) when (IsReplayError(error))
            {
                _diagnostics.CaptureFailed(error);
                if (!_shutdown.IsCancellationRequested)
                    ShowReplayStatus(T("Tam kayıt sonlandırılamadı. ", "Could not finalize full recording. ") + ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
            }
            finally
            {
                _sessionPendingPath = null;
                _sessionPendingName = null;
                _sessionPendingId = Guid.Empty;
                SetCaptureBusy(false);
            }
            return;
        }

        if (_armed)
        {
            ShowErrorFeedback(T("Tam kayıt başlatmak için önce anlık tekrar kaydını durdurun.", "Stop instant replay capture before starting a full recording."), SessionRecordButton);
            return;
        }

        if (CaptureTarget.SelectedItem is not WindowsCapture.CaptureWindow target)
        {
            ShowErrorFeedback(T("Oyun yakalama bölümünden bir pencere seçin.", "Select a game window to capture first."), CaptureTarget);
            CaptureTarget.Focus();
            return;
        }

        if (!SaveSettings())
            return;

        var profile = ProfileFor(target.Handle);
        var dxgiOutput = profile.DxgiOutputIndex > 0 ? profile.DxgiOutputIndex : _settings.DxgiOutputIndex;
        if (profile.Method == CaptureMethod.Dxgi && MessageBox.Show(this,
            EnglishUi.Choose(_settings.English,
                $"DXGI, ekran {dxgiOutput + 1} üzerindeki masaüstü ve diğer pencereleri de kaydeder. Devam edilsin mi?",
                $"DXGI records the entire output {dxgiOutput}, including the desktop and other windows. Continue?"),
            "RollClip · DXGI", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        SetCaptureBusy(true);
        var capture = new WindowsCapture();
        try
        {
            var id = Guid.NewGuid();
            var name = T("Tam kayıt ", "Full recording ") + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            var destination = Path.Combine(_clipsPath, $"{name}-{id:N}.mp4");
            StatusMessage.Text = T("Tam kayıt başlatılıyor…", "Starting full recording…");
            var targetPid = WindowsCapture.ProcessId(target.Handle);
            await capture.StartSessionAsync(target.Handle, destination,
                profile.DesktopAudio, profile.Microphone, _shutdown.Token, profile.Quality, profile.GameOnlyAudio,
                profile.Method, profile.Audio, profile.Custom, _settings.English, dxgiOutput);
            if (targetPid == 0 || targetPid != WindowsCapture.ProcessId(target.Handle))
            {
                await capture.DisposeAsync();
                throw new CaptureException(T("Seçilen oyun penceresi kapandı.", "The selected game window closed."));
            }
            _activeCapturePid = targetPid;
            _activeProfile = profile;
            _activeCaptureWindow = target.Handle;
            _activeGameLabel = ResolveFriendlyGameLabel(profile.Label, target.Handle);
            _capture = capture;
            _sessionPendingPath = destination;
            _sessionPendingId = id;
            _sessionPendingName = name;
            _liveMarkers.Clear();
            _diagnostics.CaptureStarted(capture.Source, capture.Encoder, capture.FallbackDetails, capture.VideoFormat, "Session MP4");
            SetSessionRecordingState(true);
            StatusMessage.Text = T(
                $"Tam kayıt başladı · {capture.Source} · {capture.Encoder} · {capture.FormatLabel}",
                $"Full recording started · {capture.Source} · {capture.Encoder} · {capture.FormatLabel}");
            _ = WatchCaptureAsync(capture);
        }
        catch (Exception error) when (IsReplayError(error))
        {
            if (_capture != capture)
                try { await capture.DisposeAsync(); }
                catch (Exception cleanupError) when (IsReplayError(cleanupError)) { }
            _diagnostics.CaptureFailed(error, capture.FallbackDetails);
            if (!_shutdown.IsCancellationRequested)
                ShowReplayStatus(ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
        }
        finally
        {
            SetCaptureBusy(false);
        }
    }

    private void SetSessionRecordingState(bool recording)
    {
        _sessionRecording = recording;
        MotionCraft.CaptureActive = recording || _armed;
        ReplayLength.IsEnabled = !recording && !_armed;
        ArmButton.IsEnabled = !recording && !_captureBusy && !_settings.EditorOnly;
        DropMarkerButton.IsEnabled = (recording || _armed) && !_captureBusy;
        InstantScreenshotButton.IsEnabled = _armed && !recording && !_captureBusy && !_screenshotBusy;
        UpdateSessionRecordButtonLabel();
        RegisterAuxHotkeys(recording || _armed);
        SyncLiveServices(recording || _armed);
        if (recording)
            _bufferTimer.Start();
        else if (!_armed)
            _bufferTimer.Stop();
        RefreshCaptureStatus();
        UpdateInterfaceMotion();
    }

    private void UpdateSessionRecordButtonLabel()
    {
        if (SessionRecordButton is null)
            return;
        if (_sessionRecording)
        {
            var elapsed = _capture?.SessionElapsed ?? TimeSpan.Zero;
            var clock = elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            SessionRecordButton.Content = T($"■ Durdur · {clock}", $"■ Stop · {clock}");
        }
        else
        {
            SessionRecordButton.Content = T("Tam kayıt", "Full rec");
        }
    }

    private string? ResolveFriendlyGameLabel(string? profileLabel, nint window)
    {
        if (!string.IsNullOrWhiteSpace(profileLabel))
            return profileLabel.Trim();
        var process = WindowsCapture.ProcessName(window);
        if (GameCatalog.ResolveDisplayName(process) is { } friendly)
            return friendly;
        return process;
    }

    private async void MergeClips_Click(object sender, RoutedEventArgs args)
    {
        if (_editing || _galleryMutating || _store is null)
            return;
        var clips = _store.Snapshot();
        var localCount = clips.Count(c => c.LocalRemovedAt is null && File.Exists(c.FilePath));
        if (localCount < ClipMerge.MinClips)
        {
            StatusMessage.Text = T("Montaj oluşturmak için en az 2 yerel klip gerekir.", "At least 2 local clips are required to create a montage.");
            return;
        }
        StopGalleryPreview();
        StopQuickPreview();
        _editing = true;
        try
        {
            var dialog = new MergeClipsDialog(clips, SelectedClip, _clipsPath, _settings.English) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.MergedPath is { } mergedPath)
            {
                await AddClipAsync(
                    mergedPath,
                    dialog.MergedTitle ?? T("Montaj", "Montage"),
                    dialog.MergedId,
                    dialog.MergedGame,
                    allowUpload: false,
                    selectInLibrary: true);
                ShowSuccessFeedback(T("Montaj klibi oluşturuldu.", "Montage clip created."), MergeClipsButton);
            }
        }
        catch (Exception error) when (IsReplayError(error))
        {
            ShowErrorFeedback(T("Montaj eklenemedi. ", "Could not add montage. ") + error.Message);
        }
        finally
        {
            _editing = false;
            RefreshButtons();
        }
    }

    private async void EditMetadata_Click(object sender, RoutedEventArgs args)
    {
        if (_editing || _galleryMutating || SelectedClip is not { } clip || _store is not { } store)
            return;
        StopGalleryPreview();
        _galleryMutating = true;
        RefreshButtons();
        try
        {
            var dialog = new ClipMetadataDialog(clip, _settings.English) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                var updated = await Task.Run(() => store.UpdateMetadata(clip.Id, dialog.ClipTitle, dialog.ClipGame, dialog.ClipNotes, dialog.ClipTags));
                if (updated is not null)
                {
                    RefreshLibrary(updated.Id);
                    ShowSuccessFeedback(T("Klip ayrıntıları güncellendi.", "Clip details updated."), EditMetadataButton);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowErrorFeedback(error.Message);
        }
        finally
        {
            _galleryMutating = false;
            RefreshButtons();
        }
    }

    private void DisposeLiveServices()
    {
        _gamepad?.Dispose();
        _gamepad = null;
        if (_hud is not null)
        {
            try { _hud.Close(); }
            catch (InvalidOperationException) { }
            _hud = null;
        }
    }
}
