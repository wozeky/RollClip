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
            _hud.Configure(_settings.HudCorner, _activeCaptureWindow);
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
        if (_sessionRecording)
            PersistActiveSessionMetadata();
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
            ShowSuccessFeedback(message);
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

    private static string FormatSessionClock(TimeSpan elapsed) =>
        elapsed.TotalHours >= 1
            ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

    private void PersistActiveSessionMetadata(WindowsCapture? captureOverride = null)
    {
        var active = captureOverride ?? _capture;
        if (active is not { IsSessionRecording: true })
            return;
        var elapsedSeconds = Math.Max(active.SessionRecordedDuration.TotalSeconds, active.SessionElapsed.TotalSeconds);
        var marks = active.SessionStartedAtTimestamp > 0 && elapsedSeconds > 0
            ? _liveMarkers.ExtractForSession(active.SessionStartedAtTimestamp, elapsedSeconds)
            : [];
        active.SaveSessionMetadata(new SessionMetadata(
            _sessionPendingId == Guid.Empty ? Guid.NewGuid() : _sessionPendingId,
            _sessionPendingName ?? T("Tam kayıt", "Full recording"),
            _activeGameLabel,
            active.SeparateMicrophone,
            DateTimeOffset.UtcNow,
            marks.Length > 0 ? marks : null));
    }

    private async Task<int> RecoverInterruptedSessionsAsync(bool automatic, bool onlyBeforeLaunch = true)
    {
        if (_store is null || _shutdown.IsCancellationRequested)
            return 0;
        if (automatic && (_armed || _sessionRecording || _captureBusy || _recovering || _busy))
            return 0;

        var ffmpeg = WindowsCapture.FfmpegExecutable;
        if (!File.Exists(ffmpeg))
            return 0;

        var cutoff = onlyBeforeLaunch ? (DateTime?)_sessionStartedUtc : null;
        var pending = await Task.Run(() => SessionRecorder.FindRecoverableSessions(_clipsPath, cutoff), _shutdown.Token);
        if (pending.Count == 0)
            return 0;

        var ownBusy = false;
        if (automatic)
        {
            if (_armed || _sessionRecording || _captureBusy || _recovering || _busy)
                return 0;
            _busy = _recovering = ownBusy = true;
            RecoverClipsButton.IsEnabled = false;
            UpdateHomeCoreVisuals();
        }

        var recovered = 0;
        SessionProgress.Value = 0;
        SessionProgress.Visibility = Visibility.Visible;
        try
        {
            for (var index = 0; index < pending.Count; index++)
            {
                _shutdown.Token.ThrowIfCancellationRequested();
                var item = pending[index];
                var currentNumber = index + 1;
                var totalCount = pending.Count;
                var progress = new Progress<double>(fraction =>
                {
                    var pct = Math.Clamp(fraction * 100, 0, 100);
                    SessionProgress.Value = pct;
                    StatusMessage.Text = T(
                        $"Yarım kalan tam kayıt kurtarılıyor ({currentNumber}/{totalCount})… %{pct:F0}",
                        $"Recovering interrupted full recording ({currentNumber}/{totalCount})… {pct:F0}%");
                });
                StatusMessage.Text = T(
                    $"Yarım kalan tam kayıt kurtarılıyor ({currentNumber}/{totalCount})…",
                    $"Recovering interrupted full recording ({currentNumber}/{totalCount})…");

                try
                {
                    var result = await SessionRecorder.RecoverSessionAsync(ffmpeg, item.PartialPath, item.DestinationPath, progress, _shutdown.Token);
                    var meta = item.Metadata;
                    var clipName = meta?.Name is { Length: > 0 } savedName
                        ? savedName
                        : Path.GetFileNameWithoutExtension(result.FilePath);
                    var clipId = meta is { Id: var savedId } && savedId != Guid.Empty && _store.Find(savedId) is null
                        ? savedId
                        : Guid.NewGuid();
                    await AddClipAsync(
                        result.FilePath,
                        clipName,
                        clipId,
                        meta?.Game,
                        allowUpload: false,
                        separateMicrophone: meta?.SeparateMicrophone ?? false,
                        bookmarks: meta?.Bookmarks is { Length: > 0 } marks ? marks : null,
                        selectInLibrary: recovered == 0);
                    recovered++;
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception error) when (IsReplayError(error))
                {
                    Trace.WriteLine("Session recovery skipped for " + item.PartialPath + ": " + error.Message);
                }
            }

            if (automatic && recovered > 0)
            {
                ShowSuccessFeedback(
                    T($"{recovered} yarım kalan tam kayıt kurtarıldı ve arşive eklendi.",
                      $"{recovered} interrupted full recording(s) recovered and added to library."));
            }
            return recovered;
        }
        finally
        {
            SessionProgress.Visibility = Visibility.Collapsed;
            SessionProgress.Value = 0;
            if (ownBusy)
            {
                _busy = _recovering = false;
                RecoverClipsButton.IsEnabled = true;
                UpdateHomeCoreVisuals();
            }
        }
    }

    private bool _hadReplayBeforeFullRecord;

    private async Task ToggleSessionRecordAsync()
    {
        if (_settings.EditorOnly || _captureBusy || _recovering || _isFinalizing || _store is null)
            return;

        if (_sessionRecording && _capture is { } activeSession)
        {
            // Single idempotent finalize path guarded by _isFinalizing
            _isFinalizing = true;
            SetCaptureBusy(true);
            var pendingId = _sessionPendingId;
            var pendingName = _sessionPendingName;
            var startedAt = activeSession.SessionStartedAtTimestamp;
            var separateMic = activeSession.SeparateMicrophone;
            var gameLabel = _activeGameLabel;
            var savedHandle = _activeCaptureWindow;
            var savedPid = _activeCapturePid;
            var savedProfile = _activeProfile;
            var hadReplay = _hadReplayBeforeFullRecord;
            _hadReplayBeforeFullRecord = false;
            var seq = _recentClipState.AllocateSequence();
            var remuxVerified = false;
            var gen = _captureGuard.Next();

            PersistActiveSessionMetadata(activeSession);
            _capture = null;
            SetSessionRecordingState(false);
            SessionProgress.Value = 0;
            SessionProgress.Visibility = Visibility.Visible;
            CoreFinalizeProgress.Value = 0;
            CoreFinalizeProgress.Visibility = Visibility.Visible;
            UpdateHomeCoreVisuals();
            try
            {
                StatusMessage.Text = T("Tam kayıt durduruluyor…", "Stopping full recording…");
                var progress = new Progress<SessionFinalizeProgress>(update =>
                {
                    var overall = Math.Clamp(update.OverallFraction, 0, 1);
                    var pct = overall * 100;
                    SessionProgress.Value = pct;
                    CoreFinalizeProgress.Value = pct;
                    StatusMessage.Text = update.Stage switch
                    {
                        SessionFinalizeStage.StoppingEncoder => T("Kayıt akışı kapatılıyor…", "Flushing recording stream…"),
                        SessionFinalizeStage.Remuxing => T(
                            $"Tam kayıt sonlandırılıyor… %{pct:F0}",
                            $"Finalizing full recording… {pct:F0}%"),
                        _ => T("Tam kayıt doğrulanıyor…", "Verifying full recording…")
                    };
                });
                var result = await activeSession.StopSessionAsync(_shutdown.Token, progress);
                remuxVerified = true;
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
                if (_captureGuard.IsCurrent(gen))
                    RecordVerifiedRecentClip(saved, seq);
                ShowSuccessFeedback(
                    T($"Tam kayıt arşive eklendi ({(saved.Duration is { } d ? FormatSessionClock(d) : "—")}).",
                      $"Full recording saved to library ({(saved.Duration is { } d2 ? FormatSessionClock(d2) : "—")})."));
                if (_settings.SaveSound)
                    UiSounds.PlayClipSaved();
            }
            catch (SessionFinalizeException error)
            {
                _diagnostics.CaptureFailed(error);
                if (!_shutdown.IsCancellationRequested)
                {
                    var msg = error.RecoverablePartialPath is not null
                        ? T("Tam kayıt sonlandırılamadı ancak ham kayıt güvenle korundu. Yeniden açılışta veya \"Klipleri kurtar\" ile kurtarabilirsiniz. ",
                            "Could not finalize full recording, but the raw recording was safely preserved. Relaunch or use \"Recover clips\" to recover it. ") + ReplayErrorMessage(error)
                        : T("Tam kayıt sonlandırılamadı. ", "Could not finalize full recording. ") + ReplayErrorMessage(error);
                    ShowReplayStatus(msg, Forms.ToolTipIcon.Warning);
                }
            }
            catch (Exception error) when (IsReplayError(error))
            {
                _diagnostics.CaptureFailed(error);
                if (!_shutdown.IsCancellationRequested)
                    ShowReplayStatus(T("Tam kayıt sonlandırılamadı. ", "Could not finalize full recording. ") + ReplayErrorMessage(error), Forms.ToolTipIcon.Warning);
            }
            finally
            {
                _isFinalizing = false;
                SessionProgress.Visibility = Visibility.Collapsed;
                SessionProgress.Value = 0;
                CoreFinalizeProgress.Visibility = Visibility.Collapsed;
                CoreFinalizeProgress.Value = 0;
                _sessionPendingPath = null;
                _sessionPendingName = null;
                _sessionPendingId = Guid.Empty;
                SetCaptureBusy(false);
            }

            // Return to prior permitted mode ONLY after remux + verification succeeded
            var targetStillValid = savedHandle != 0 && savedPid != 0 &&
                                   WindowsCapture.WindowExists(savedHandle) &&
                                   WindowsCapture.ProcessId(savedHandle) == savedPid;
            var postPlan = ReplayTransitionPolicy.PlanAfterFullRecordingStop(
                remuxVerified, hadReplay, _pausedByUser, targetStillValid, _settings.EditorOnly);
            if (postPlan == ReplayTransitionPolicy.PostStopPlan.RestoreReplayIfValid && !_shutdown.IsCancellationRequested)
            {
                _selectedTarget = new WindowsCapture.CaptureWindow(savedHandle, gameLabel ?? "", WindowsCapture.ProcessName(savedHandle), savedPid);
                await ToggleCaptureAsync(automatic: true, resumeProfile: savedProfile);
            }
            UpdateHomeCoreVisuals();
            return;
        }

        // Start full recording (seamless switch from active replay if needed)
        var targetHandle = _armed ? _activeCaptureWindow : _selectedTarget?.Handle ?? 0;
        var targetTitle = _armed ? (_activeGameLabel ?? _selectedTarget?.Title ?? "") : (_selectedTarget?.Title ?? "");
        var startPlan = ReplayTransitionPolicy.PlanFullRecordingStart(
            _settings.EditorOnly, _recovering, _isFinalizing, _captureBusy, _sessionRecording, _armed,
            hasValidTarget: targetHandle != 0 && WindowsCapture.WindowExists(targetHandle));

        if (startPlan == ReplayTransitionPolicy.FullRecordStartPlan.Blocked)
        {
            if (targetHandle == 0)
                ShowErrorFeedback(T("Önce merkez menüden bir oyun penceresi seçin.", "Select a game window from the status menu first."));
            return;
        }

        var profile = (_armed ? _activeProfile : null) ?? ProfileFor(targetHandle);
        var dxgiOutput = profile.DxgiOutputIndex;
        if (profile.Method == CaptureMethod.Dxgi && MessageBox.Show(this,
            EnglishUi.Choose(_settings.English,
                $"DXGI, ekran {dxgiOutput + 1} üzerindeki masaüstü ve diğer pencereleri de kaydeder. Devam edilsin mi?",
                $"DXGI records the entire display {dxgiOutput + 1}, including the desktop and other windows. Continue?"),
            "RollClip · DXGI", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        var wasArmed = startPlan == ReplayTransitionPolicy.FullRecordStartPlan.SwitchFromReplayAfterFlush;
        var previousProfile = _activeProfile;
        var previousPid = _activeCapturePid;
        var genStart = _captureGuard.Next();
        SetCaptureBusy(true);

        // Suspend replay cleanly before starting full recording so there is never a double encoder.
        if (wasArmed && _capture is { } oldReplay)
        {
            _capture = null;
            SetReplayArmed(false);
            try { await oldReplay.DisposeAsync(); }
            catch (Exception cleanupError) when (IsReplayError(cleanupError)) { }
        }

        var capture = new WindowsCapture();
        try
        {
            var id = Guid.NewGuid();
            var name = T("Tam kayıt ", "Full recording ") + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
            var destination = Path.Combine(_clipsPath, $"{name}-{id:N}.mp4");
            var gameLabel = ResolveFriendlyGameLabel(profile.Label, targetHandle) ?? targetTitle;
            var metadata = new SessionMetadata(id, name, gameLabel, SeparateMicrophone: false, DateTimeOffset.UtcNow);
            StatusMessage.Text = T("Tam kayıt başlatılıyor…", "Starting full recording…");
            var targetPid = WindowsCapture.ProcessId(targetHandle);
            await capture.StartSessionAsync(targetHandle, destination,
                profile.DesktopAudio, profile.Microphone, _shutdown.Token, profile.Quality, profile.GameOnlyAudio,
                profile.Method, profile.Audio, profile.Custom, _settings.English, dxgiOutput, metadata, microphoneMuted: _micMuted);
            if (!_captureGuard.IsCurrent(genStart) || targetPid == 0 || targetPid != WindowsCapture.ProcessId(targetHandle))
            {
                await capture.DisposeAsync();
                throw new CaptureException(T("Seçilen oyun penceresi kapandı.", "The selected game window closed."));
            }
            _hadReplayBeforeFullRecord = wasArmed;
            _activeCapturePid = targetPid;
            _activeProfile = profile;
            _activeCaptureWindow = targetHandle;
            _activeGameLabel = gameLabel;
            _capture = capture;
            _sessionPendingPath = destination;
            _sessionPendingId = id;
            _sessionPendingName = name;
            _sourceLost = false;
            _captureHasError = false;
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
            _captureHasError = true;
            _lastCaptureErrorText = ReplayErrorMessage(error);
            if (!_shutdown.IsCancellationRequested)
                ShowReplayStatus(_lastCaptureErrorText, Forms.ToolTipIcon.Warning);

            SetCaptureBusy(false);
            // Roll back safely to replay if source & permissions are still valid
            if (wasArmed && !_shutdown.IsCancellationRequested &&
                targetHandle != 0 && previousPid != 0 && WindowsCapture.ProcessId(targetHandle) == previousPid && !_settings.EditorOnly)
            {
                _selectedTarget = new WindowsCapture.CaptureWindow(targetHandle, targetTitle, WindowsCapture.ProcessName(targetHandle), previousPid);
                await ToggleCaptureAsync(automatic: true, resumeProfile: previousProfile);
            }
            UpdateHomeCoreVisuals();
            return;
        }
        finally
        {
            SetCaptureBusy(false);
        }
    }

    private void SetSessionRecordingState(bool recording)
    {
        Volatile.Write(ref _sessionRecording, recording);
        MotionCraft.CaptureActive = recording || _armed;
        RegisterAuxHotkeys(recording || _armed);
        SyncLiveServices(recording || _armed);
        if (recording)
            _bufferTimer.Start();
        else if (!_armed)
            _bufferTimer.Stop();
        RefreshCaptureStatus();
        UpdateInterfaceMotion();
        UpdateHomeCoreVisuals();
    }

    private void UpdateSessionRecordButtonLabel()
    {
        if (CoreRecordingClock is not null && _sessionRecording)
        {
            var elapsed = _capture?.SessionElapsed ?? TimeSpan.Zero;
            CoreRecordingClock.Text = elapsed.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);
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
                    separateMicrophone: dialog.MergedSeparateMicrophone,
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
                    ShowSuccessFeedback(T("Klip ayrıntıları güncellendi.", "Clip details updated."), LibraryMoreButton);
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
