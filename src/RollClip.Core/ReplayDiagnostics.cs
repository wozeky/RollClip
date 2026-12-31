using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace RollClip.Core;

// A session report. Only fixed labels, numeric measurements and known error categories are exported.
public sealed class ReplayDiagnostics
{
    private const string Unmeasured = "Not measured";
    private readonly object _gate = new();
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

    private string _bufferStorage = "Not set";

    public void BeginCapture()
    {
        lock (_gate)
        {
            _captureStatus = "Starting";
            _source = _encoder = _bufferStorage = "Not set";
            _fallback = _captureError = null;
            _videoFormat = null;
        }
    }

    public void CaptureStarted(string source, string encoder, string fallbackDetails,
        (int Width, int Height, int Fps)? videoFormat = null, string? bufferStorage = null)
    {
        lock (_gate)
        {
            _captureStatus = "Ready";
            _source = source is "Windows Graphics Capture" or "Windows GDI" || DisplayTopology.IsValidSourceLabel(source)
                ? source : "Unknown";
            _encoder = encoder is "NVIDIA NVENC" or "AMD AMF" or "Intel Quick Sync" or "Media Foundation" ? encoder : "Unknown";
            _videoFormat = videoFormat;
            if (!string.IsNullOrWhiteSpace(bufferStorage))
                _bufferStorage = bufferStorage;
            _fallback = FallbackReason(fallbackDetails);
        }
    }

    public void BufferStorageChanged(ReplayBufferStorage storage, ReplayBufferReason reason)
    {
        lock (_gate)
            _bufferStorage = $"{storage} ({reason})";
    }

    public void CaptureStopped()
    {
        lock (_gate)
            _captureStatus = "Stopped";
    }

    public void CaptureFailed(Exception error, string fallbackDetails = "")
    {
        lock (_gate)
        {
            _captureStatus = "Failed";
            _captureError = CaptureError(error);
            _fallback = FallbackReason(fallbackDetails) ?? _fallback;
        }
    }

    public void BeginSave(bool viaHotkey, string hotkey = "F8")
    {
        lock (_gate)
        {
            _trigger = viaHotkey ? SanitizeHotkey(hotkey) : "Save clip button or tray";
            _saveStatus = "Preparing MP4";
            _saveError = null;
            _saveTime = null;
        }
    }

    public void Mp4Ready(Guid id, long saveStartedAt, long readyAt)
    {
        lock (_gate)
        {
            _saveStatus = "MP4 ready";
            _saveTime = Stopwatch.GetElapsedTime(saveStartedAt, readyAt);
            _clipId = id;
            _mp4ReadyAt = readyAt;
            _duration = _linkTime = null;
            _uploadState = null;
            _uploadError = null;
        }
    }

    public void SaveFailed(Exception error, bool mp4Ready)
    {
        lock (_gate)
        {
            _saveStatus = mp4Ready ? "MP4 ready, failed to add to library" : "Failed";
            _saveError = CaptureError(error);
        }
    }

    public void ClipChanged(Clip clip, long changedAt)
    {
        lock (_gate)
        {
            if (_clipId != clip.Id)
                return;
            _duration = clip.Duration;
            _uploadState = clip.State;
            _uploadError = clip.Error is null ? null : UploadError(clip.Error);
            if (clip.State == UploadState.Uploaded && _linkTime is null)
                _linkTime = Stopwatch.GetElapsedTime(_mp4ReadyAt, changedAt);
        }
    }

    public string BuildReport(Version version, bool hotkeyRegistered, string hotkey = "F8")
    {
        ArgumentNullException.ThrowIfNull(version);
        var formattedVersion = FormattableString.Invariant($"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}");
        var safeHotkey = SanitizeHotkey(hotkey);

        lock (_gate)
        {
            var shareStatus = _uploadState switch
            {
                UploadState.Local => "Upload not started",
                UploadState.Queued => "Queued",
                UploadState.Uploading => "Uploading",
                UploadState.Uploaded => "Link ready",
                UploadState.Failed => "Failed",
                UploadState.Cancelled => "Cancelled",
                _ => "No upload info"
            };

            var format = _videoFormat is { } video
                ? FormattableString.Invariant($"{video.Width}x{video.Height} @ {video.Fps} FPS")
                : "Not set";
            var coreEngine = BloodEngine.IsActive
                ? "Blood Native Core (ABI v1)"
                : "C# Managed Fallback";
            return string.Join(Environment.NewLine,
                $"RollClip {formattedVersion} · Diagnostics report",
                $"Core engine: {coreEngine}",
                $"Capture status: {_captureStatus}",
                $"Capture method: {_source}",
                $"Encoder: {_encoder}",
                $"Recording format: {format}",
                $"Replay buffer: {_bufferStorage}",
                $"Fallback reason: {_fallback ?? "None"}",
                $"Capture error: {_captureError ?? "None"}",
                $"{safeHotkey} shortcut: {(hotkeyRegistered ? "Active" : "Inactive")}",
                $"Latest clip save: {_saveStatus}",
                $"Trigger: {_trigger}",
                $"Clip save error: {_saveError ?? "None"}",
                $"Trigger → MP4 ready: {Seconds(_saveTime)}",
                $"Latest clip duration: {Seconds(_duration)}",
                $"Latest clip share status: {shareStatus}",
                $"MP4 ready → share link ready: {Seconds(_linkTime)}",
                $"Upload error: {_uploadError ?? "None"}");
        }
    }

