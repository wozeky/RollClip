using System.Buffers.Binary;

namespace RollClip.Core;

public sealed record Mp4VideoInfo(
    TimeSpan Duration,
    int Width,
    int Height,
    bool HasEditList,
    double? FrameSeconds,
    double[]? KeyframeSeconds)
{
    public bool IsKeyframeAligned(double startSeconds) => NearestAlignedKeyframe(startSeconds).HasValue;

    public double? NearestAlignedKeyframe(double startSeconds)
    {
        if (!double.IsFinite(startSeconds) || startSeconds < 0)
            return null;
        if (startSeconds <= 0.001)
            return 0;
        if (HasEditList || KeyframeSeconds is null || KeyframeSeconds.Length == 0)
            return null;

        var tolerance = Math.Min(0.015, (FrameSeconds ?? (1.0 / 60)) * 0.5);
        foreach (var keyframe in KeyframeSeconds)
        {
            if (Math.Abs(keyframe - startSeconds) <= tolerance)
                return keyframe;
        }
        return null;
    }
}

public static class Mp4
{
    private const int MaxBoxes = 4096;
    private const int MaxTimingRuns = 4096;
    private const int MaxSyncSamples = 65536;

    public static TimeSpan? ReadDuration(string path)
    {
        using var stream = File.OpenRead(path);
        var remainingBoxes = MaxBoxes;
        return ReadBoxes(stream, stream.Length, inMovie: false, ref remainingBoxes);
    }

