using System.IO;
using System.Text.Json;
using System.Windows;
using RollClip.Core;
using Forms = System.Windows.Forms;

namespace RollClip.App;

public partial class MainWindow
{
    private Dictionary<string, CaptureProfile> _gameProfiles = new(StringComparer.OrdinalIgnoreCase);
    private string? _activeGameLabel;
    private string T(string turkish, string english) => EnglishUi.Choose(_settings.English, turkish, english);
    private string GameProfilesPath => Path.Combine(_root, "game-profiles.json");
    private CaptureMethod SelectedCaptureMethod => CaptureMethodChoice.SelectedIndex is >= 0 and <= 3
        ? (CaptureMethod)CaptureMethodChoice.SelectedIndex : CaptureMethod.Auto;
    private bool HasAutomaticGame => !_settings.EditorOnly && EditorOnly.IsChecked != true &&
        (_settings.AutoGame || _settings.AutoKnownGames || _gameProfiles.Values.Any(profile => profile.AutoStart));

    private void LoadGameProfiles()
    {
        try
        {
            if (AtomicJson.Read<Dictionary<string, CaptureProfile>>(GameProfilesPath) is { } saved)
                _gameProfiles = new(saved, StringComparer.OrdinalIgnoreCase);
            RefreshGameProfiles();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            StatusMessage.Text = EnglishUi.Choose(_settings.English, "Oyun profilleri okunamadı.", "Could not read game profiles.");
        }
    }

    private RecordingQuality SelectedRecordingQuality => RecordingQualityChoice.SelectedIndex is >= 0 and <= 3
        ? (RecordingQuality)RecordingQualityChoice.SelectedIndex : RecordingQuality.High;

    private CustomRecordingSettings ReadCustomRecordingSettings()
    {
        var resolution = CustomResolutionChoice.SelectedIndex is >= 0 and <= 4
            ? (RecordingResolution)CustomResolutionChoice.SelectedIndex : RecordingResolution.P1080;
        var fps = CustomFpsChoice.SelectedIndex is >= 0 and < 4
            ? CustomRecordingSettings.FpsOptions[CustomFpsChoice.SelectedIndex] : 60;
        int? bitrate = null;
        if (CustomBitrateMode.SelectedIndex == 1 &&
            int.TryParse(CustomBitrateBox.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) &&
            parsed is >= CustomRecordingSettings.MinManualMbps and <= CustomRecordingSettings.MaxManualMbps)
            bitrate = parsed;
        return new CustomRecordingSettings(resolution, fps, bitrate);
    }

    private void ApplyCustomQualityControls(CustomRecordingSettings? custom)
    {
        var normalized = (custom ?? CustomRecordingSettings.Default).Normalize();
        CustomResolutionChoice.SelectedIndex = (int)normalized.Resolution;
        CustomFpsChoice.SelectedIndex = normalized.Fps switch { 30 => 0, 120 => 2, 144 => 3, _ => 1 };
        if (normalized.BitrateMbps is { } manual)
        {
            CustomBitrateMode.SelectedIndex = 1;
            CustomBitrateBox.Text = manual.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            CustomBitrateMode.SelectedIndex = 0;
            CustomBitrateBox.Text = RecordingFormat.Resolve(RecordingQuality.Custom, normalized)
                .Mbps.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        UpdateQualitySummary();
    }

    private void RecordingQuality_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args) =>
        UpdateQualitySummary();

