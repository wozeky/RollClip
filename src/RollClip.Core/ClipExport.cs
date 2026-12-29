using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public enum VideoLayout { Original, PortraitCrop, PortraitFit }

public readonly record struct ExportMix(VideoLayout Layout, int MainPercent, int MicPercent)
{
    public static ExportMix Original => new(VideoLayout.Original, 100, 100);
    internal void Validate()
    {
        if (!Enum.IsDefined(Layout) || MainPercent is < 0 or > 150 || MicPercent is < 0 or > 150)
            throw new ArgumentOutOfRangeException(nameof(ExportMix));
    }

    internal string VideoFilter(int height)
    {
        if (Layout == VideoLayout.Original)
        {
            int width = (height * 16 / 9) & ~1;
            return $"scale=w='min(iw,{width})':h='min(ih,{height})':force_original_aspect_ratio=decrease:force_divisible_by=2,format=yuv420p";
        }
        var (w, h) = height switch { <= 480 => (468, 832), <= 720 => (720, 1280), _ => (1080, 1920) };
        var frame = Layout == VideoLayout.PortraitCrop
            ? $"increase:force_divisible_by=2,crop={w}:{h}"
            : $"decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black";
        return $"scale={w}:{h}:force_original_aspect_ratio={frame},setsar=1,format=yuv420p";
    }

    internal string AudioFilter(bool mic)
    {
        var main = FormattableString.Invariant($"volume={MainPercent / 100.0:F2}");
        if (!mic) return main;
        return FormattableString.Invariant($"[0:a:0]{main}[main];[0:a:1]volume={MicPercent / 100.0:F2}[mic];[main][mic]amix=inputs=2:duration=first:normalize=0,alimiter=limit=0.98:level=0:latency=1[a]");
    }
}

public static class ClipExport
{
    public const long DiscordBytes = 19_000_000;
    public static IReadOnlyList<(string Label, long Bytes)> SizePresets { get; } =
        Array.AsReadOnly(new[] { ("19 MB", DiscordBytes), ("10 MB", 10_000_000L),
            ("50 MB", 50_000_000L), ("100 MB", 100_000_000L), ("500 MB", 500_000_000L) });

    // Zero denotes original quality. Webhook attachments still need a size budget.
    public static long? ShareLimit(long preset, bool webhook) =>
        webhook ? (preset == 0 ? DiscordBytes : Math.Min(preset, DiscordBytes)) : (preset == 0 ? null : preset);

    private const int AudioRate = 96_000;
    private const int MinimumVideoRate = 550_000;
    private const int OriginalQualityRate = 12_000_000;

    internal static int VideoBudget(double seconds, long bytes, bool mute = false)
    {
        if (!double.IsFinite(seconds) || seconds < 0.25)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        var audioAllowance = mute ? 0 : AudioRate;
        return (int)Math.Clamp(bytes * 0.95 * 8 / seconds - audioAllowance, 0, 8_000_000);
    }

    private static readonly string[] BaseArgs = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1"];

