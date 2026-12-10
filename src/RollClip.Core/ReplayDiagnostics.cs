using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace RollClip.Core;

// A session report. Only fixed labels, numeric measurements and known error categories are exported.
public sealed class ReplayDiagnostics
{
    private const string Unmeasured = "Not measured";
    private string _captureStatus = "Not attempted";
    private string _source = "Not set";
    private string _encoder = "Not set";
    private (int Width, int Height, int Fps)? _videoFormat;
    private string? _fallback;
    private string? _captureError;
    private string _saveStatus = "Not attempted";
    private string _trigger = "Not attempted";
    private string? _saveError;
    private TimeSpan? _saveTime;
    private Guid? _clipId;
    private long _mp4ReadyAt;
    private TimeSpan? _duration;
    private UploadState? _uploadState;
    private TimeSpan? _linkTime;
    private string? _uploadError;

    public void BeginCapture()
    {
        _captureStatus = "Starting";
        _source = _encoder = "Not set";
        _fallback = _captureError = null;
        _videoFormat = null;
    }

    public void CaptureStarted(string source, string encoder, string fallbackDetails,
        (int Width, int Height, int Fps)? videoFormat = null)
    {
        _captureStatus = "Ready";
        _source = source is "Windows Graphics Capture" or "Windows GDI" or "DXGI · Output 0" ? source : "Unknown";
        _encoder = encoder is "NVIDIA NVENC" or "AMD AMF" or "Intel Quick Sync" or "Media Foundation" ? encoder : "Unknown";
        _videoFormat = videoFormat;
        _fallback = FallbackReason(fallbackDetails);
    }

    public void CaptureStopped() => _captureStatus = "Stopped";

    public void CaptureFailed(Exception error, string fallbackDetails = "")
    {
        _captureStatus = "Failed";
        _captureError = CaptureError(error);
        _fallback = FallbackReason(fallbackDetails) ?? _fallback;
    }

    public void BeginSave(bool viaHotkey, string hotkey = "F8")
    {
        _trigger = viaHotkey ? hotkey : "Save clip button or tray";
        _saveStatus = "Preparing MP4";
        _saveError = null;
        _saveTime = null;
    }

    public void Mp4Ready(Guid id, long saveStartedAt, long readyAt)
    {
        _saveStatus = "MP4 ready";
        _saveTime = Stopwatch.GetElapsedTime(saveStartedAt, readyAt);
        _clipId = id;
        _mp4ReadyAt = readyAt;
        _duration = _linkTime = null;
        _uploadState = null;
        _uploadError = null;
    }

    public void SaveFailed(Exception error, bool mp4Ready)
    {
        _saveStatus = mp4Ready ? "MP4 ready, failed to add to library" : "Failed";
        _saveError = CaptureError(error);
    }

    public void ClipChanged(Clip clip, long changedAt)
    {
        if (_clipId != clip.Id)
            return;
        _duration = clip.Duration;
        _uploadState = clip.State;
        _uploadError = clip.Error is null ? null : UploadError(clip.Error);
        if (clip.State == UploadState.Uploaded && _linkTime is null)
            _linkTime = Stopwatch.GetElapsedTime(_mp4ReadyAt, changedAt);
    }

    public string BuildReport(Version version, bool hotkeyRegistered, string hotkey = "F8")
    {
        var shareStatus = _uploadState switch
        {
            UploadState.Local => "Upload not started",
            UploadState.Queued => "Queued",
            UploadState.Uploading => "Uploading",
            UploadState.Uploaded => "Link ready",
            UploadState.Failed => "Failed",
            _ => "No upload info"
        };

        var format = _videoFormat is { } video
            ? FormattableString.Invariant($"{video.Width}x{video.Height} @ {video.Fps} FPS")
            : "Not set";
        return string.Join(Environment.NewLine,
            $"RollClip {version.ToString(3)} · Diagnostics report",
            $"Capture status: {_captureStatus}",
            $"Capture method: {_source}",
            $"Encoder: {_encoder}",
            $"Recording format: {format}",
            $"Fallback reason: {_fallback ?? "None"}",
            $"Capture error: {_captureError ?? "None"}",
            $"{hotkey} shortcut: {(hotkeyRegistered ? "Active" : "Inactive")}",
            $"Latest clip save: {_saveStatus}",
            $"Trigger: {_trigger}",
            $"Clip save error: {_saveError ?? "None"}",
            $"Trigger → MP4 ready: {Seconds(_saveTime)}",
            $"Latest clip duration: {Seconds(_duration)}",
            $"Latest clip share status: {shareStatus}",
            $"MP4 ready → share link ready: {Seconds(_linkTime)}",
            $"Upload error: {_uploadError ?? "None"}");
    }

