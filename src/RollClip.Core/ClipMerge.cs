using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RollClip.Core;

public sealed record ClipMergeResult(string FilePath, bool UsedStreamCopy, int AudioTrackCount)
{
    public bool SeparateMicrophone => AudioTrackCount >= 2;
}

/// <summary>
/// Stitches 2–12 local MP4 clips into a single montage MP4.
/// Uses lossless stream copy only when container and stream parameters fully match
/// (resolution, video codec/config, FPS, timebase, pixel format, edit lists, audio track count,
/// and every audio track's codec/config, sample rate, channels/layout, and timebase),
/// preserving all audio tracks including separate microphone channels in both copy and re-encode paths.
/// </summary>
public static class ClipMerge
{
    public const int MinClips = 2;
    public const int MaxClips = 12;
    public const int MaxPreservedAudioTracks = 4;

    public static bool CanStreamCopy(IReadOnlyList<Mp4MediaProfile> profiles)
    {
        if (profiles.Count < MinClips)
            return false;

        if (BloodEngine.IsActive)
        {
            var payload = profiles.Select(p => new
            {
                w = p.Width,
                h = p.Height,
                el = p.HasEditList,
                ts = (long)p.VideoTimescale,
                fps = p.Fps,
                vc = p.VideoCodec ?? "",
                pf = p.PixelFormat ?? "",
                vh = p.VideoConfigHash ?? "",
                ac = p.AudioTracks.Select(a => new
                {
                    el = a.HasEditList,
                    c = a.Codec ?? "",
                    sr = a.SampleRate,
                    ch = a.Channels,
                    ts = (long)a.Timescale,
                    h = a.ConfigHash ?? "",
                    cl = a.ChannelLayout ?? ""
                }).ToArray()
            }).ToArray();
            var json = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(payload);
            return BloodNative.rcb_merge_can_stream_copy_json(ref json[0], (nuint)json.Length) == 1;
        }

        // C# fallback
        var first = profiles[0];
        if (!IsCopyEligible(first))
            return false;

        for (var i = 1; i < profiles.Count; i++)
        {
            var current = profiles[i];
            if (!IsCopyEligible(current))
                return false;

            if (current.Width != first.Width ||
                current.Height != first.Height ||
                !string.Equals(current.VideoCodec, first.VideoCodec, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(current.PixelFormat, first.PixelFormat, StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(current.Fps - first.Fps) > 0.05 ||
                current.VideoTimescale != first.VideoTimescale ||
                current.AudioTracks.Count != first.AudioTracks.Count)
            {
                return false;
            }

            if ((first.VideoConfigHash.Length > 0 || current.VideoConfigHash.Length > 0) &&
                !string.Equals(current.VideoConfigHash, first.VideoConfigHash, StringComparison.Ordinal))
            {
                return false;
            }

            for (var t = 0; t < first.AudioTracks.Count; t++)
            {
                if (!AreAudioTracksCompatible(first.AudioTracks[t], current.AudioTracks[t]))
                    return false;
            }
        }

        return true;
    }

    private static bool IsCopyEligible(Mp4MediaProfile profile)
    {
        if (profile.Width <= 0 || profile.Height <= 0 || profile.HasEditList)
            return false;
        if (string.IsNullOrWhiteSpace(profile.VideoCodec) || string.IsNullOrWhiteSpace(profile.PixelFormat))
            return false;
        if (!double.IsFinite(profile.Fps) || profile.Fps <= 0 || profile.VideoTimescale == 0)
            return false;

        foreach (var audio in profile.AudioTracks)
        {
            if (audio.HasEditList || string.IsNullOrWhiteSpace(audio.Codec) ||
                audio.SampleRate <= 0 || audio.Channels <= 0 || audio.Timescale == 0)
                return false;
        }
        return true;
    }

    private static bool AreAudioTracksCompatible(Mp4AudioTrackInfo a, Mp4AudioTrackInfo b)
    {
        if (!string.Equals(a.Codec, b.Codec, StringComparison.OrdinalIgnoreCase) ||
            a.SampleRate != b.SampleRate ||
            a.Channels != b.Channels ||
            a.Timescale != b.Timescale)
            return false;

        if ((a.ConfigHash.Length > 0 || b.ConfigHash.Length > 0) &&
            !string.Equals(a.ConfigHash, b.ConfigHash, StringComparison.Ordinal))
            return false;

        if (!string.IsNullOrWhiteSpace(a.ChannelLayout) && !string.IsNullOrWhiteSpace(b.ChannelLayout) &&
            !string.Equals(a.ChannelLayout, b.ChannelLayout, StringComparison.OrdinalIgnoreCase))
            return false;

        return true;
    }

    public static (int Width, int Height) ResolveTargetDimensions(IReadOnlyList<Mp4MediaProfile> profiles)
    {
        if (BloodEngine.IsActive && profiles.Count > 0)
        {
            var ws = new int[profiles.Count];
            var hs = new int[profiles.Count];
            var fps = new double[profiles.Count];
            for (var i = 0; i < profiles.Count; i++)
            {
                ws[i] = profiles[i].Width;
                hs[i] = profiles[i].Height;
                fps[i] = profiles[i].Fps;
            }
            Span<int> outBuf = stackalloc int[3];
            if (BloodNative.rcb_merge_resolve_target(
                    ref ws[0], (nuint)ws.Length, ref hs[0], (nuint)hs.Length,
                    ref fps[0], (nuint)fps.Length,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(outBuf), 3) == 1)
                return (outBuf[0], outBuf[1]);
        }
        var maxW = 0;
        var maxH = 0;
        foreach (var profile in profiles)
        {
            if (profile.Width > maxW) maxW = profile.Width;
            if (profile.Height > maxH) maxH = profile.Height;
        }
        if (maxW < 2 || maxH < 2)
            return (1920, 1080);
        return (maxW & ~1, maxH & ~1);
    }

    public static (int Width, int Height) ResolveTargetDimensions(IReadOnlyList<Mp4VideoInfo> infos)
    {
        var maxW = 0;
        var maxH = 0;
        foreach (var info in infos)
        {
            if (info.Width > maxW) maxW = info.Width;
            if (info.Height > maxH) maxH = info.Height;
        }
        if (maxW < 2 || maxH < 2)
            return (1920, 1080);
        return (maxW & ~1, maxH & ~1);
    }

    public static int ResolveTargetFps(IReadOnlyList<Mp4MediaProfile> profiles)
    {
        if (BloodEngine.IsActive && profiles.Count > 0)
        {
            var ws = new int[profiles.Count];
            var hs = new int[profiles.Count];
            var fps = new double[profiles.Count];
            for (var i = 0; i < profiles.Count; i++)
            {
                ws[i] = profiles[i].Width;
                hs[i] = profiles[i].Height;
                fps[i] = profiles[i].Fps;
            }
            Span<int> outBuf = stackalloc int[3];
            if (BloodNative.rcb_merge_resolve_target(
                    ref ws[0], (nuint)ws.Length, ref hs[0], (nuint)hs.Length,
                    ref fps[0], (nuint)fps.Length,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(outBuf), 3) == 1)
                return outBuf[2];
        }
        var maxFps = 0d;
        foreach (var profile in profiles)
        {
            if (double.IsFinite(profile.Fps) && profile.Fps > maxFps)
                maxFps = profile.Fps;
        }
        if (maxFps <= 0)
            return 60;
        return Math.Clamp((int)Math.Round(maxFps), 24, 144);
    }

    internal static string BuildNormalizeFilterGraph(
        int targetWidth,
        int targetHeight,
        int targetFps,
        IReadOnlyList<int> audioTrackCounts,
        IReadOnlyList<double> durations)
    {
        if (audioTrackCounts.Count < MinClips || audioTrackCounts.Count != durations.Count)
            throw new ArgumentException("At least two clips are required for montage merge.");

        if (audioTrackCounts.Any(count => count < 0 || count > MaxPreservedAudioTracks))
            throw new ArgumentOutOfRangeException(nameof(audioTrackCounts));
        var outputAudioTracks = audioTrackCounts.Max();
        var fps = Math.Clamp(targetFps, 24, 144);
        var w = Math.Max(2, targetWidth & ~1);
        var h = Math.Max(2, targetHeight & ~1);
        var sb = new StringBuilder();

        for (var i = 0; i < audioTrackCounts.Count; i++)
        {
            sb.Append(FormattableString.Invariant(
                $"[{i}:v:0]fps={fps},scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1,format=yuv420p,setpts=PTS-STARTPTS[v{i}];"));

            for (var t = 0; t < outputAudioTracks; t++)
            {
                if (t < audioTrackCounts[i])
                {
                    sb.Append(FormattableString.Invariant(
                        $"[{i}:a:{t}]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a{i}_{t}];"));
                }
                else
                {
                    var dur = Math.Max(0.1, durations[i]).ToString("F3", CultureInfo.InvariantCulture);
                    sb.Append(FormattableString.Invariant(
                        $"anullsrc=channel_layout=stereo:sample_rate=48000,atrim=0:{dur},asetpts=PTS-STARTPTS[a{i}_{t}];"));
                }
            }
        }

        for (var i = 0; i < audioTrackCounts.Count; i++)
        {
            sb.Append(FormattableString.Invariant($"[v{i}]"));
            for (var t = 0; t < outputAudioTracks; t++)
                sb.Append(FormattableString.Invariant($"[a{i}_{t}]"));
        }

        sb.Append(FormattableString.Invariant($"concat=n={audioTrackCounts.Count}:v=1:a={outputAudioTracks}[vout]"));
        for (var t = 0; t < outputAudioTracks; t++)
            sb.Append(FormattableString.Invariant($"[aout{t}]"));

        return sb.ToString();
    }

    internal static bool HasAudioTrack(string path) => Mp4.CountAudioTracks(path) > 0;

    public static async Task<string> MergeAsync(
        string ffmpeg,
        IReadOnlyList<string> sources,
        string destination,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null,
        IReadOnlyList<string>? encoders = null)
    {
        var result = await MergeDetailedAsync(ffmpeg, sources, destination, cancellationToken, progress, encoders);
        return result.FilePath;
    }

    public static async Task<ClipMergeResult> MergeDetailedAsync(
        string ffmpeg,
        IReadOnlyList<string> sources,
        string destination,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null,
        IReadOnlyList<string>? encoders = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count is < MinClips or > MaxClips)
            throw new ArgumentException($"Select between {MinClips} and {MaxClips} clips to merge.");

        var fullSources = new string[sources.Count];
        var infos = new Mp4VideoInfo[sources.Count];
        var profiles = new Mp4MediaProfile[sources.Count];
        var durations = new double[sources.Count];
        double expectedSeconds = 0;

        for (var i = 0; i < sources.Count; i++)
        {
            var full = Path.GetFullPath(sources[i]);
            if (!File.Exists(full) || ClipStore.HasSymbolicLinkAncestor(full))
                throw new IOException($"Source clip could not be accessed: {Path.GetFileName(full)}");
            var info = Mp4.ReadVideoInfo(full) ?? throw new IOException($"Source clip is unreadable: {Path.GetFileName(full)}");
            var containerProfile = Mp4.ReadMediaProfile(full) ?? throw new IOException($"Source clip is unreadable: {Path.GetFileName(full)}");
            if (info.Duration.TotalSeconds < 0.1)
                throw new IOException($"Source clip duration is too short: {Path.GetFileName(full)}");

            fullSources[i] = full;
            infos[i] = info;
            profiles[i] = await EnrichWithFfmpegProbeAsync(ffmpeg, full, containerProfile, cancellationToken);
            if (Math.Max(Mp4.CountAudioTracks(full), profiles[i].AudioTracks.Count) > MaxPreservedAudioTracks)
                throw new IOException($"Cannot merge {Path.GetFileName(full)} without losing audio. Maximum supported tracks: {MaxPreservedAudioTracks}.");
            durations[i] = info.Duration.TotalSeconds;
            expectedSeconds += info.Duration.TotalSeconds;
        }

        var destinationPath = Path.GetFullPath(destination);
        if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);

        var temporary = destinationPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        var manifest = destinationPath + "." + Guid.NewGuid().ToString("N") + ".ffconcat";
        try
        {
            // Fast path: lossless stream copy only when every video & audio stream attribute matches.
            if (CanStreamCopy(profiles))
            {
                var copyAudioTracks = Math.Min(profiles[0].AudioTracks.Count, MaxPreservedAudioTracks);
                var sb = new StringBuilder("ffconcat version 1.0\n");
                foreach (var src in fullSources)
                    sb.Append("file '").Append(EscapeConcatPath(src)).Append("'\n");
                await File.WriteAllTextAsync(manifest, sb.ToString(), new UTF8Encoding(false), cancellationToken);

                var copyArgs = new List<string>
                {
                    "-protocol_whitelist", "file",
                    "-f", "concat", "-safe", "0", "-i", manifest,
                    "-map", "0:v:0"
                };
                for (var t = 0; t < copyAudioTracks; t++)
                    copyArgs.AddRange(["-map", FormattableString.Invariant($"0:a:{t}")]);
                if (copyAudioTracks == 0)
                    copyArgs.Add("-an");
                copyArgs.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);

                try
                {
                    await ClipExport.RunAsync(ffmpeg, copyArgs, expectedSeconds, progress, cancellationToken);
                    var mergedDuration = Mp4.ReadDuration(temporary);
                    var mergedTracks = Mp4.CountAudioTracks(temporary);
                    if (mergedDuration is { } actual &&
                        Math.Abs(actual.TotalSeconds - expectedSeconds) <= Math.Max(0.4, 0.04 * expectedSeconds) &&
                        mergedTracks == copyAudioTracks)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(temporary, destinationPath, overwrite: true);
                        progress?.Report(1);
                        return new ClipMergeResult(destination, UsedStreamCopy: true, AudioTrackCount: copyAudioTracks);
                    }
                }
                catch (IOException error)
                {
                    Trace.WriteLine($"ClipMerge stream-copy fallback: {error.Message}");
                }
                TryDeleteFile(temporary);
            }

