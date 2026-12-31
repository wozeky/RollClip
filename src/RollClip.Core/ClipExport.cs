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
        if (BloodEngine.IsActive)
        {
            var buf = new byte[256];
            var n = BloodNative.rcb_export_video_filter((int)Layout, height, ref buf[0], (nuint)buf.Length);
            if (n > 0 && n <= buf.Length)
                return System.Text.Encoding.UTF8.GetString(buf, 0, (int)n);
        }
        if (Layout == VideoLayout.Original)
        {
            return height <= 0
                ? "scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p"
                : FormattableString.Invariant($"scale=-2:'min(trunc(ih/2)*2,{height})':flags=bilinear,format=yuv420p");
        }
        var (w, h) = height switch { <= 480 => (468, 832), <= 720 => (720, 1280), _ => (1080, 1920) };
        var frame = Layout == VideoLayout.PortraitCrop
            ? $"increase:force_divisible_by=2,crop={w}:{h}"
            : $"decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black";
        return $"scale={w}:{h}:force_original_aspect_ratio={frame},setsar=1,format=yuv420p";
    }

    internal string AudioFilter(bool mic)
    {
        if (BloodEngine.IsActive)
        {
            var buf = new byte[256];
            var n = BloodNative.rcb_export_audio_filter(MainPercent, MicPercent, mic, ref buf[0], (nuint)buf.Length);
            if (n > 0 && n <= buf.Length)
                return System.Text.Encoding.UTF8.GetString(buf, 0, (int)n);
        }
        var main = FormattableString.Invariant($"volume={MainPercent / 100.0:F2}");
        if (!mic) return main;
        return FormattableString.Invariant($"[0:a:0]{main}[main];[0:a:1]volume={MicPercent / 100.0:F2}[mic];[main][mic]amix=inputs=2:duration=first:normalize=0,alimiter=limit=0.98:level=0:latency=1[a]");
    }
}

public static class ClipExport
{
    public const long DiscordBytes = 19_000_000;
    public const int HardwareH264MaxSide = RecordingFormat.HardwareH264MaxSide;
    public static readonly IReadOnlyList<string> HardwareFallbackEncoders =
        Array.AsReadOnly(["h264_nvenc", "h264_amf", "h264_qsv", "h264_mf"]);

    public static IReadOnlyList<(string Label, long Bytes)> SizePresets { get; } =
        Array.AsReadOnly(new[] { ("19 MB", DiscordBytes), ("10 MB", 10_000_000L),
            ("50 MB", 50_000_000L), ("100 MB", 100_000_000L), ("500 MB", 500_000_000L) });

    // Zero denotes original quality. Webhook attachments still need a size budget.
    public static long? ShareLimit(long preset, bool webhook)
    {
        if (BloodEngine.IsActive)
        {
            long val = 0;
            return BloodNative.rcb_export_share_limit(preset, webhook, ref val, 1) == 1 ? val : null;
        }
        return webhook ? (preset == 0 ? DiscordBytes : Math.Min(preset, DiscordBytes)) : (preset == 0 ? null : preset);
    }

    private const int AudioRate = 96_000;
    private const int MinimumVideoRate = 550_000;
    private const int MinimumOriginalRate = 8_000_000;
    private const int MaximumOriginalRate = 150_000_000;

    internal static int VideoBudget(double seconds, long bytes, bool mute = false)
    {
        if (!double.IsFinite(seconds) || seconds < 0.25)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        if (BloodEngine.IsActive)
        {
            var r = BloodNative.rcb_export_video_budget(seconds, bytes, mute);
            if (r >= 0) return r;
        }
        var audioAllowance = mute ? 0 : AudioRate;
        var cap = bytes <= DiscordBytes ? 8_000_000 : 50_000_000;
        return (int)Math.Clamp(bytes * 0.95 * 8 / seconds - audioAllowance, 0, cap);
    }