    private static string SanitizeHotkey(string? hotkey)
    {
        if (string.IsNullOrWhiteSpace(hotkey))
            return "F8";
        var trimmed = hotkey.Trim();
        return trimmed.Length <= 24 && trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or ' ')
            ? trimmed
            : "Custom";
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
        var lines = message.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (ClassifyCaptureLine(lines[i]) is { } matched)
                return matched;
        }
        return ClassifyCaptureLine(message.Trim());
    }

    private static string? ClassifyCaptureLine(string line)
    {
        var separator = line.IndexOf(" · ", StringComparison.Ordinal);
        var normalized = separator >= 0 ? line[(separator + 3)..].Trim() : line;

        if (normalized.Contains("Failed to create D3D11VA device", StringComparison.OrdinalIgnoreCase))
            return "Direct3D 11 capture device could not be opened.";
        if (normalized.Contains("nvencodeapi64.dll", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("No capable devices found", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("minimum required Nvidia driver", StringComparison.OrdinalIgnoreCase))
            return "NVIDIA NVENC device or driver was unavailable.";
        if (normalized.Contains("First frames did not arrive in time", StringComparison.Ordinal))
            return "First frames did not arrive in time from the selected window.";
        if (normalized.Contains("hardware H.264", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("donanım H.264", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("could not be started without downgrading", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("kalitesi düşürülmeden başlatılamadı", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains("4096", StringComparison.Ordinal))
            return "Selected recording quality was not accepted by available encoders.";
        if (normalized.StartsWith("Could not save MP4.", StringComparison.Ordinal))
            return "Capture engine could not write the MP4 file.";
        if (normalized.StartsWith("Could not start audio source.", StringComparison.Ordinal) ||
            normalized.StartsWith("Could not capture the selected game's audio.", StringComparison.Ordinal) ||
            normalized.StartsWith("Could not read the window's process ID for audio.", StringComparison.Ordinal) ||
            normalized.StartsWith("Could not start game audio.", StringComparison.Ordinal))
            return "Windows audio capture source could not be started.";

        return normalized switch
        {
            "Select an open, non-minimized window."
                => "No open window was selected for capture.",
            "Launcher or anti-cheat windows cannot be captured."
                => "Launcher or anti-cheat window was excluded from capture.",
            "The selected game window closed."
                => "Selected game window closed during capture.",
            "Could not save capture settings."
                => "Could not save capture settings.",
            "FFmpeg not found. Use the full RollClip package from GitHub Releases."
                => "Capture engine was not found inside the package.",
            "Could not start FFmpeg."
                => "Capture engine could not be started.",
            "Unsupported Windows audio device PCM format."
                => "Windows audio device format is not supported.",
            "Wait for the first replay segment to finish."
                => "Replay buffer has not started filling yet.",
            "No new frames from the window. Restore the window."
                or "Windows video stream stopped."
                => "Video stream stopped from the selected window.",
            "Could not read replay segment timing."
                => "Could not read replay segment timing.",
            _ => null
        };
    }

    private static string UploadError(string message)
    {
        const string fallbackSuffix = " Fallback service queued.";
        var normalized = message.EndsWith(fallbackSuffix, StringComparison.Ordinal)
            ? message[..^fallbackSuffix.Length]
            : message;

        var fields = normalized.Split(' ', 4);
        if (fields is ["Litterbox" or "Gofile" or "Catbox", "HTTP", var code, _] &&
            int.TryParse(code, NumberStyles.None, CultureInfo.InvariantCulture, out var status) &&
            status is >= 400 and <= 599)
            return $"Upload service returned HTTP {status}.";

        return normalized switch
        {
            "Could not connect to the upload service." or "Yükleme servisine bağlanılamadı."
                => "Could not connect to the upload service.",
            "Upload timed out." or "Yükleme zaman aşımına uğradı."
                => "Upload timed out.",
            "Could not read the local video file." or "Yerel video dosyası okunamadı."
                => "Could not read the local video file.",
            "File is empty."
                => "Local video file is empty.",
            "Litterbox 1 GB file limit exceeded." or "Litterbox'ın 1 GB dosya sınırı aşıldı."
                or "Catbox 200 MB file limit exceeded."
                => "Upload service file size limit exceeded.",
            "Service did not return a valid share link." or "Servis geçerli bir paylaşım bağlantısı döndürmedi."
                or "Could not read Gofile response."
                => "Service did not return a valid share link.",
            "Gofile rejected the upload."
                => "Upload service rejected the upload.",
            "Upload service not found."
                => "Upload service was not configured.",
            "Upload interrupted while closing the app." or "Upload interrupted. You can retry."
                => "Upload was interrupted before completion.",
            _ => "Upload attempt failed."
        };
    }
}