    private static string Seconds(TimeSpan? time) => time is { } measured
        ? measured.TotalSeconds.ToString("F2", CultureInfo.InvariantCulture) + " s"
        : Unmeasured;

    private static string CaptureError(Exception error) => error switch
    {
        OperationCanceledException => "The operation timed out or was cancelled.",
        UnauthorizedAccessException => "Windows denied access to the file or device.",
        IOException => "Local file or library operation could not be completed.",
        COMException or Win32Exception => "Windows device or capture process could not be started.",
        CaptureException => KnownCaptureReason(error.Message) ?? "Capture engine reported an error.",
        _ => "Capture operation could not be completed."
    };

    private static string? FallbackReason(string details) => string.IsNullOrWhiteSpace(details)
        ? null
        : KnownCaptureReason(details) ?? "Previous capture or encoding method could not be started.";

    private static string? KnownCaptureReason(string message)
    {
        if (message.Contains("Failed to create D3D11VA device", StringComparison.OrdinalIgnoreCase))
            return "Direct3D 11 capture device could not be opened.";
        if (message.Contains("nvencodeapi64.dll", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("No capable devices found", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("minimum required Nvidia driver", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA NVENC device or driver was unavailable.";
        if (message.Contains("First frames did not arrive in time", StringComparison.Ordinal) ||
            message.Contains("İlk kareler zamanında gelmedi", StringComparison.Ordinal))
            return "First frames did not arrive in time from the selected window.";
        if (message.StartsWith("Could not save MP4.", StringComparison.Ordinal) ||
            message.StartsWith("MP4 kaydedilemedi.", StringComparison.Ordinal))
            return "Capture engine could not write the MP4 file.";

        return message switch
        {
            "Select an open, non-minimized window." or "Açık ve küçültülmemiş bir pencere seçin."
                => "No open window was selected for capture.",
            "Could not save capture settings." or "Kayıt ayarları kaydedilemedi."
                => "Could not save capture settings.",
            "FFmpeg not found. Use the full RollClip package from GitHub Releases."
                or "FFmpeg bulunamadı. GitHub Actions'taki tam RollClip ZIP paketini kullanın."
                => "Capture engine was not found inside the package.",
            "Could not start FFmpeg." or "FFmpeg başlatılamadı."
                => "Capture engine could not be started.",
            "Unsupported Windows audio device PCM format." or "Windows ses aygıtının PCM biçimi desteklenmiyor."
                => "Windows audio device format is not supported.",
            "Wait for the first replay segment to finish." or "İlk kayıt parçasının tamamlanmasını bekleyin."
                => "Replay buffer has not started filling yet.",
            "No new frames from the window. Restore the window."
                or "Windows video stream stopped."
                or "Pencereden yeni görüntü gelmiyor. Pencereyi geri açın."
                or "Windows görüntü akışı durdu."
                => "Video stream stopped from the selected window.",
            "Could not read replay segment timing." or "Kayıt parçasının zaman bilgisi okunamadı."
                => "Could not read replay segment timing.",
            _ => null
        };
    }

    private static string UploadError(string message)
    {
        var fields = message.Split(' ', 4);
        if (fields is ["Litterbox" or "Gofile" or "Catbox", "HTTP", var code, _] &&
            int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var status) &&
            status is >= 400 and <= 599)
            return $"Upload service returned HTTP {status}.";

        return message switch
        {
            "Could not connect to the upload service." or "Yükleme servisine bağlanılamadı."
                => "Could not connect to the upload service.",
            "Upload timed out." or "Yükleme zaman aşımına uğradı."
                => "Upload timed out.",
            "Could not read the local video file." or "Yerel video dosyası okunamadı."
                => "Could not read the local video file.",
            "Litterbox 1 GB file limit exceeded." or "Litterbox'ın 1 GB dosya sınırı aşıldı."
                => "Upload service file size limit exceeded.",
            "Service did not return a valid share link." or "Servis geçerli bir paylaşım bağlantısı döndürmedi."
                => "Service did not return a valid share link.",
            _ => "Upload attempt failed."
        };
    }
}