    public static async Task<string> CreateAsync(string ffmpeg, string source, string destination, double start, double end,
        bool discord, bool mixMicrophone, bool mute, CancellationToken cancellationToken, string encoder = "h264_mf", long? maxBytes = null, IProgress<double>? progress = null,
        bool copyWholeClip = false, ExportMix? mix = null)
    {
        var settings = mix ?? ExportMix.Original;
        settings.Validate();
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(end) || end - start < 0.25)
            throw new ArgumentException("Select a range of at least 0.25 seconds.");
        if (start == 0)
            start = 0;
        if (string.IsNullOrWhiteSpace(encoder) || encoder.StartsWith('-'))
            throw new ArgumentException("Invalid video encoder.", nameof(encoder));
        var sourcePath = Path.GetFullPath(source);
        var destinationPath = Path.GetFullPath(destination);
        if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } destinationDir)
            Directory.CreateDirectory(destinationDir);

        var seconds = end - start;
        var limit = maxBytes ?? DiscordBytes;
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var rate = discord ? VideoBudget(seconds, limit, mute) : OriginalQualityRate;
        var temporary = destinationPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            if (settings == ExportMix.Original && copyWholeClip && !discord && !mixMicrophone && start == 0 &&
                Mp4.ReadDuration(sourcePath) is { } sourceDuration && Math.Abs(sourceDuration.TotalSeconds - end) <= 0.005)
            {
                var copyArgs = new List<string> { "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath, "-map", "0:v:0" };
                if (!mute)
                    copyArgs.AddRange(["-map", "0:a:0?"]);
                copyArgs.AddRange(["-c", "copy", "-movflags", "+faststart", "-f", "mp4", temporary]);
                await RunAsync(ffmpeg, copyArgs, seconds, progress, cancellationToken);
                VerifyDuration(temporary, seconds);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destinationPath, overwrite: true);
                progress?.Report(1);
                return destination;
            }

            for (var attempt = 0; attempt < 3 && rate >= MinimumVideoRate; attempt++)
            {
                var height = discord ? rate switch { < 1_100_000 => 480, < 2_800_000 => 720, _ => 1080 } : 2160;
                var args = new List<string> { "-ss",
                    FormattableString.Invariant($"{start:F3}"), "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath, "-t", FormattableString.Invariant($"{seconds:F3}"),
                    "-map", "0:v:0", "-vf", settings.VideoFilter(height),
                    "-c:v", encoder, "-b:v", rate.ToString(CultureInfo.InvariantCulture), "-threads", "2" };
                if (encoder == "h264_mf")
                    args.AddRange(["-hw_encoding", "0"]);
                if (discord)
                    args.AddRange(["-r", "30"]);
                if (mute)
                    args.Add("-an");
                else
                {
                    if (mixMicrophone)
                        args.AddRange(["-filter_complex", settings.AudioFilter(true), "-map", "[a]"]);
                    else
                    {
                        args.AddRange(["-map", "0:a:0?"]);
                        if (settings.MainPercent != 100)
                            args.AddRange(["-af", settings.AudioFilter(false)]);
                    }
                    args.AddRange(["-c:a", "aac", "-b:a", discord ? "96k" : "160k"]);
                }
                args.AddRange(["-movflags", "+faststart", "-f", "mp4", temporary]);

                await RunAsync(ffmpeg, args, seconds, progress, cancellationToken);
                VerifyDuration(temporary, seconds);
                cancellationToken.ThrowIfCancellationRequested();
                var size = new FileInfo(temporary).Length;
                if (!discord || size <= limit)
                {
                    File.Move(temporary, destinationPath, overwrite: true);
                    progress?.Report(1);
                    return destination;
                }
                rate = (int)(rate * (limit / (double)size) * 0.9);
            }
            var limitMb = (limit / 1_000_000d).ToString(limit >= 1_000_000 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
            throw new IOException($"This range could not fit under {limitMb} MB. Trim it shorter or share a link.");
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine(error.Message);
            }
        }
    }

    internal static void VerifyDuration(string file, double seconds)
    {
        if (!Mp4.MatchesDuration(Mp4.ReadDuration(file), seconds))
            throw new IOException("Exported MP4 is incomplete or unreadable.");
    }

    internal static async Task RunAsync(string ffmpeg, IEnumerable<string> arguments, double seconds,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var argument in BaseArgs.Concat(arguments))
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Could not start video encoder.");
        if (OperatingSystem.IsWindows())
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            { Trace.WriteLine(error.Message); }
        var errors = ReplayRecorder.ReadErrorsAsync(process);
        var report = ReadProgressAsync(process, seconds, progress);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            await report;
            var errorText = await errors;
            if (process.ExitCode != 0)
                throw new IOException("Could not export clip. " + errorText.Trim());
        }
        catch
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (Exception killError) when (killError is InvalidOperationException or Win32Exception) { }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (Exception waitError) when (waitError is OperationCanceledException or InvalidOperationException) { }
            try { await Task.WhenAll(report, errors); }
            catch { }
            throw;
        }
    }

    private static async Task ReadProgressAsync(Process process, double seconds, IProgress<double>? progress)
    {
        const string prefix = "out_time_us=";
        while (await process.StandardOutput.ReadLineAsync() is { } line)
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(prefix.Length), CultureInfo.InvariantCulture, out var elapsed))
                progress?.Report(Math.Clamp(elapsed / 1_000_000d / seconds, 0, 0.99));
    }
}
