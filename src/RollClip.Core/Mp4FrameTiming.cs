using System.Buffers.Binary;

namespace RollClip.Core;

public sealed record Mp4FrameTiming(double FrameSeconds, double? LastFrameSeconds)
{
    public double FrameStart(double position)
    {
        // FFmpeg seeks forward. Round down, allowing for TimeSpan truncation at a boundary.
        var frame = Math.Floor((position + 1.0 / TimeSpan.TicksPerSecond) / FrameSeconds);
        return Math.Min(frame * FrameSeconds, LastFrameSeconds ?? double.MaxValue);
    }

    public static Mp4FrameTiming? Read(string path)
    {
        if (BloodEngine.IsActive && !string.IsNullOrWhiteSpace(path))
        {
            var pathBytes = System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path));
            Span<double> outF64 = stackalloc double[2];
            int hasLast = 0;
            if (BloodNative.rcb_mp4_read_frame_timing(
                    ref pathBytes[0], (nuint)pathBytes.Length,
                    ref System.Runtime.InteropServices.MemoryMarshal.GetReference(outF64), 2,
                    ref hasLast, 1) == 1)
            {
                return new Mp4FrameTiming(outF64[0], hasLast == 1 ? outF64[1] : null);
            }
            return null;
        }
        try
        {
            using var stream = File.OpenRead(path);
            return new Reader(stream).ReadVideoTiming();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private readonly record struct Box(long Start, long End)
    {
        public long Size => End - Start;
    }

    private sealed class Reader(Stream stream)
    {
        private const int MaxTimingRuns = 4096;
        private int _remainingBoxes = 4096;

        public Mp4FrameTiming? ReadVideoTiming()
        {
            var movie = Find(new Box(0, stream.Length), "moov"u8);
            while (Next(ref movie, "trak"u8) is { } track)
            {
                var media = Find(track, "mdia"u8);
                var handler = Find(media, "hdlr"u8);
                if (handler.Size < 12 || ReadUInt32(handler.Start + 8) != BinaryPrimitives.ReadUInt32BigEndian("vide"u8))
                    continue;

                var header = Find(media, "mdhd"u8);
                if (header.Size < 4)
                    return null;
                var offset = (ReadUInt32(header.Start) >> 24) switch { 0 => 12, 1 => 20, _ => -1 };
                if (offset < 0 || header.Size < offset + 4)
                    return null;
                var scale = ReadUInt32(header.Start + offset);
                var table = Find(Find(media, "minf"u8), "stbl"u8);
                return ReadInterval(Find(table, "stts"u8), scale);
            }
            return null;
        }

        private Mp4FrameTiming? ReadInterval(Box timing, uint scale)
        {
            if (scale == 0 || timing.Size < 8 || ReadUInt32(timing.Start) != 0)
                return null;
            var count = ReadUInt32(timing.Start + 4);
            if (count == 0 || timing.Size != 8 + 8L * count)
                return null;

            // Weight each delta by frame count so a short first/last frame doesn't distort the step.
            double totalTicks = 0;
            uint lastDelta = 0;
            var frequencies = new Dictionary<uint, long>();
            for (var i = 0; i < Math.Min(count, MaxTimingRuns); i++)
            {
                var offset = timing.Start + 8 + 8L * i;
                var samples = ReadUInt32(offset);
                var delta = ReadUInt32(offset + 4);
                if (samples == 0 || delta == 0)
                    return null;
                totalTicks += (double)samples * delta;
                lastDelta = delta;
                frequencies[delta] = frequencies.GetValueOrDefault(delta) + samples;
            }
            var seconds = frequencies.MaxBy(pair => pair.Value).Key / (double)scale;
            if (seconds is < 0.001 or > 1)
                return null;
            return new Mp4FrameTiming(seconds, count <= MaxTimingRuns ? (totalTicks - lastDelta) / scale : null);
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
                    length = (ulong)remainder.Size;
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
    }
}