    private void CustomQuality_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args) =>
        UpdateQualitySummary();

    private void CustomBitrate_Changed(object sender, System.Windows.Controls.TextChangedEventArgs args) =>
        UpdateQualitySummary();

    private void ReplayBuffer_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs args) =>
        UpdateReplayBufferSummary();

    private void ManualRamLimit_Changed(object sender, System.Windows.Controls.TextChangedEventArgs args) =>
        UpdateReplayBufferSummary();

    private ReplayBufferSettings ReadReplayBufferSettings()
    {
        var mode = ReplayBufferModeChoice.SelectedIndex is >= 0 and <= 2
            ? (ReplayBufferMode)ReplayBufferModeChoice.SelectedIndex
            : ReplayBufferMode.Auto;
        int? manualMb = null;
        if (mode != ReplayBufferMode.Disk && RamLimitModeChoice.SelectedIndex == 1 &&
            int.TryParse(ManualRamLimitBox.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed) &&
            parsed is >= ReplayBufferSettings.MinManualRamLimitMb and <= ReplayBufferSettings.MaxManualRamLimitMb)
        {
            manualMb = parsed;
        }
        return new ReplayBufferSettings(mode, manualMb);
    }

    private void ApplyReplayBufferControls(ReplayBufferMode mode, int? manualRamLimitMb)
    {
        var normalized = new ReplayBufferSettings(mode, manualRamLimitMb).Normalize();
        ReplayBufferModeChoice.SelectedIndex = (int)normalized.Mode;
        if (normalized.ManualRamLimitMb is { } manual)
        {
            RamLimitModeChoice.SelectedIndex = 1;
            ManualRamLimitBox.Text = manual.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            RamLimitModeChoice.SelectedIndex = 0;
            var dynamicMb = (int)(ReplayBufferPlanner.ConfiguredBudgetBytes(ReplayBufferSettings.Default, SystemMemory.Query()) >> 20);
            ManualRamLimitBox.Text = dynamicMb.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        UpdateReplayBufferSummary();
    }

    private void UpdateReplayBufferSummary()
    {
        if (ReplayBufferModeChoice is null || RamLimitModeChoice is null || ReplayBufferEstimateText is null)
            return;
        var mode = ReplayBufferModeChoice.SelectedIndex is >= 0 and <= 2
            ? (ReplayBufferMode)ReplayBufferModeChoice.SelectedIndex
            : ReplayBufferMode.Auto;
        var usesRam = mode != ReplayBufferMode.Disk;
        if (RamLimitModePanel is not null)
            RamLimitModePanel.IsEnabled = usesRam;
        var isManual = usesRam && RamLimitModeChoice.SelectedIndex == 1;
        if (ManualRamLimitPanel is not null)
            ManualRamLimitPanel.Visibility = isManual ? Visibility.Visible : Visibility.Collapsed;
        ManualRamLimitBox.IsEnabled = isManual;

        var quality = SelectedRecordingQuality;
        var custom = quality == RecordingQuality.Custom ? ReadCustomRecordingSettings() : null;
        var format = RecordingFormat.Resolve(quality, custom);
        var seconds = _selectedReplaySeconds;
        var maxShortcut = (_settings.Shortcuts ?? []).Select(item => item.Seconds).DefaultIfEmpty().Max();
        var retention = Math.Max(seconds, maxShortcut);
        if (AutoKills?.IsChecked == true && KillThreshold?.SelectedIndex >= 3 && KillLength?.SelectedIndex == 2)
            retention = Math.Max(retention, AceTracker.RoundSeconds);
        var audioTracks = (DesktopAudio?.IsChecked == true || GameOnlyAudio?.IsChecked == true ? 1 : 0) +
            (Microphone?.IsChecked == true && !_micMuted ? 1 : 0);
        // Estimate just this clip from real video bitrate + active audio tracks (returns "—" if unknown).
        if (ClipSizeEstimate is not null)
        {
            double? videoMbps = _capture is { BitrateMbps: > 0 } live ? live.BitrateMbps : (format.Mbps > 0 ? format.Mbps : null);
            ClipSizeEstimate.Text = ReplayDurations.FormatEstimate(seconds, videoMbps, audioTracks);
        }
        var bufferSettings = ReadReplayBufferSettings();
        var memory = SystemMemory.Query();
        var plan = ReplayBufferPlanner.Plan(bufferSettings, retention, format.Mbps, audioTracks, memory);
        ReplayBufferEstimateText.Text = ReplayBufferPlanner.DescribePlan(plan, bufferSettings, format.Mbps, memory, _settings.English);
    }

    private void UpdateQualitySummary()
    {
        if (RecordingQualityChoice is null || CustomQualityPanel is null || QualitySpecReadout is null)
            return;
        var quality = SelectedRecordingQuality;
        var isCustom = quality == RecordingQuality.Custom;
        CustomQualityPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        var isManual = CustomBitrateMode.SelectedIndex == 1;
        CustomBitrateBox.IsEnabled = isManual;
        if (CustomBitrateManualPanel is not null)
            CustomBitrateManualPanel.Visibility = isManual ? Visibility.Visible : Visibility.Collapsed;

        var custom = isCustom ? ReadCustomRecordingSettings() : null;
        QualitySpecReadout.Text = quality switch
        {
            RecordingQuality.High => "1080p60",
            RecordingQuality.Balanced => "1080p30",
            RecordingQuality.Light => "720p30",
            _ => RecordingFormat.FormatSummary(quality, custom, _settings.English)
        };
        UpdateReplayBufferSummary();
        if (!isCustom || CustomQualityHint is null)
            return;
        var resolved = RecordingFormat.Resolve(RecordingQuality.Custom, custom);
        var resText = RecordingFormat.ResolutionLabel(custom!.Resolution, _settings.English);
        var bitrateText = custom.BitrateMbps is { } manual
            ? $"{manual} Mbps"
            : custom.Resolution == RecordingResolution.Native
                ? T("Otomatik (pencere boyutuna göre ölçeklenir)", "Auto (scales to window size)")
                : T($"Otomatik (~{resolved.Mbps} Mbps)", $"Auto (~{resolved.Mbps} Mbps)");
        CustomQualityHint.Text = T(
            $"{resText} · {custom.Fps} FPS · {bitrateText}. Kaynak çözünürlüğün üstüne büyütme yapılmaz; en-boy oranı korunur.",
            $"{resText} · {custom.Fps} FPS · {bitrateText}. Never upscales above source resolution; aspect ratio preserved.");
    }

    private CaptureProfile ProfileFor(nint window)
    {
        var process = WindowsCapture.ProcessName(window);
        if (process is not null && _gameProfiles.TryGetValue(process, out var profile))
            return profile;
        return new CaptureProfile(_settings.Quality, _settings.ReplaySeconds, _settings.DesktopAudio,
            _settings.Microphone, _settings.GameOnlyAudio, _settings.Method, _settings.Game, Audio: _settings.Audio,
            Custom: _settings.Quality == RecordingQuality.Custom ? _settings.CustomQuality : null,
            DxgiOutputIndex: _settings.DxgiOutputIndex);
    }

    private bool CanStartAutomatically(nint window)
    {
        var process = WindowsCapture.ProcessName(window);
        if (process is null || CaptureTargets.IsExcluded(process))
            return false;
        if (_gameProfiles.TryGetValue(process, out var profile))
            return profile.AutoStart && profile.Method != CaptureMethod.Dxgi;
        if (_settings.Method == CaptureMethod.Dxgi)
            return false;
        if (_settings.AutoGame && string.Equals(process, _settings.AutoGameProcess, StringComparison.OrdinalIgnoreCase))
            return true;
        return _settings.AutoKnownGames && GameCatalog.IsAutoDetectableGame(process);
    }

    private void RefreshGameProfiles(string? selected = null)
    {
        GameProfilesChoice.ItemsSource = _gameProfiles.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        GameProfilesChoice.SelectedItem = selected;
    }

    private void SaveGameProfile_Click(object sender, RoutedEventArgs args)
    {
        var target = _selectedTarget;
        var process = WindowsCapture.ProcessName(target?.Handle ?? 0);
        if (process is null || CaptureTargets.IsExcluded(process))
        {
            StatusMessage.Text = EnglishUi.Choose(_settings.English, "Önce ana ekrandan bir oyun penceresi seçin.", "Select a game window on the home screen first.");
            return;
        }
        var quality = SelectedRecordingQuality;
        if (quality == RecordingQuality.Custom && CustomBitrateMode.SelectedIndex == 1 &&
            (!int.TryParse(CustomBitrateBox.Text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var manualMbps) ||
             manualMbps is < CustomRecordingSettings.MinManualMbps or > CustomRecordingSettings.MaxManualMbps))
        {
            StatusMessage.Text = T(
                $"Bit hızı {CustomRecordingSettings.MinManualMbps}–{CustomRecordingSettings.MaxManualMbps} Mbps arasında olmalıdır.",
                $"Bitrate must be between {CustomRecordingSettings.MinManualMbps} and {CustomRecordingSettings.MaxManualMbps} Mbps.");
            return;
        }
        var custom = quality == RecordingQuality.Custom ? ReadCustomRecordingSettings() : null;
        var label = string.IsNullOrWhiteSpace(GameName.Text)
            ? GameCatalog.ResolveDisplayName(process) ?? target!.Title
            : GameName.Text.Trim();
        var updated = new Dictionary<string, CaptureProfile>(_gameProfiles, StringComparer.OrdinalIgnoreCase)
        {
            [process] = new(quality, _selectedReplaySeconds,
                DesktopAudio.IsChecked == true, Microphone.IsChecked == true, GameOnlyAudio.IsChecked == true,
                SelectedCaptureMethod, label, AutoGame.IsChecked == true, ReadAudioControls(), custom,
                SelectedDxgiOutputIndex)
        };
        StoreGameProfiles(updated, process);
    }

    private void LoadGameProfile_Click(object sender, RoutedEventArgs args)
    {
        if (GameProfilesChoice.SelectedItem is not string process || !_gameProfiles.TryGetValue(process, out var profile))
            return;
        RecordingQualityChoice.SelectedIndex = Enum.IsDefined(profile.Quality) ? (int)profile.Quality : 0;
        ApplyCustomQualityControls(profile.Custom ?? _settings.CustomQuality);
        SelectReplayDuration(ReplayDurations.Options.Contains(profile.Seconds) ? profile.Seconds : ReplayDurations.Default, commit: false);
        DesktopAudio.IsChecked = profile.DesktopAudio;
        Microphone.IsChecked = profile.Microphone;
        GameOnlyAudio.IsChecked = profile.GameOnlyAudio;
        AutoGame.IsChecked = profile.AutoStart;
        CaptureMethodChoice.SelectedIndex = Enum.IsDefined(profile.Method) ? (int)profile.Method : 0;
        RefreshDisplays(profile.DxgiOutputIndex);
        GameName.Text = profile.Label ?? "";
        _ = LoadAudioControlsAsync(profile.Audio);
        StatusMessage.Text = EnglishUi.Choose(_settings.English, $"Profil yüklendi · {process}", $"Profile loaded · {process}");
    }

    private void RemoveGameProfile_Click(object sender, RoutedEventArgs args)
    {
        if (GameProfilesChoice.SelectedItem is not string process)
            return;
        var updated = new Dictionary<string, CaptureProfile>(_gameProfiles, StringComparer.OrdinalIgnoreCase);
        updated.Remove(process);
        StoreGameProfiles(updated);
    }

    private void StoreGameProfiles(Dictionary<string, CaptureProfile> updated, string? selected = null)
    {
        try
        {
            AtomicJson.Write(GameProfilesPath, updated);
            _gameProfiles = updated;
            RefreshGameProfiles(selected);
            StatusMessage.Text = EnglishUi.Choose(_settings.English, "Oyun profilleri kaydedildi.", "Game profiles saved.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusMessage.Text = EnglishUi.Choose(_settings.English, "Oyun profilleri kaydedilemedi.", "Could not save game profiles.");
        }
    }

    // Windows sağ alt köşe bildirimleri (balloon/toast) kaldırıldı; durum yalnızca uygulama içinde gösterilir.
    private void NotifyStatus(string message, Forms.ToolTipIcon icon = Forms.ToolTipIcon.Info)
    {
        _ = icon;
        if (!string.IsNullOrWhiteSpace(message))
            StatusMessage.Text = message;
    }

    private void NotifyClipSaved(bool test)
    {
        var text = EnglishUi.Choose(_settings.English, "MP4 hazır. Klip diske kaydedildi.", "MP4 ready. Clip saved to disk.");
        StatusMessage.Text = text;
        if (!test && _settings.SaveSound)
            UiSounds.PlayClipSaved();
    }
}
