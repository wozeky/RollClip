using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RollClip.Core;

/// <summary>
/// Stitches 2–12 local MP4 clips into a single montage MP4.
/// Uses fast lossless stream copy when dimensions and audio presence match,
/// falling back automatically to hardware-accelerated normalized re-encoding
/// for mixed resolutions, frame rates, or audio layouts.
/// </summary>
public static class ClipMerge
{
    public const int MinClips = 2;
    public const int MaxClips = 12;

    public static bool CanStreamCopy(IReadOnlyList<Mp4VideoInfo> infos, IReadOnlyList<bool> hasAudio)
    {
        if (infos.Count < MinClips || infos.Count != hasAudio.Count)
            return false;
        var first = infos[0];
        if (first.Width <= 0 || first.Height <= 0)
            return false;
        var firstAudio = hasAudio[0];
        for (var i = 1; i < infos.Count; i++)
        {
            if (infos[i].Width != first.Width || infos[i].Height != first.Height || hasAudio[i] != firstAudio)
                return false;
        }
        return true;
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

    internal static string BuildNormalizeFilterGraph(int targetWidth, int targetHeight, IReadOnlyList<bool> hasAudio, IReadOnlyList<double> durations)
    {
        if (hasAudio.Count < MinClips || hasAudio.Count != durations.Count)
            throw new ArgumentException("At least two clips are required for montage merge.");
        var anyAudio = hasAudio.Any(a => a);
        var sb = new StringBuilder();
        var w = Math.Max(2, targetWidth & ~1);
        var h = Math.Max(2, targetHeight & ~1);

        for (var i = 0; i < hasAudio.Count; i++)
        {
            sb.Append(FormattableString.Invariant(
                $"[{i}:v:0]scale={w}:{h}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={w}:{h}:(ow-iw)/2:(oh-ih)/2:black,setsar=1,format=yuv420p,setpts=PTS-STARTPTS[v{i}];"));

            if (anyAudio)
            {
                if (hasAudio[i])
                {
                    sb.Append(FormattableString.Invariant(
                        $"[{i}:a:0]aformat=sample_fmts=fltp:sample_rates=48000:channel_layouts=stereo,asetpts=PTS-STARTPTS[a{i}];"));
                }
                else
                {
                    var dur = Math.Max(0.1, durations[i]).ToString("F3", CultureInfo.InvariantCulture);
                    sb.Append(FormattableString.Invariant(
                        $"anullsrc=channel_layout=stereo:sample_rate=48000,atrim=0:{dur},asetpts=PTS-STARTPTS[a{i}];"));
                }
            }
        }

        for (var i = 0; i < hasAudio.Count; i++)
        {
            sb.Append(FormattableString.Invariant($"[v{i}]"));
            if (anyAudio)
                sb.Append(FormattableString.Invariant($"[a{i}]"));
        }

        sb.Append(anyAudio
            ? FormattableString.Invariant($"concat=n={hasAudio.Count}:v=1:a=1[vout][aout]")
            : FormattableString.Invariant($"concat=n={hasAudio.Count}:v=1:a=0[vout]"));
        return sb.ToString();
    }

    internal static bool HasAudioTrack(string path)
    {
        // Inspect MP4 container boxes cleanly for a 'soun' handler type (zero FFmpeg invocation needed).
        try
        {
            using var stream = File.OpenRead(path);
            return ContainsAudioHandler(stream, 0, stream.Length, depth: 0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool ContainsAudioHandler(FileStream stream, long start, long end, int depth)
    {
        if (depth > 8 || end - start < 8)
            return false;
        var header = new byte[16];
        var position = start;
        while (position + 8 <= end)
        {
            stream.Position = position;
            if (stream.Read(header, 0, 8) < 8)
                return false;
            var size32 = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(0, 4));
            long size = size32;
            var headerBytes = 8L;
            if (size == 1)
            {
                if (position + 16 > end || stream.Read(header, 8, 8) < 8)
                    return false;
                size = (long)System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8, 8));
                headerBytes = 16;
            }
            else if (size == 0)
            {
                size = end - position;
            }
            if (size < headerBytes || position + size > end)
                return false;

            var type = header.AsSpan(4, 4);
            if (type.SequenceEqual("hdlr"u8))
            {
                if (size >= headerBytes + 12)
                {
                    var payload = new byte[12];
                    stream.Position = position + headerBytes;
                    if (stream.Read(payload, 0, 12) == 12 && payload.AsSpan(8, 4).SequenceEqual("soun"u8))
                        return true;
                }
            }
            else if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8) || type.SequenceEqual("mdia"u8))
            {
                if (ContainsAudioHandler(stream, position + headerBytes, position + size, depth + 1))
                    return true;
            }

            position += size;
        }
        return false;
    }

    public static async Task<string> MergeAsync(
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
        var hasAudio = new bool[sources.Count];
        var durations = new double[sources.Count];
        double expectedSeconds = 0;

        for (var i = 0; i < sources.Count; i++)
        {
            var full = Path.GetFullPath(sources[i]);
            if (!File.Exists(full) || ClipStore.HasSymbolicLinkAncestor(full))
                throw new IOException($"Source clip could not be accessed: {Path.GetFileName(full)}");
            var info = Mp4.ReadVideoInfo(full) ?? throw new IOException($"Source clip is unreadable: {Path.GetFileName(full)}");
            if (info.Duration.TotalSeconds < 0.1)
                throw new IOException($"Source clip duration is too short: {Path.GetFileName(full)}");

            fullSources[i] = full;
            infos[i] = info;
            hasAudio[i] = HasAudioTrack(full);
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
            // Fast path: lossless stream copy when all clips share matching resolution and audio presence.
            if (CanStreamCopy(infos, hasAudio))
            {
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
                if (hasAudio[0])
                    copyArgs.AddRange(["-map", "0:a:0?"]);
                copyArgs.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);

                try
                {
                    await ClipExport.RunAsync(ffmpeg, copyArgs, expectedSeconds, progress, cancellationToken);
                    var mergedDuration = Mp4.ReadDuration(temporary);
                    if (mergedDuration is { } actual && Math.Abs(actual.TotalSeconds - expectedSeconds) <= Math.Max(0.4, 0.04 * expectedSeconds))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        File.Move(temporary, destinationPath, overwrite: true);
                        progress?.Report(1);
                        return destination;
                    }
                }
                catch (IOException error)
                {
                    Trace.WriteLine($"ClipMerge stream-copy fallback: {error.Message}");
                }
                TryDeleteFile(temporary);
            }

            // Normalized hardware-accelerated re-encode path for mixed resolutions / frame rates / audio layouts.
            var (targetW, targetH) = ResolveTargetDimensions(infos);
            var filter = BuildNormalizeFilterGraph(targetW, targetH, hasAudio, durations);
            var anyAudio = hasAudio.Any(a => a);
            var bitrate = Math.Clamp(RecordingFormat.AutoBitrateMbps(targetW, targetH, 60) * 1_000_000, 8_000_000, 100_000_000);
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
                    if (anyAudio)
                        args.AddRange(["-map", "[aout]", "-c:a", "aac", "-b:a", "160k"]);
                    else
                        args.Add("-an");
                    args.AddRange(["-avoid_negative_ts", "make_zero", "-movflags", "+faststart", "-f", "mp4", temporary]);

                    await ClipExport.RunAsync(ffmpeg, args, expectedSeconds, progress, cancellationToken);
                    ClipExport.VerifyDuration(temporary, expectedSeconds);
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(temporary, destinationPath, overwrite: true);
                    progress?.Report(1);
                    return destination;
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
