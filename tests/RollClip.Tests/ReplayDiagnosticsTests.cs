using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class ReplayDiagnosticsTests
{
    private static readonly Version Version = new(1, 2, 3);

    [Fact]
    public void ReportsSeparateTimingsAndTracksOnlyTheLatestSavedClip()
    {
        var report = new ReplayDiagnostics();
        var clip = MakeClip();
        var startedAt = Stopwatch.GetTimestamp();
        var readyAt = startedAt + Stopwatch.Frequency;
        report.BeginCapture();
        report.CaptureStarted("Windows Graphics Capture", "AMD AMF", "", (1920, 1080, 60));
        report.BeginSave(viaHotkey: true);
        report.Mp4Ready(clip.Id, startedAt, readyAt);
        report.ClipChanged(clip, readyAt);
        report.ClipChanged(clip with { Id = Guid.NewGuid(), State = UploadState.Uploaded }, readyAt + Stopwatch.Frequency);

        Assert.Contains("Latest clip share status: Queued", report.BuildReport(Version, true));
        Assert.Contains("MP4 ready → share link ready: Not measured", report.BuildReport(Version, true));

        report.ClipChanged(clip with { State = UploadState.Uploaded, ShareUrl = "https://example.test/private" },
            readyAt + 4 * Stopwatch.Frequency);
        var result = report.BuildReport(Version, true);
        Assert.Contains("RollClip 1.2.3", result);
        Assert.Contains("Encoder: AMD AMF", result);
        Assert.Contains("Recording format: 1920x1080 @ 60 FPS", result);
        Assert.Contains("Trigger: F8", result);
        Assert.Contains("Trigger → MP4 ready: 1.00 s", result);
        Assert.Contains("Latest clip duration: 59.00 s", result);
        Assert.Contains("MP4 ready → share link ready: 4.00 s", result);
        Assert.DoesNotContain("private", result);

        report.BeginSave(viaHotkey: false);
        report.SaveFailed(new OperationCanceledException(), mp4Ready: false);
        result = report.BuildReport(Version, true);
        Assert.Contains("Latest clip save: Failed", result);
        Assert.Contains("Trigger → MP4 ready: Not measured", result);
        Assert.Contains("Latest clip duration: 59.00 s", result);
    }

    [Fact]
    public void NeverExportsRawCaptureOrUploadErrors()
    {
        const string privateData = "C:/Users/PrivateName/secret.mp4 game-title https://example.test/access-token";
        var report = new ReplayDiagnostics();
        report.BeginCapture();
        report.CaptureStarted("Windows GDI", "Media Foundation", "Failed to create D3D11VA device: " + privateData);
        report.CaptureFailed(new CaptureException(privateData));
        var clip = MakeClip();
        report.BeginSave(viaHotkey: false);
        report.Mp4Ready(clip.Id, 0, Stopwatch.Frequency);
        report.ClipChanged(clip with
        {
            FilePath = privateData, Name = privateData, Game = privateData, ShareUrl = privateData,
            Error = "Gofile HTTP 429 " + privateData, State = UploadState.Failed
        }, 2 * Stopwatch.Frequency);

        var result = report.BuildReport(Version, false);
        Assert.Contains("Capture status: Failed", result);
        Assert.Contains("Capture method: Windows GDI", result);
        Assert.Contains("Fallback reason: Direct3D 11 capture device could not be opened.", result);
        Assert.Contains("Capture error: Capture engine reported an error.", result);
        Assert.Contains("Upload error: Upload service returned HTTP 429.", result);
        Assert.DoesNotContain("PrivateName", result);
        Assert.DoesNotContain("game-title", result);
        Assert.DoesNotContain("https://", result);
        Assert.DoesNotContain("access-token", result);
    }

    [Fact]
    public void ReportsStartupFailureBeforeAnyClipExists()
    {
        var report = new ReplayDiagnostics();
        report.BeginCapture();
        report.CaptureFailed(new CaptureException("Select an open, non-minimized window."));
        var result = report.BuildReport(Version, false);
        Assert.Contains("Capture error: No open window was selected for capture.", result);
        Assert.Contains("F8 shortcut: Inactive", result);
        Assert.Contains("Latest clip save: Not attempted", result);
        Assert.Contains("Latest clip duration: Not measured", result);
    }

    [Fact]
    public void CoversCancelledStateStoppedCaptureHotkeySanitizationAndErrorCategories()
    {
        var report = new ReplayDiagnostics();
        report.BeginCapture();
        report.CaptureStarted("Other", "Other", "WGC/NVENC · nvencodeapi64.dll missing");
        report.CaptureStopped();
        report.BeginSave(viaHotkey: true, hotkey: "C:/secret/path/injected");
        var clip = MakeClip();
        report.Mp4Ready(clip.Id, 0, Stopwatch.Frequency);
        report.ClipChanged(clip with { State = UploadState.Cancelled, Error = "Catbox 200 MB file limit exceeded. Fallback service queued." }, 2 * Stopwatch.Frequency);
        report.SaveFailed(new UnauthorizedAccessException("C:/Users/Alice"), mp4Ready: true);

        var text = report.BuildReport(new Version(1, 2), true, hotkey: "C:/secret/hotkey");
        Assert.Contains("RollClip 1.2.0", text);
        Assert.Contains("Capture status: Stopped", text);
        Assert.Contains("Capture method: Unknown", text);
        Assert.Contains("Encoder: Unknown", text);
        Assert.Contains("Fallback reason: NVIDIA NVENC device or driver was unavailable.", text);
        Assert.Contains("Custom shortcut: Active", text);
        Assert.Contains("Trigger: Custom", text);
        Assert.Contains("Latest clip save: MP4 ready, failed to add to library", text);
        Assert.Contains("Clip save error: Windows denied access to the file or device.", text);
        Assert.Contains("Latest clip share status: Cancelled", text);
        Assert.Contains("Upload error: Upload service file size limit exceeded.", text);
        Assert.DoesNotContain("Alice", text);
        Assert.DoesNotContain("secret", text);

        report.CaptureFailed(new CaptureException("Launcher or anti-cheat windows cannot be captured."));
        Assert.Contains("Launcher or anti-cheat window was excluded", report.BuildReport(Version, true));

        report.CaptureFailed(new CaptureException("Could not start game audio."));
        Assert.Contains("Windows audio capture source could not be started.", report.BuildReport(Version, true));

        report.CaptureFailed(new IOException("disk"));
        Assert.Contains("Local file or library operation could not be completed.", report.BuildReport(Version, true));

        report.CaptureFailed(new System.ComponentModel.Win32Exception(5));
        Assert.Contains("Windows device or capture process could not be started.", report.BuildReport(Version, true));

        Assert.Throws<ArgumentNullException>(() => report.BuildReport(null!, true));
    }

    private static Clip MakeClip() => new(Guid.NewGuid(), "private.mp4", "private", DateTimeOffset.UtcNow,
        123, TimeSpan.FromSeconds(59), State: UploadState.Queued);
}