            // Normalized hardware-accelerated re-encode path preserving all audio tracks (including separate microphone).
            var (targetW, targetH) = ResolveTargetDimensions(profiles);
            var targetFps = ResolveTargetFps(profiles);
            var audioTrackCounts = profiles.Select(p => Math.Min(p.AudioTracks.Count, MaxPreservedAudioTracks)).ToArray();
            var outputAudioTracks = audioTrackCounts.Max();
            var filter = BuildNormalizeFilterGraph(targetW, targetH, targetFps, audioTrackCounts, durations);
            var bitrate = Math.Clamp(RecordingFormat.AutoBitrateMbps(targetW, targetH, targetFps) * 1_000_000, 8_000_000, 100_000_000);
            var encoderChain = ClipExport.ResolveEncoderChain("h264_mf", encoders, infos[0]);

            for (var encoderIndex = 0; encoderIndex < encoderChain.Count; encoderIndex++)
            {
                var activeEncoder = encoderChain[encoderIndex];
                var hasFallback = encoderIndex < encoderChain.Count - 1;
                try
                {
                    var args = new List<string>();
                    foreach (var src in fullSources)
                        args.AddRange(["-protocol_whitelist", "file", "-f", "mov", "-i", src]);
                    args.AddRange(["-filter_complex", filter, "-map", "[vout]"]);
                    args.AddRange(ClipExport.BuildVideoEncoderArgs(activeEncoder, bitrate, sizeConstrained: false));
                    if (outputAudioTracks > 0)
                    {
                        for (var t = 0; t < outputAudioTracks; t++)
                            args.AddRange(["-map", FormattableString.Invariant($"[aout{t}]")]);
                        args.AddRange(["-c:a", "aac", "-b:a", "160k", "-ar", "48000"]);
                    }
                    else
                    {
                        args.Add("-an");
                    }
                    args.AddRange(["-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);

                    await ClipExport.RunAsync(ffmpeg, args, expectedSeconds, progress, cancellationToken);
                    ClipExport.VerifyDuration(temporary, expectedSeconds);
                    if (Mp4.CountAudioTracks(temporary) != outputAudioTracks)
                        throw new IOException("Merged clip did not preserve all audio tracks.");
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(temporary, destinationPath, overwrite: true);
                    progress?.Report(1);
                    return new ClipMergeResult(destination, UsedStreamCopy: false, AudioTrackCount: outputAudioTracks);
                }
                catch (IOException error) when (hasFallback)
                {
                    Trace.WriteLine($"ClipMerge encoder {activeEncoder} failed, trying fallback: {error.Message}");
                    TryDeleteFile(temporary);
                }
            }

            throw new IOException("Could not merge clips with available video encoders.");
        }
        finally
        {
            TryDeleteFile(temporary);
            TryDeleteFile(manifest);
        }
    }