    internal static int EstimateOriginalVideoRate(string sourcePath, Mp4VideoInfo? info)
    {
        try
        {
            var length = File.Exists(sourcePath) ? new FileInfo(sourcePath).Length : 0;
            var duration = info?.Duration ?? (length > 0 ? Mp4.ReadDuration(sourcePath) : null);
            if (length > 0 && duration is { TotalSeconds: > 0.1 } actual)
            {
                var sourceBps = length * 8.0 / actual.TotalSeconds - 192_000;
                var target = sourceBps * 1.05;
                return (int)Math.Clamp(Math.Round(target, MidpointRounding.AwayFromZero), MinimumOriginalRate, MaximumOriginalRate);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
        }

        if (info is { Width: > 0, Height: > 0 })
            return Math.Clamp(RecordingFormat.AutoBitrateMbps(info.Width, info.Height, 60) * 1_000_000,
                MinimumOriginalRate, MaximumOriginalRate);

        return 16_000_000;
    }

    internal static IReadOnlyList<string> BuildVideoEncoderArgs(string encoder, int rate, bool sizeConstrained)
    {
        var rateArg = rate.ToString(CultureInfo.InvariantCulture);
        var maxRate = sizeConstrained ? rate : (int)Math.Min(MaximumOriginalRate, Math.Round(rate * 1.25));
        var maxArg = maxRate.ToString(CultureInfo.InvariantCulture);
        var bufArg = (maxRate * 2L).ToString(CultureInfo.InvariantCulture);
        return encoder switch
        {
            "h264_nvenc" => ["-c:v", "h264_nvenc", "-preset", "p5", "-tune", "hq",
                "-rc", sizeConstrained ? "cbr" : "vbr", "-b:v", rateArg, "-maxrate", maxArg, "-bufsize", bufArg],
            "h264_amf" => sizeConstrained
                ? ["-c:v", "h264_amf", "-usage", "transcoding", "-quality", "quality", "-rc", "cbr", "-b:v", rateArg]
                : ["-c:v", "h264_amf", "-usage", "transcoding", "-quality", "quality", "-rc", "vbr_peak",
                    "-b:v", rateArg, "-maxrate", maxArg],
            "h264_qsv" => ["-c:v", "h264_qsv", "-preset", "medium", "-b:v", rateArg, "-maxrate", maxArg, "-bufsize", bufArg],
            "h264_mf" => ["-c:v", "h264_mf", "-hw_encoding", "0", "-b:v", rateArg, "-threads", "2"],
            _ => ["-c:v", encoder, "-b:v", rateArg, "-threads", "2"]
        };
    }

    internal static IReadOnlyList<string> ResolveEncoderChain(string encoder, IReadOnlyList<string>? encoders, Mp4VideoInfo? info)
    {
        _ = info;
        var candidates = encoders is { Count: > 0 } ? encoders : [encoder];
        var validated = new List<string>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate) || candidate.StartsWith('-'))
                throw new ArgumentException("Invalid video encoder.", nameof(encoder));
            if (!validated.Contains(candidate, StringComparer.Ordinal))
                validated.Add(candidate);
        }

        return validated;
    }

    private static readonly string[] BaseArgs = ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1"];

    public static async Task<string> CreateAsync(string ffmpeg, string source, string destination, double start, double end,
        bool discord, bool mixMicrophone, bool mute, CancellationToken cancellationToken, string encoder = "h264_mf", long? maxBytes = null, IProgress<double>? progress = null,
        bool copyWholeClip = false, ExportMix? mix = null, IReadOnlyList<string>? encoders = null, IReadOnlyList<TimeSegment>? cuts = null)
    {
        var settings = mix ?? ExportMix.Original;
        settings.Validate();
        if (!double.IsFinite(start) || start < 0 || !double.IsFinite(end) || end - start < 0.25)
            throw new ArgumentException("Select a range of at least 0.25 seconds.");
        if (start == 0)
            start = 0;

        var normalizedCuts = ClipTimeline.NormalizeCuts(start, end, cuts);
        var hasCuts = normalizedCuts.Count > 0;
        var keptSegments = hasCuts ? ClipTimeline.KeptSegments(start, end, normalizedCuts) : null;
        var seconds = hasCuts ? ClipTimeline.TotalDuration(keptSegments!) : end - start;
        if (seconds < ClipTimeline.MinimumKeptTotalSeconds)
            throw new ArgumentException("Kept video duration after cuts must be at least 0.25 seconds.");

        var sourcePath = Path.GetFullPath(source);
        var destinationPath = Path.GetFullPath(destination);
        var info = Mp4.ReadVideoInfo(sourcePath);
        var encoderChain = ResolveEncoderChain(encoder, encoders, info);

        if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } destinationDir)
            Directory.CreateDirectory(destinationDir);

        var limit = maxBytes ?? DiscordBytes;
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBytes));
        var initialRate = discord ? VideoBudget(seconds, limit, mute) : EstimateOriginalVideoRate(sourcePath, info);
        var temporary = destinationPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        try
        {
            if (!hasCuts && settings == ExportMix.Original && copyWholeClip && !discord && !mixMicrophone && start == 0 &&
                (info?.Duration ?? Mp4.ReadDuration(sourcePath)) is { } sourceDuration &&
                Math.Abs(sourceDuration.TotalSeconds - end) <= 0.005)
            {
                var copyArgs = new List<string> { "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath, "-map", "0:v:0" };
                if (!mute)
                    copyArgs.AddRange(["-map", "0:a:0?"]);
                copyArgs.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);
                await RunAsync(ffmpeg, copyArgs, seconds, progress, cancellationToken);
                VerifyDuration(temporary, seconds);
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destinationPath, overwrite: true);
                progress?.Report(1);
                return destination;
            }

            if (!hasCuts && settings == ExportMix.Original && copyWholeClip && !discord && !mixMicrophone && start > 0 &&
                info is not null && info.NearestAlignedKeyframe(start) is { } keyframe)
            {
                var trimmedCopyArgs = new List<string>
                {
                    "-ss", FormattableString.Invariant($"{keyframe + 0.001:F6}"),
                    "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath,
                    "-t", FormattableString.Invariant($"{seconds:F3}"),
                    "-map", "0:v:0"
                };
                if (!mute)
                    trimmedCopyArgs.AddRange(["-map", "0:a:0?"]);
                trimmedCopyArgs.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);
                try
                {
                    await RunAsync(ffmpeg, trimmedCopyArgs, seconds, progress, cancellationToken);
                    var actual = Mp4.ReadDuration(temporary);
                    if (actual is { } trimmed && Math.Abs(trimmed.TotalSeconds - seconds) <= 0.12)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(temporary, destinationPath, overwrite: true);
                        progress?.Report(1);
                        return destination;
                    }
                }
                catch (IOException error)
                {
                    Trace.WriteLine(error.Message);
                }
                TryDeleteFile(temporary);
            }

            if (initialRate < MinimumVideoRate)
            {
                var shortLimitMb = (limit / 1_000_000d).ToString(limit >= 1_000_000 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
                throw new IOException($"This range could not fit under {shortLimitMb} MB. Trim it shorter or share a link.");
            }

            var sourceAudioTracks = !mute ? Mp4.CountAudioTracks(sourcePath) : 0;
            var sourceHasAudio = sourceAudioTracks > 0;
            var effectiveMixMic = mixMicrophone && sourceAudioTracks >= 2;

            for (var encoderIndex = 0; encoderIndex < encoderChain.Count; encoderIndex++)
            {
                var activeEncoder = encoderChain[encoderIndex];
                var hasFallback = encoderIndex < encoderChain.Count - 1;
                var rate = initialRate;
                try
                {
                    for (var attempt = 0; attempt < 3 && rate >= MinimumVideoRate; attempt++)
                    {
                        var height = discord ? rate switch { < 1_100_000 => 480, < 2_800_000 => 720, _ => 1080 } : 0;
                        List<string> args;
                        if (hasCuts)
                        {
                            var includeAudio = !mute && sourceHasAudio;
                            var graph = ClipTimeline.BuildMultiSegmentFilterGraph(keptSegments!, settings, height, effectiveMixMic, mute, sourceHasAudio);
                            args =
                            [
                                "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath,
                                "-filter_complex", graph,
                                "-map", "[vout]"
                            ];
                            args.AddRange(BuildVideoEncoderArgs(activeEncoder, rate, discord));
                            if (discord)
                                args.AddRange(["-r", "30"]);
                            if (includeAudio)
                                args.AddRange(["-map", "[aout]", "-c:a", "aac", "-b:a", discord ? "96k" : "160k"]);
                            else
                                args.Add("-an");
                        }
                        else
                        {
                            args =
                            [
                                "-ss", FormattableString.Invariant($"{start:F3}"),
                                "-protocol_whitelist", "file", "-f", "mov", "-i", sourcePath,
                                "-t", FormattableString.Invariant($"{seconds:F3}"),
                                "-map", "0:v:0", "-vf", settings.VideoFilter(height)
                            ];
                            args.AddRange(BuildVideoEncoderArgs(activeEncoder, rate, discord));
                            if (discord)
                                args.AddRange(["-r", "30"]);
                            if (mute)
                                args.Add("-an");
                            else
                            {
                                if (effectiveMixMic)
                                    args.AddRange(["-filter_complex", settings.AudioFilter(true), "-map", "[a]"]);
                                else
                                {
                                    args.AddRange(["-map", "0:a:0?"]);
                                    if (settings.MainPercent != 100)
                                        args.AddRange(["-af", settings.AudioFilter(false)]);
                                }
                                args.AddRange(["-c:a", "aac", "-b:a", discord ? "96k" : "160k"]);
                            }
                        }
                        args.AddRange(["-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);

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
                catch (IOException error) when (hasFallback && !error.Message.StartsWith("This range could not fit under ", StringComparison.Ordinal))
                {
                    Trace.WriteLine($"Export encoder {activeEncoder} failed, trying fallback: {error.Message}");
                    TryDeleteFile(temporary);
                }
            }

            var fallbackLimitMb = (limit / 1_000_000d).ToString(limit >= 1_000_000 ? "0.#" : "0.##", CultureInfo.InvariantCulture);
            throw new IOException($"This range could not fit under {fallbackLimitMb} MB. Trim it shorter or share a link.");
        }
        finally
        {
            TryDeleteFile(temporary);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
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
            catch (Exception priorityError) when (priorityError is Win32Exception or InvalidOperationException) { }
        using var kill = cancellationToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        });
        var errors = process.StandardError.ReadToEndAsync(CancellationToken.None);
        string error;
        try
        {
            string? line;
            while ((line = await process.StandardOutput.ReadLineAsync(cancellationToken)) is not null)
            {
                if (seconds > 0 && (line.StartsWith("out_time_ms=", StringComparison.Ordinal) || line.StartsWith("out_time_us=", StringComparison.Ordinal)) &&
                    long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds))
                    progress?.Report(Math.Clamp(microseconds / (seconds * 1_000_000), 0, 0.99));
            }
            await process.WaitForExitAsync(cancellationToken);
            error = await errors;
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception killError) when (killError is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
            try
            {
                using var exitWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await process.WaitForExitAsync(exitWait.Token);
            }
            catch (Exception waitError) when (waitError is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
            try { await errors; }
            catch (Exception readError) when (readError is not OutOfMemoryException) { }
            throw;
        }
        if (process.ExitCode != 0)
            throw new IOException(string.IsNullOrWhiteSpace(error) ? "Video export failed." : error.Trim());
    }
}
