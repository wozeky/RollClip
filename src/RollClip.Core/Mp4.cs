using System.Buffers.Binary;

namespace RollClip.Core;

public static class Mp4
{
    private const int MaxBoxes = 4096;

    public static TimeSpan? ReadDuration(string path)
    {
        using var stream = File.OpenRead(path);
        var remainingBoxes = MaxBoxes;
        return ReadBoxes(stream, stream.Length, inMovie: false, ref remainingBoxes);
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
}