    public static Mp4VideoInfo? ReadVideoInfo(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return new VideoInfoReader(stream).Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool MatchesDuration(TimeSpan? duration, double seconds)
    {
        // Allow small timestamp differences from frame boundaries and audio padding.
        var tolerance = Math.Clamp(seconds * 0.25, 0.15, 0.5);
        return duration is { } actual && Math.Abs(actual.TotalSeconds - seconds) <= tolerance;
    }

    private static TimeSpan? ReadBoxes(Stream stream, long end, bool inMovie, ref int remainingBoxes)
    {
        TimeSpan? duration = null;
        var hasMedia = false;
        Span<byte> header = stackalloc byte[8];
        Span<byte> extendedSize = stackalloc byte[8];
        while (end - stream.Position >= header.Length)
        {
            if (--remainingBoxes < 0)
                return null;
            var start = stream.Position;
            stream.ReadExactly(header);
            ulong length = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (length == 1)
            {
                if (end - stream.Position < extendedSize.Length)
                    return null;
                stream.ReadExactly(extendedSize);
                length = BinaryPrimitives.ReadUInt64BigEndian(extendedSize);
            }
            else if (length == 0)
            {
                length = (ulong)(end - start);
            }
            if (length < (ulong)(stream.Position - start) || length > (ulong)(end - start))
                return null;

            var boxEnd = start + (long)length;
            var type = header[4..];
            if (!inMovie && type.SequenceEqual("moov"u8))
                duration = ReadBoxes(stream, boxEnd, inMovie: true, ref remainingBoxes);
            else if (inMovie && type.SequenceEqual("mvhd"u8))
                duration = ReadMovieHeader(stream, boxEnd);
            else if (!inMovie && type.SequenceEqual("mdat"u8) && boxEnd > stream.Position)
                hasMedia = true;
            stream.Position = boxEnd;
        }
        return stream.Position == end && (inMovie || hasMedia) ? duration : null;
    }

    private static TimeSpan? ReadMovieHeader(Stream stream, long end)
    {
        var start = stream.Position;
        if (start >= end)
            return null;
        var version = stream.ReadByte();
        var offset = version switch { 0 => 12, 1 => 20, _ => -1 };
        var size = version == 0 ? 8 : 12;
        if (offset < 0 || end - start < offset + size)
            return null;
        stream.Position = start + offset;
        Span<byte> fields = stackalloc byte[12];
        stream.ReadExactly(fields[..size]);
        var scale = BinaryPrimitives.ReadUInt32BigEndian(fields);
        ulong ticks = version == 0 ? BinaryPrimitives.ReadUInt32BigEndian(fields[4..])
            : BinaryPrimitives.ReadUInt64BigEndian(fields[4..]);
        var unknown = version == 0 ? uint.MaxValue : ulong.MaxValue;
        var seconds = scale == 0 ? 0 : (double)ticks / scale;
        if (ticks == unknown || !double.IsFinite(seconds) || seconds <= 0 || seconds >= TimeSpan.MaxValue.TotalSeconds - 1)
            return null;
        var duration = TimeSpan.FromSeconds(seconds);
        return duration > TimeSpan.Zero ? duration : null;
    }

    private readonly record struct Box(long Start, long End)
    {
        public long Size => End - Start;
    }

    private sealed class VideoInfoReader(Stream stream)
    {
        private int _remainingBoxes = MaxBoxes;

        public Mp4VideoInfo? Read()
        {
            var top = new Box(0, stream.Length);
            if (!TryScanTopLevel(top, out var movie))
                return null;

            var mvhd = Find(movie, "mvhd"u8);
            if (mvhd.Size <= 0)
                return null;
            stream.Position = mvhd.Start;
            if (ReadMovieHeader(stream, mvhd.End) is not { } duration)
                return null;

            var remainder = movie;
            while (Next(ref remainder, "trak"u8) is { } track)
            {
                var media = Find(track, "mdia"u8);
                var handler = Find(media, "hdlr"u8);
                if (handler.Size < 12 || ReadUInt32(handler.Start + 8) != BinaryPrimitives.ReadUInt32BigEndian("vide"u8))
                    continue;

                var (width, height) = ReadTrackDimensions(Find(track, "tkhd"u8));
                var hasEditList = ReadHasNonZeroEditList(Find(track, "edts"u8));
                var (frameSeconds, keyframes) = ReadTimingAndKeyframes(media);
                return new Mp4VideoInfo(duration, width, height, hasEditList, frameSeconds, keyframes);
            }

            return null;
        }

        private bool TryScanTopLevel(Box top, out Box movie)
        {
            movie = default;
            var hasMedia = false;
            var position = top.Start;
            Span<byte> header = stackalloc byte[8];
            Span<byte> extended = stackalloc byte[8];
            while (top.End - position >= 8)
            {
                if (--_remainingBoxes < 0)
                    return false;
                stream.Position = position;
                stream.ReadExactly(header);
                ulong length = BinaryPrimitives.ReadUInt32BigEndian(header);
                var headerSize = 8L;
                if (length == 1)
                {
                    if (top.End - position < 16)
                        return false;
                    stream.ReadExactly(extended);
                    length = BinaryPrimitives.ReadUInt64BigEndian(extended);
                    headerSize = 16;
                }
                else if (length == 0)
                {
                    length = (ulong)(top.End - position);
                }
                if (length < (ulong)headerSize || length > (ulong)(top.End - position))
                    return false;

                var boxEnd = position + (long)length;
                var type = header[4..];
                if (type.SequenceEqual("moov"u8))
                    movie = new Box(position + headerSize, boxEnd);
                else if (type.SequenceEqual("mdat"u8) && boxEnd > position + headerSize)
                    hasMedia = true;
                position = boxEnd;
            }
            return position == top.End && hasMedia && movie.Size > 0;
        }

        private (int Width, int Height) ReadTrackDimensions(Box tkhd)
        {
            if (tkhd.Size < 4)
                return (0, 0);
            var version = ReadUInt32(tkhd.Start) >> 24;
            var widthOffset = version switch { 0 => 76, 1 => 88, _ => -1 };
            if (widthOffset < 0 || tkhd.Size < widthOffset + 8)
                return (0, 0);
            var width = (int)(ReadUInt32(tkhd.Start + widthOffset) >> 16);
            var height = (int)(ReadUInt32(tkhd.Start + widthOffset + 4) >> 16);
            return width > 0 && height > 0 ? (width, height) : (0, 0);
        }

        private bool ReadHasNonZeroEditList(Box edts)
        {
            if (edts.Size <= 0)
                return false;
            var elst = Find(edts, "elst"u8);
            if (elst.Size < 8)
                return true;
            var version = ReadUInt32(elst.Start) >> 24;
            var entryCount = ReadUInt32(elst.Start + 4);
            if (entryCount == 0)
                return false;
            if (entryCount != 1)
                return true;
            if (version == 0 && elst.Size >= 20)
            {
                var mediaTime = unchecked((int)ReadUInt32(elst.Start + 12));
                var rate = ReadUInt32(elst.Start + 16);
                return !(mediaTime == 0 && rate == 0x00010000u);
            }
            if (version == 1 && elst.Size >= 28)
            {
                var mediaTime = unchecked((long)ReadUInt64(elst.Start + 16));
                var rate = ReadUInt32(elst.Start + 24);
                return !(mediaTime == 0 && rate == 0x00010000u);
            }
            return true;
        }

        private (double? FrameSeconds, double[]? Keyframes) ReadTimingAndKeyframes(Box media)
        {
            var mdhd = Find(media, "mdhd"u8);
            if (mdhd.Size < 4)
                return (null, null);
            var scaleOffset = (ReadUInt32(mdhd.Start) >> 24) switch { 0 => 12, 1 => 20, _ => -1 };
            if (scaleOffset < 0 || mdhd.Size < scaleOffset + 4)
                return (null, null);
            var scale = ReadUInt32(mdhd.Start + scaleOffset);
            if (scale == 0)
                return (null, null);

            var stbl = Find(Find(media, "minf"u8), "stbl"u8);
            var stts = Find(stbl, "stts"u8);
            if (stts.Size < 8 || ReadUInt32(stts.Start) != 0)
                return (null, null);
            var runCount = ReadUInt32(stts.Start + 4);
            if (runCount == 0 || runCount > MaxTimingRuns || stts.Size != 8 + 8L * runCount)
                return (null, null);

            var runs = new (uint Count, uint Delta)[runCount];
            var frequencies = new Dictionary<uint, long>();
            for (var i = 0; i < runCount; i++)
            {
                var offset = stts.Start + 8 + 8L * i;
                var samples = ReadUInt32(offset);
                var delta = ReadUInt32(offset + 4);
                if (samples == 0 || delta == 0)
                    return (null, null);
                runs[i] = (samples, delta);
                frequencies[delta] = frequencies.GetValueOrDefault(delta) + samples;
            }
            var frameSeconds = frequencies.MaxBy(pair => pair.Value).Key / (double)scale;
            if (frameSeconds is < 0.001 or > 1)
                frameSeconds = 0;

            double[]? keyframes = null;
            var stss = Find(stbl, "stss"u8);
            if (stss.Size >= 8 && ReadUInt32(stss.Start) == 0)
            {
                var syncCount = ReadUInt32(stss.Start + 4);
                if (syncCount is > 0 and <= MaxSyncSamples && stss.Size == 8 + 4L * syncCount)
                {
                    var list = new List<double>((int)syncCount);
                    var sampleNumber = 1UL;
                    var runIndex = 0;
                    var runOffset = 0U;
                    var ticks = 0UL;
                    var lastSample = 0U;
                    for (var i = 0; i < syncCount; i++)
                    {
                        var target = ReadUInt32(stss.Start + 8 + 4L * i);
                        if (target == 0 || target <= lastSample)
                        {
                            list.Clear();
                            break;
                        }
                        lastSample = target;
                        while (runIndex < runs.Length && sampleNumber < target)
                        {
                            var remainingInRun = runs[runIndex].Count - runOffset;
                            var needed = target - sampleNumber;
                            var step = Math.Min(remainingInRun, needed);
                            ticks += step * runs[runIndex].Delta;
                            sampleNumber += step;
                            runOffset += (uint)step;
                            if (runOffset == runs[runIndex].Count)
                            {
                                runIndex++;
                                runOffset = 0;
                            }
                        }
                        if (sampleNumber != target)
                            break;
                        list.Add(ticks / (double)scale);
                    }
                    if (list.Count > 0)
                        keyframes = [.. list];
                }
            }

            return (frameSeconds > 0 ? frameSeconds : null, keyframes);
        }

        private Box Find(Box parent, ReadOnlySpan<byte> type) => Next(ref parent, type) ?? default;

        private Box? Next(ref Box remainder, ReadOnlySpan<byte> type)
        {
            Span<byte> header = stackalloc byte[8];
            while (remainder.Size >= 8 && _remainingBoxes-- > 0)
            {
                stream.Position = remainder.Start;
                stream.ReadExactly(header);
                var matches = header[4..].SequenceEqual(type);
                ulong length = BinaryPrimitives.ReadUInt32BigEndian(header);
                if (length == 1)
                {
                    if (remainder.Size < 16)
                        return null;
                    stream.ReadExactly(header);
                    length = BinaryPrimitives.ReadUInt64BigEndian(header);
                }
                else if (length == 0)
                {
                    length = (ulong)remainder.Size;
                }
                if (length > (ulong)remainder.Size || length < (ulong)(stream.Position - remainder.Start))
                    return null;
                remainder = new Box(remainder.Start + (long)length, remainder.End);
                if (matches)
                    return new Box(stream.Position, remainder.Start);
            }
            return null;
        }

        private uint ReadUInt32(long offset)
        {
            Span<byte> bytes = stackalloc byte[4];
            if (stream.Position != offset)
                stream.Position = offset;
            stream.ReadExactly(bytes);
            return BinaryPrimitives.ReadUInt32BigEndian(bytes);
        }

        private ulong ReadUInt64(long offset)
        {
            Span<byte> bytes = stackalloc byte[8];
            if (stream.Position != offset)
                stream.Position = offset;
            stream.ReadExactly(bytes);
            return BinaryPrimitives.ReadUInt64BigEndian(bytes);
        }
    }
}