    internal static async Task<Mp4MediaProfile> EnrichWithFfmpegProbeAsync(
        string ffmpeg, string path, Mp4MediaProfile baseline, CancellationToken cancellationToken)
    {
        try
        {
            using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeTimeout.CancelAfter(TimeSpan.FromSeconds(10));

            var psi = new ProcessStartInfo(ffmpeg)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var arg in new[] { "-hide_banner", "-nostdin", "-protocol_whitelist", "file", "-f", "mov", "-i", path })
                psi.ArgumentList.Add(arg);

            using var process = Process.Start(psi);
            if (process is null)
                return baseline;

            using var kill = probeTimeout.Token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
            });

            var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(probeTimeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
                try
                {
                    using var waitExit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await process.WaitForExitAsync(waitExit.Token);
                }
                catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
                try { await stderrTask; } catch (Exception error) when (error is not OutOfMemoryException) { }
                try { await stdoutTask; } catch (Exception error) when (error is not OutOfMemoryException) { }
                cancellationToken.ThrowIfCancellationRequested();
                return baseline;
            }

            var stderr = await stderrTask;
            _ = await stdoutTask;
            return ApplyFfmpegProbeOutput(baseline, stderr);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            Trace.WriteLine($"ClipMerge FFmpeg probe skipped: {error.Message}");
            return baseline;
        }
    }

    internal static Mp4MediaProfile ApplyFfmpegProbeOutput(Mp4MediaProfile baseline, string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return baseline;

        var videoCodec = baseline.VideoCodec;
        var pixelFormat = baseline.PixelFormat;
        var fps = baseline.Fps;
        var videoTimescale = baseline.VideoTimescale;
        var probedAudio = new List<(string Codec, int SampleRate, int Channels, string Layout)>();
        var sawVideo = false;

        foreach (var rawLine in stderr.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("Stream #0:", StringComparison.Ordinal))
                continue;

            var videoIdx = line.IndexOf("Video: ", StringComparison.Ordinal);
            if (videoIdx >= 0 && !sawVideo)
            {
                sawVideo = true;
                var parts = SplitTopLevelCommas(line[(videoIdx + 7)..]);
                if (parts.Count >= 1)
                {
                    var codecToken = LeadingIdentifier(parts[0]);
                    if (codecToken.Length > 0)
                        videoCodec = Mp4.NormalizeVideoCodec(codecToken);
                }
                if (parts.Count >= 2)
                {
                    var pixToken = LeadingIdentifier(parts[1]);
                    if (pixToken.Length > 0 && !char.IsDigit(pixToken[0]))
                        pixelFormat = pixToken.ToLowerInvariant();
                }

                double tbrFallback = 0;
                for (var p = 2; p < parts.Count; p++)
                {
                    var part = parts[p];
                    if (TryParseSuffixNumber(part, "fps", out var parsedFps) && parsedFps > 0)
                        fps = parsedFps;
                    else if (TryParseSuffixNumber(part, "tbr", out var parsedTbr) && parsedTbr > 0)
                        tbrFallback = parsedTbr;
                    else if (TryParseTimescale(part, out var parsedTbn) && parsedTbn > 0)
                        videoTimescale = parsedTbn;
                }
                if (fps <= 0 && tbrFallback > 0)
                    fps = tbrFallback;
                continue;
            }

            var audioIdx = line.IndexOf("Audio: ", StringComparison.Ordinal);
            if (audioIdx >= 0)
            {
                var parts = SplitTopLevelCommas(line[(audioIdx + 7)..]);
                var aCodec = parts.Count >= 1 ? Mp4.NormalizeAudioCodec(LeadingIdentifier(parts[0])) : "";
                var sampleRate = 0;
                var channels = 0;
                var layout = "";

                for (var p = 1; p < parts.Count; p++)
                {
                    var part = parts[p];
                    if (sampleRate == 0 && TryParseSuffixNumber(part, "Hz", out var hz) && hz > 0)
                    {
                        sampleRate = (int)Math.Round(hz);
                    }
                    else if (layout.Length == 0 && IsChannelLayoutToken(part, out var parsedLayout, out var parsedChannels))
                    {
                        layout = parsedLayout;
                        channels = parsedChannels;
                    }
                }
                probedAudio.Add((aCodec, sampleRate, channels, layout));
            }
        }

        IReadOnlyList<Mp4AudioTrackInfo> mergedAudio = baseline.AudioTracks;
        if (probedAudio.Count > 0)
        {
            var count = Math.Max(baseline.AudioTracks.Count, probedAudio.Count);
            var list = new List<Mp4AudioTrackInfo>(count);
            for (var i = 0; i < count; i++)
            {
                var b = i < baseline.AudioTracks.Count ? baseline.AudioTracks[i] : null;
                var p = i < probedAudio.Count ? probedAudio[i] : default;
                var codec = !string.IsNullOrWhiteSpace(p.Codec) ? p.Codec : b?.Codec ?? "";
                var sr = p.SampleRate > 0 ? p.SampleRate : b?.SampleRate ?? 0;
                var ch = p.Channels > 0 ? p.Channels : b?.Channels ?? 0;
                var layout = !string.IsNullOrWhiteSpace(p.Layout) ? p.Layout : b?.ChannelLayout;
                var ts = b?.Timescale > 0 ? b.Timescale : (sr > 0 ? (uint)sr : 0u);
                list.Add(new Mp4AudioTrackInfo(codec, ts, sr, ch, b?.ConfigHash ?? "", b?.HasEditList ?? false, layout));
            }
            mergedAudio = list;
        }

        return baseline with
        {
            VideoCodec = videoCodec,
            PixelFormat = pixelFormat,
            Fps = fps,
            VideoTimescale = videoTimescale,
            AudioTracks = mergedAudio
        };
    }

    private static List<string> SplitTopLevelCommas(string text)
    {
        var result = new List<string>();
        var depthParen = 0;
        var depthBracket = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(': depthParen++; break;
                case ')': if (depthParen > 0) depthParen--; break;
                case '[': depthBracket++; break;
                case ']': if (depthBracket > 0) depthBracket--; break;
                case ',' when depthParen == 0 && depthBracket == 0:
                    result.Add(text[start..i].Trim());
                    start = i + 1;
                    break;
            }
        }
        if (start <= text.Length)
            result.Add(text[start..].Trim());
        return result;
    }

    private static string LeadingIdentifier(string token)
    {
        var end = 0;
        while (end < token.Length && !char.IsWhiteSpace(token[end]) && token[end] is not '(' and not '[')
            end++;
        return token[..end].Trim();
    }

    private static bool TryParseSuffixNumber(string token, string suffix, out double value)
    {
        value = 0;
        var parts = token.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            if (string.Equals(parts[i + 1], suffix, StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                double.IsFinite(parsed))
            {
                value = parsed;
                return true;
            }
        }
        return false;
    }

    private static bool TryParseTimescale(string token, out uint timescale)
    {
        timescale = 0;
        var parts = token.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            if (!string.Equals(parts[i + 1], "tbn", StringComparison.OrdinalIgnoreCase))
                continue;
            var num = parts[i];
            var multiplier = 1.0;
            if (num.EndsWith('k') || num.EndsWith('K'))
            {
                multiplier = 1_000.0;
                num = num[..^1];
            }
            else if (num.EndsWith('m') || num.EndsWith('M'))
            {
                multiplier = 1_000_000.0;
                num = num[..^1];
            }
            if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
                double.IsFinite(parsed) && parsed > 0)
            {
                var scaled = parsed * multiplier;
                if (scaled is >= 1 and <= uint.MaxValue)
                {
                    timescale = (uint)Math.Round(scaled);
                    return true;
                }
            }
        }
        return false;
    }

    private static bool IsChannelLayoutToken(string token, out string layout, out int channels)
    {
        layout = "";
        channels = 0;
        var lower = token.Trim().ToLowerInvariant();
        if (lower.StartsWith("mono", StringComparison.Ordinal)) { layout = "mono"; channels = 1; return true; }
        if (lower.StartsWith("stereo", StringComparison.Ordinal)) { layout = "stereo"; channels = 2; return true; }
        if (lower.StartsWith("2.1", StringComparison.Ordinal)) { layout = "2.1"; channels = 3; return true; }
        if (lower.StartsWith("quad", StringComparison.Ordinal) || lower.StartsWith("4.0", StringComparison.Ordinal)) { layout = "quad"; channels = 4; return true; }
        if (lower.StartsWith("5.1", StringComparison.Ordinal)) { layout = "5.1"; channels = 6; return true; }
        if (lower.StartsWith("7.1", StringComparison.Ordinal)) { layout = "7.1"; channels = 8; return true; }
        if (TryParseSuffixNumber(lower, "channels", out var count) && count is >= 1 and <= 16)
        {
            channels = (int)Math.Round(count);
            layout = FormattableString.Invariant($"{channels}ch");
            return true;
        }
        return false;
    }

    internal static string EscapeConcatPath(string path) => path.Replace("\\", "/").Replace("'", "'\\''");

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
}
