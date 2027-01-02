using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using NAudio.CoreAudioApi;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private int _deviceRefresh;
    private CaptureAudio _loadedAudio = new();

    private sealed record InputDevice(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    private CaptureAudio ReadAudioControls() => new(
        MicrophoneDevice.SelectedItem is InputDevice input ? input.Id : _loadedAudio.MicrophoneId,
        (int)SystemGain.Value, (int)MicrophoneGain.Value);

    private async void RefreshMicrophones_Click(object sender, RoutedEventArgs args) =>
        await LoadAudioControlsAsync(ReadAudioControls());

    private void EnsureAudioControlsSeeded()
    {
        if (MicrophoneDevice.Items.Count > 0)
            return;
        var fallback = new InputDevice(_loadedAudio.MicrophoneId, T("Varsayılan aygıt", "Default microphone"));
        MicrophoneDevice.ItemsSource = new[] { fallback };
        MicrophoneDevice.SelectedIndex = 0;
    }

    private void RefreshMicrophonePlaceholderLanguage()
    {
        if (MicrophoneDevice.Items.Count == 0)
        {
            EnsureAudioControlsSeeded();
            return;
        }
        if (MicrophoneDevice.Items.Count == 1 && MicrophoneDevice.SelectedItem is InputDevice single && single.Id is null)
        {
            var label = AudioDeviceStatus.Text.Contains("0") || AudioDeviceStatus.Text.Contains("bulunamadı", StringComparison.OrdinalIgnoreCase) ||
                        AudioDeviceStatus.Text.Contains("No active", StringComparison.OrdinalIgnoreCase)
                ? T("Varsayılan aygıt (mikrofon bulunamadı)", "Default microphone (none detected)")
                : T("Varsayılan aygıt", "Default microphone");
            MicrophoneDevice.ItemsSource = new[] { new InputDevice(null, label) };
            MicrophoneDevice.SelectedIndex = 0;
            if (!string.IsNullOrEmpty(AudioDeviceStatus.Text))
                AudioDeviceStatus.Text = T("Etkin mikrofon bulunamadı.", "No active microphone.");
        }
    }

    private async Task LoadAudioControlsAsync(CaptureAudio? preferences)
    {
        _loadedAudio = preferences ?? new CaptureAudio();
        SystemGain.Value = Math.Clamp(_loadedAudio.SystemPercent, 0, 200);
        MicrophoneGain.Value = Math.Clamp(_loadedAudio.MicrophonePercent, 0, 200);
        var selectedId = _loadedAudio.MicrophoneId;
        var refresh = ++_deviceRefresh;
        var pending = new InputDevice(selectedId, T("Varsayılan aygıt", "Default microphone"));
        MicrophoneDevice.ItemsSource = new[] { pending };
        MicrophoneDevice.SelectedIndex = 0;
        try
        {
            var active = await Task.Run(() =>
            {
                using var enumerator = new MMDeviceEnumerator();
                var devices = new List<InputDevice>();
                foreach (var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                    using (endpoint)
                        devices.Add(new InputDevice(endpoint.ID, endpoint.FriendlyName));
                return devices;
            }, _shutdown.Token);
            if (refresh != _deviceRefresh || _shutdown.IsCancellationRequested)
                return;
            var available = active.Count;
            var defaultLabel = available == 0
                ? T("Varsayılan aygıt (mikrofon bulunamadı)", "Default microphone (none detected)")
                : T("Varsayılan mikrofon", "Default microphone");
            active.Insert(0, new InputDevice(null, defaultLabel));
            if (selectedId is not null && !active.Any(item => item.Id == selectedId))
                active.Add(new InputDevice(selectedId, T("Seçilen mikrofon bağlı değil", "Selected microphone disconnected")));
            MicrophoneDevice.ItemsSource = active;
            MicrophoneDevice.SelectedItem = active.First(item => item.Id == selectedId);
            AudioDeviceStatus.Text = available == 0 ? T("Etkin mikrofon bulunamadı.", "No active microphone.") :
                T($"{available} etkin mikrofon", $"{available} active microphone(s)");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested) { }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Trace.WriteLine(error.Message);
            var fallback = new InputDevice(selectedId, T("Varsayılan aygıt (mikrofon bulunamadı)", "Default microphone (none detected)"));
            MicrophoneDevice.ItemsSource = new[] { fallback };
            MicrophoneDevice.SelectedIndex = 0;
            AudioDeviceStatus.Text = T("Ses aygıtları okunamadı.", "Could not read audio devices.");
        }
    }
}
