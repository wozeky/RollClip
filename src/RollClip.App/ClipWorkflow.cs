using System.IO;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private readonly DispatcherTimer _backgroundTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool _backgroundRunning;
    private readonly Queue<int> _pendingReplays = new(3);
    private bool _autoGamePaused;
    private bool _editing;
    private string? _pendingImportFolder;
    private DateTimeOffset? _pendingImportSince;
    private readonly Dictionary<string, DateTimeOffset> _watchRetryAfter = new(StringComparer.OrdinalIgnoreCase);

    private void UpdateImportFolderLabel()
    {
        _pendingImportFolder = _settings.ImportFolder;
        _pendingImportSince = _settings.ImportSince;
        ImportFolderLabel.Text = _pendingImportFolder ?? T("Klasör izleme kapalı", "Folder watching off");
        ImportFolderLabel.ToolTip = _pendingImportFolder;
    }

    private void WatchFolder_Click(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFolderDialog { Title = T("Kayıt uygulamanızın klip klasörünü seçin", "Choose your capture app's clip folder") };
        if (dialog.ShowDialog(this) != true)
            return;
        if (IsInside(dialog.FolderName, _clipsPath) || IsInside(_clipsPath, dialog.FolderName))
        {
            StatusMessage.Text = T("RollClip’in arşivini içermeyen harici bir klip klasörü seçin.",
                "Choose an external clip folder outside RollClip's library.");
            return;
        }
        var archive = string.IsNullOrWhiteSpace(ArchiveFolderBox.Text) ? _settings.ArchiveFolder : ArchiveFolderBox.Text;
        if (archive is not null && (IsInside(dialog.FolderName, archive) || IsInside(archive, dialog.FolderName)))
        {
            StatusMessage.Text = T("İzlenen klasör yedekleme klasörüyle çakışamaz.",
                "Watched folder cannot overlap the backup folder.");
            return;
        }
        var since = string.Equals(dialog.FolderName, _settings.ImportFolder, StringComparison.OrdinalIgnoreCase)
            ? _settings.ImportSince
            : DateTimeOffset.UtcNow;
        SaveImportFolder(dialog.FolderName, since);
    }

    private void StopWatching_Click(object sender, RoutedEventArgs args) => SaveImportFolder(null, null);

    private void SaveImportFolder(string? folder, DateTimeOffset? since)
    {
        try
        {
            var settings = _settings with { ImportFolder = folder, ImportSince = since };
            AtomicJson.Write(Path.Combine(_root, "settings.json"), settings);
            Volatile.Write(ref _settings, settings);
            UpdateImportFolderLabel();
            StatusMessage.Text = folder is null
                ? T("Klasör izleme kapatıldı.", "Folder watching turned off.")
                : T("Klip klasörü izleniyor.", "Watching clip folder.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            UpdateImportFolderLabel();
            StatusMessage.Text = T("Klasör izleme ayarı kaydedilemedi. ", "Could not save folder watch setting. ") + error.Message;
        }
    }

    private static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private async void Import_Click(object sender, RoutedEventArgs args)
    {
        if (_busy || _store is null)
            return;
        var dialog = new OpenFileDialog { Filter = T("MP4 video (*.mp4)|*.mp4", "MP4 video (*.mp4)|*.mp4"), CheckFileExists = true, Multiselect = true };
        if (dialog.ShowDialog(this) == true)
            await ImportFilesAsync(dialog.FileNames);
    }

    private void Import_DragOver(object sender, DragEventArgs args)
    {
        args.Effects = !_busy && _store is not null && DroppedFiles(args).Length > 0
            ? DragDropEffects.Copy : DragDropEffects.None;
        args.Handled = true;
    }

    private async void Import_Drop(object sender, DragEventArgs args)
    {
        args.Handled = true;
        await ImportFilesAsync(DroppedFiles(args));
    }

    private static string[] DroppedFiles(DragEventArgs args) =>
        args.Data.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(file => Path.GetExtension(file).Equals(".mp4", StringComparison.OrdinalIgnoreCase)).ToArray() : [];

    private async Task ImportFilesAsync(string[] paths, bool watched = false)
    {
        if (_busy || _store is null || paths.Length == 0)
            return;
        _busy = true;
        try
        {
            var imported = 0;
            var failed = 0;
            var known = _store.Snapshot().Select(clip => clip.ImportKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var path in paths)
            {
                _shutdown.Token.ThrowIfCancellationRequested();
                string? key = null;
                try
                {
                    key = ImportIdentity(new FileInfo(path));
                    if (watched && !known.Add(key))
                        continue;
                    var id = Guid.NewGuid();
                    var destination = Path.Combine(_clipsPath, id.ToString("N") + ".mp4");
                    var temporary = destination + ".partial";
                    try
                    {
                        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                            65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                        await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                            65536, FileOptions.Asynchronous))
                            await input.CopyToAsync(output, _shutdown.Token);
                        if (await Task.Run(() => Mp4.ReadDuration(temporary), _shutdown.Token) is null)
                            throw new InvalidDataException("MP4 is incomplete or unreadable.");
                        File.Move(temporary, destination);
                    }
                    finally
                    {
                        try { if (File.Exists(temporary)) File.Delete(temporary); }
                        catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
                    }
                    await AddClipAsync(destination, Path.GetFileNameWithoutExtension(path), id,
                        allowUpload: !watched && !_settings.EditorOnly, importKey: key, selectInLibrary: !watched);
                    imported++;
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    failed++;
                    if (watched && key is not null)
                        _watchRetryAfter[key] = DateTimeOffset.UtcNow.AddMinutes(1);
                }
            }
            if (!watched)
            {
                StatusMessage.Text = failed == 0
                    ? T($"{imported} klip içe aktarıldı.", $"{imported} clip(s) imported.")
                    : T($"{imported} klip alındı. {failed} MP4 okunamadı veya hâlâ yazılıyor.",
                        $"{imported} clip(s) imported. {failed} MP4 file(s) could not be read or are still being written.");
                if (imported > 0)
                    ShowPanel("library");
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        finally { _busy = false; }
    }

    private static string ImportIdentity(FileInfo file) =>
        FormattableString.Invariant($"{file.FullName}|{file.Length}|{file.LastWriteTimeUtc.Ticks}");

    private int _displayedExpiredCount;

    private async void BackgroundTick(object? sender, EventArgs args)
    {
        if (_backgroundRunning || _shutdown.IsCancellationRequested)
            return;
        _backgroundRunning = true;
        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            var expiredCount = _store?.Snapshot().Count(clip => clip.LinkExpired(nowUtc)) ?? 0;
            if (_displayedExpiredCount != expiredCount)
            {
                _displayedExpiredCount = expiredCount;
                RefreshLibrary();
            }
            if (_capture is not null && !_captureBusy)
            {
                var curPid = WindowsCapture.ProcessId(_activeCaptureWindow);
                var curProc = WindowsCapture.ProcessName(_activeCaptureWindow);
                if (!CaptureCandidateEvaluator.IsActiveSourceStillValid(
                        _activeCaptureWindow, _activeCapturePid, _activeGameLabel, curPid, curProc) &&
                    curPid != _activeCapturePid)
                {
                    if (_sessionRecording)
                        await ToggleSessionRecordAsync();
                    else
                    {
                        _sourceLost = true;
                        await ToggleCaptureAsync(automatic: true);
                        ShowReplayStatus(T("Oyun penceresi kapandı. Otomatik kayıt seçiliyse yeniden açılmasını bekliyor.",
                                "Game window closed. Waiting for it to reopen if auto-capture is enabled."),
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                }
                else if (!_sessionRecording && _capture is { } session)
                {
                    if (session.BufferedDuration is not null || WindowsCapture.ForegroundWindow != _activeCaptureWindow)
                        _lastFreshFrame = Stopwatch.GetTimestamp();
                    else if (Stopwatch.GetElapsedTime(_lastFreshFrame) >= TimeSpan.FromSeconds(12) &&
                             _activeProfile is { Method: not CaptureMethod.Dxgi } resumeProfile)
                    {
                        var handle = _activeCaptureWindow;
                        var pid = _activeCapturePid;
                        await ToggleCaptureAsync(automatic: true);
                        if (!_shutdown.IsCancellationRequested && WindowsCapture.ProcessId(handle) == pid &&
                            WindowsCapture.ForegroundWindow == handle)
                        {
                            _selectedTarget = new WindowsCapture.CaptureWindow(handle, _activeGameLabel ?? "",
                                WindowsCapture.ProcessName(handle), pid);
                            await ToggleCaptureAsync(automatic: true, resumeProfile: resumeProfile);
                        }
                    }
                }
            }
            if (!_settings.EditorOnly && !_recovering && !_captureBusy && !_isFinalizing && !_onboardingActive)
            {
                var excluded = _windowSource?.Handle ?? 0;
                var remembered = _settings.AutoGame ? _settings.AutoGameProcess : null;
                var autoKnown = _settings.AutoKnownGames;
                var profiles = _gameProfiles;
                var globalMethodOk = _settings.Method != CaptureMethod.Dxgi;

                var candidates = await Task.Run(() => WindowsCapture.EnumerateCandidates(
                    excluded,
                    proc => autoKnown && GameCatalog.IsAutoDetectableGame(proc),
                    proc => remembered is not null && string.Equals(proc, remembered, StringComparison.OrdinalIgnoreCase),
                    proc => profiles.TryGetValue(proc, out var p) && p.AutoStart,
                    proc => profiles.TryGetValue(proc, out var p) ? p.Method != CaptureMethod.Dxgi : globalMethodOk),
                    _shutdown.Token);

                var decision = _candidateEvaluator.Evaluate(
                    candidates,
                    DateTimeOffset.UtcNow,
                    isShuttingDownOrRecovering: _shutdown.IsCancellationRequested || _recovering,
                    isEditorOnly: _settings.EditorOnly || EditorOnly.IsChecked == true,
                    isPausedByUser: _pausedByUser || _autoGamePaused,
                    isFullRecordingOrTransitioning: _sessionRecording || _captureBusy || _isFinalizing,
                    isReplayActive: _armed && _capture is not null,
                    autoCaptureEnabled: HasAutomaticGame,
                    ignoredProcesses: _settings.IgnoredProcesses);

                if (decision.Kind == CaptureDecisionKind.AttachAutoGame && decision.Candidate is { } match)
                {
                    _permissionDenied = false;
                    _sourceLost = false;
                    _detectedElevatedProcess = null;
                    _selectedTarget = new WindowsCapture.CaptureWindow(match.Handle, match.Title, match.ProcessName, match.ProcessId);
                    await ToggleCaptureAsync(automatic: true);
                }
                else if (decision.Kind == CaptureDecisionKind.PermissionDenied && !_armed && !_sessionRecording)
                {
                    _permissionDenied = true;
                    _detectedElevatedProcess = decision.Candidate?.Title;
                    UpdateHomeCoreVisuals();
                }
                else if (_permissionDenied && decision.Kind == CaptureDecisionKind.None)
                {
                    _permissionDenied = false;
                    _detectedElevatedProcess = null;
                    UpdateHomeCoreVisuals();
                }
            }
            if (_settings.AutoUpdates && !_armed && !_sessionRecording && !_captureBusy && DateTimeOffset.UtcNow >= _nextUpdateCheck)
                _ = CheckForUpdateAsync(manual: false);
            if (DateTimeOffset.UtcNow >= _nextQuotaCheck && _settings.AutoCleanup && _settings.QuotaBytes > 0 &&
                !_editing && !_galleryMutating && !_captureBusy && !_armed && !_sessionRecording)
                await EnforceStorageLimitAsync();
            if (_busy || _store is null || _settings.ImportFolder is not { } folder || _settings.ImportSince is not { } since)
                return;
            var known = _store.Snapshot().Select(clip => clip.ImportKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, retryAt) in _watchRetryAfter.ToArray())
                if (retryAt > DateTimeOffset.UtcNow)
                    known.Add(key);
                else
                    _watchRetryAfter.Remove(key);
            var files = await Task.Run(() =>
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint };
                if (!Directory.Exists(folder))
                    return Array.Empty<string>();
                var now = DateTime.UtcNow;
                return new DirectoryInfo(folder).EnumerateFiles("*.mp4", options)
                    .Where(file => file.LastWriteTimeUtc >= since.UtcDateTime &&
                        file.LastWriteTimeUtc <= now.AddSeconds(-3) && !known.Contains(ImportIdentity(file)))
                    .Take(8).Select(file => file.FullName).ToArray();
            }, _shutdown.Token);
            if (string.Equals(folder, _settings.ImportFolder, StringComparison.OrdinalIgnoreCase))
                await ImportFilesAsync(files, watched: true);
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ImportFolderLabel.ToolTip = T("Klip klasörü geçici olarak okunamadı. Yeniden denenecek.",
                "Clip folder is temporarily unreadable. Will retry.");
        }
        finally { _backgroundRunning = false; }
    }

    private async void TestClip_Click(object sender, RoutedEventArgs args) => await SaveReplayAsync(test: true);

    private async Task EditClipAsync(Clip clip, bool prepareDiscord = false)
    {
        if (_editing || _galleryMutating)
            return;
        if (clip.LocalRemovedAt is not null || !File.Exists(clip.FilePath))
        {
            StatusMessage.Text = T("Yerel video bulunamadı.", "Local video file not found.");
            return;
        }
        _editing = true;
        try
        {
            ShowWindow();
            var shareDir = Path.Combine(_clipsPath, T("Paylaşım", "Share"));
            var editor = new ClipEditor(clip, shareDir, _root, _settings.English,
                bookmarks => _store?.Change(clip.Id, current => current with { Bookmarks = bookmarks, KillCues = current.KillCues?.Where(c => bookmarks.Contains(c.Time)).ToArray() }), _settings.KillAlias) { Owner = this };
            if (prepareDiscord)
                editor.PrepareDiscordOnOpen();
            if (editor.ShowDialog() == true && editor.SavedPath is { } path)
            {
                if (editor.ReplaceRequested && _store is { } store && _archiveGate.Wait(0))
                {
                    try
                    {
                        var replaced = await Task.Run(() => store.ReplaceLocal(clip.Id, path, _clipsPath, editor.SavedBookmarks,
                            _settings.ArchiveFolder, editor.SavedCues));
                        if (replaced is not null)
                        {
                            RefreshLibrary(replaced.Id);
                            StatusMessage.Text = T("Yerel orijinal değiştirildi.", "Local original replaced.");
                            if (replaced.PendingArchiveFolder is { } folder)
                                _ = BackupClipsAsync([replaced], folder);
                            return;
                        }
                    }
                    finally { ReleaseArchiveGate(); }
                }
                var destination = Path.Combine(_clipsPath, $"{T("Kırpılmış klip", "Trimmed clip")}-{editor.SavedId:N}.mp4");
                File.Move(path, destination);
                await AddClipAsync(destination, clip.Name + T(" · Kırpılmış", " · Trimmed"), editor.SavedId, clip.Game, allowUpload: false, bookmarks: editor.SavedBookmarks, cues: editor.SavedCues);
                if (editor.ReplaceRequested)
                    StatusMessage.Text = T("Orijinal kullanımda veya korumalı. Düzenleme ayrı klip olarak kaydedildi.",
                        "The original is busy or protected. The edit was saved as a separate clip.");
            }
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) when (IsReplayError(error))
        {
            StatusMessage.Text = T("Klip düzenleyici işlemi tamamlanamadı. ", "Clip editor operation failed. ") + error.Message;
        }
        finally { _editing = false; }
    }
}
