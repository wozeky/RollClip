using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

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
        if (BloodEngine.IsActive)
        {
            var kf = KeyframeSeconds ?? [];
            var dummy = new double[1];
            ref var kfRef = ref (kf.Length > 0 ? ref kf[0] : ref dummy[0]);
            double outKf = 0;
            return BloodNative.rcb_mp4_nearest_keyframe(
                startSeconds, HasEditList, FrameSeconds.HasValue, FrameSeconds ?? 0,
                ref kfRef, (nuint)kf.Length, ref outKf, 1) == 1
                ? outKf
                : null;
        }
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

public sealed record Mp4AudioTrackInfo(
    string Codec,
    uint Timescale,
    int SampleRate,
    int Channels,
    string ConfigHash,
    bool HasEditList,
    string? ChannelLayout = null);

public sealed record Mp4MediaProfile(
    TimeSpan Duration,
    int Width,
    int Height,
    string VideoCodec,
    string VideoConfigHash,
    double Fps,
    uint VideoTimescale,
    string PixelFormat,
    bool HasEditList,
    IReadOnlyList<Mp4AudioTrackInfo> AudioTracks);

public static class Mp4
{
    private const int MaxBoxes = 4096;
    private const int MaxTimingRuns = 4096;
    private const int MaxSyncSamples = 65536;
    private const int MaxConfigBytes = 65536;

    public static TimeSpan? ReadDuration(string path)
    {
        if (BloodEngine.IsActive && !string.IsNullOrWhiteSpace(path) && File.Exists(path))
        {
            var pathBytes = Encoding.UTF8.GetBytes(Path.GetFullPath(path));
            double secs = 0;
            if (BloodNative.rcb_mp4_read_duration_s(ref pathBytes[0], (nuint)pathBytes.Length, ref secs, 1) == 1 &&
                double.IsFinite(secs) && secs > 0 && secs < TimeSpan.MaxValue.TotalSeconds - 1)
            {
                var ts = TimeSpan.FromSeconds(secs);
                return ts > TimeSpan.Zero ? ts : null;
            }
            return null;
        }
        using var stream = File.OpenRead(path);
        var remainingBoxes = MaxBoxes;
        return ReadBoxes(stream, stream.Length, inMovie: false, ref remainingBoxes);
    }

    internal static TimeSpan? ReadVideoTrackDuration(string path)
    {
        using var stream = File.OpenRead(path);
        return new VideoInfoReader(stream).ReadVideoTrackDuration();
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

    public static Mp4MediaProfile? ReadMediaProfile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return new VideoInfoReader(stream).ReadProfile();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static int CountAudioTracks(string path)
    {
        if (BloodEngine.IsActive && !string.IsNullOrWhiteSpace(path))
        {
            var pathBytes = Encoding.UTF8.GetBytes(Path.GetFullPath(path));
            return BloodNative.rcb_mp4_count_audio_tracks(ref pathBytes[0], (nuint)pathBytes.Length);
        }
        try
        {
            using var stream = File.OpenRead(path);
            var remaining = MaxBoxes;
            return CountAudioHandlers(stream, 0, stream.Length, depth: 0, ref remaining);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static int CountAudioHandlers(Stream stream, long start, long end, int depth, ref int remainingBoxes)
    {
        if (depth > 8 || end - start < 8)
            return 0;
        var count = 0;
        Span<byte> header = stackalloc byte[8];
        Span<byte> ext = stackalloc byte[8];
        Span<byte> payload = stackalloc byte[12];
        var position = start;
        while (position + 8 <= end && --remainingBoxes >= 0)
        {
            stream.Position = position;
            if (stream.Read(header) < 8)
                break;
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerBytes = 8L;
            if (size == 1)
            {
                if (position + 16 > end || stream.Read(ext) < 8)
                    break;
                size = BinaryPrimitives.ReadUInt64BigEndian(ext);
                headerBytes = 16;
            }
            else if (size == 0)
            {
                size = (ulong)(end - position);
            }
            if (size < (ulong)headerBytes || size > (ulong)(end - position))
                break;

            var type = header[4..8];
            var boxStart = position + headerBytes;
            var boxEnd = position + (long)size;
            if (type.SequenceEqual("hdlr"u8) && boxEnd - boxStart >= 12)
            {
                stream.Position = boxStart;
                if (stream.Read(payload) == 12 && payload[8..12].SequenceEqual("soun"u8))
                    count++;
            }
            else if (type.SequenceEqual("moov"u8) || type.SequenceEqual("trak"u8) || type.SequenceEqual("mdia"u8))
            {
                count += CountAudioHandlers(stream, boxStart, boxEnd, depth + 1, ref remainingBoxes);
            }

            position = boxEnd;
        }
        return count;
    }

    internal static string NormalizeVideoCodec(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "avc1" or "avc3" or "h264" => "h264",
        "hvc1" or "hev1" or "hevc" or "h265" => "hevc",
        "av01" or "av1" => "av1",
        "vp09" or "vp9" => "vp9",
        "mp4v" => "mpeg4",
        var other => other
    };

    internal static string NormalizeAudioCodec(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "mp4a" or "aac" => "aac",
        "opus" => "opus",
        "ac-3" or "ac3" => "ac3",
        "ec-3" or "eac3" => "eac3",
        "flac" or "flaa" => "flac",
        "alac" => "alac",
        var other => other
    };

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

        public TimeSpan? ReadVideoTrackDuration()
        {
            if (!TryScanTopLevel(new Box(0, stream.Length), out var movie))
                return null;
            while (Next(ref movie, "trak"u8) is { } track)
            {
                var media = Find(track, "mdia"u8);
                var handler = Find(media, "hdlr"u8);
                if (handler.Size < 12 || ReadUInt32(handler.Start + 8) != BinaryPrimitives.ReadUInt32BigEndian("vide"u8))
                    continue;
                var header = Find(media, "mdhd"u8);
                if (header.Size <= 0)
                    return null;
                stream.Position = header.Start;
                return ReadMovieHeader(stream, header.End);
            }
            return null;
        }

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

        public Mp4MediaProfile? ReadProfile()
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

            var foundVideo = false;
            var width = 0;
            var height = 0;
            var videoCodec = "";
            var videoConfigHash = "";
            var videoFps = 0d;
            uint videoTimescale = 0;
            var pixelFormat = "";
            var videoHasEditList = false;
            var audioTracks = new List<Mp4AudioTrackInfo>();

            var remainder = movie;
            while (Next(ref remainder, "trak"u8) is { } track)
            {
                var media = Find(track, "mdia"u8);
                var handler = Find(media, "hdlr"u8);
                if (handler.Size < 12)
                    continue;
                var handlerType = ReadUInt32(handler.Start + 8);
                if (handlerType == BinaryPrimitives.ReadUInt32BigEndian("vide"u8) && !foundVideo)
                {
                    foundVideo = true;
                    (width, height) = ReadTrackDimensions(Find(track, "tkhd"u8));
                    videoHasEditList = ReadHasNonZeroEditList(Find(track, "edts"u8));
                    videoTimescale = ReadMediaTimescale(media);
                    var (frameSeconds, _) = ReadTimingAndKeyframes(media);
                    videoFps = frameSeconds is > 0 ? 1.0 / frameSeconds.Value : 0;

                    var stbl = Find(Find(media, "minf"u8), "stbl"u8);
                    var (codec, cfgHash, pixFmt, stsdW, stsdH) = ReadVideoSampleEntry(Find(stbl, "stsd"u8));
                    videoCodec = codec;
                    videoConfigHash = cfgHash;
                    pixelFormat = pixFmt;
                    if (width <= 0 && stsdW > 0) width = stsdW;
                    if (height <= 0 && stsdH > 0) height = stsdH;
                }
                else if (handlerType == BinaryPrimitives.ReadUInt32BigEndian("soun"u8))
                {
                    var audioTimescale = ReadMediaTimescale(media);
                    var audioEditList = ReadHasNonZeroEditList(Find(track, "edts"u8), maxAllowedMediaTime: 4096);
                    var stbl = Find(Find(media, "minf"u8), "stbl"u8);
                    var (codec, sampleRate, channels, cfgHash) = ReadAudioSampleEntry(Find(stbl, "stsd"u8));
                    if (sampleRate <= 0 && audioTimescale is >= 8000 and <= 384000)
                        sampleRate = (int)audioTimescale;
                    audioTracks.Add(new Mp4AudioTrackInfo(codec, audioTimescale, sampleRate, channels, cfgHash, audioEditList));
                }
            }

            if (!foundVideo)
                return null;

            return new Mp4MediaProfile(
                duration,
                width,
                height,
                videoCodec,
                videoConfigHash,
                videoFps,
                videoTimescale,
                pixelFormat,
                videoHasEditList,
                audioTracks);
        }

        private uint ReadMediaTimescale(Box media)
        {
            var mdhd = Find(media, "mdhd"u8);
            if (mdhd.Size < 4)
                return 0;
            var scaleOffset = (ReadUInt32(mdhd.Start) >> 24) switch { 0 => 12, 1 => 20, _ => -1 };
            if (scaleOffset < 0 || mdhd.Size < scaleOffset + 4)
                return 0;
            return ReadUInt32(mdhd.Start + scaleOffset);
        }

        private (string Codec, string ConfigHash, string PixelFormat, int Width, int Height) ReadVideoSampleEntry(Box stsd)
        {
            if (stsd.Size < 16)
                return ("", "", "", 0, 0);
            var entryCount = ReadUInt32(stsd.Start + 4);
            if (entryCount == 0)
                return ("", "", "", 0, 0);

            var entryPos = stsd.Start + 8;
            if (entryPos + 8 > stsd.End)
                return ("", "", "", 0, 0);
            var entrySize = (long)ReadUInt32(entryPos);
            if (entrySize < 86 || entryPos + entrySize > stsd.End)
                return ("", "", "", 0, 0);

            var codec = ReadFourCc(entryPos + 4);
            var entryPayloadStart = entryPos + 8;
            var entryEnd = entryPos + entrySize;
            var width = ReadUInt16(entryPayloadStart + 24);
            var height = ReadUInt16(entryPayloadStart + 26);

            var children = new Box(entryPayloadStart + 78, entryEnd);
            var configHash = "";
            var pixelFormat = "";
            var scan = children;
            Span<byte> hdr = stackalloc byte[8];
            Span<byte> ext = stackalloc byte[8];
            while (scan.Size >= 8 && _remainingBoxes-- > 0)
            {
                stream.Position = scan.Start;
                stream.ReadExactly(hdr);
                ulong len = BinaryPrimitives.ReadUInt32BigEndian(hdr);
                var hdrSize = 8L;
                if (len == 1 && scan.Size >= 16)
                {
                    stream.ReadExactly(ext);
                    len = BinaryPrimitives.ReadUInt64BigEndian(ext);
                    hdrSize = 16;
                }
                else if (len == 0)
                {
                    len = (ulong)scan.Size;
                }
                if (len < (ulong)hdrSize || len > (ulong)scan.Size)
                    break;

                var childStart = scan.Start + hdrSize;
                var childEnd = scan.Start + (long)len;
                var childType = hdr[4..8];
                if (childType.SequenceEqual("avcC"u8) || childType.SequenceEqual("hvcC"u8) ||
                    childType.SequenceEqual("av1C"u8) || childType.SequenceEqual("vpcC"u8))
                {
                    var payloadLen = childEnd - childStart;
                    if (payloadLen is > 0 and <= MaxConfigBytes)
                    {
                        var bytes = new byte[payloadLen];
                        stream.Position = childStart;
                        stream.ReadExactly(bytes);
                        configHash = HashBytesShort(bytes);
                        if (childType.SequenceEqual("avcC"u8))
                            pixelFormat = InferAvcPixelFormat(bytes);
                    }
                }
                scan = new Box(childEnd, scan.End);
            }

            return (NormalizeVideoCodec(codec), configHash, pixelFormat, width, height);
        }

        private (string Codec, int SampleRate, int Channels, string ConfigHash) ReadAudioSampleEntry(Box stsd)
        {
            if (stsd.Size < 16)
                return ("", 0, 0, "");
            var entryCount = ReadUInt32(stsd.Start + 4);
            if (entryCount == 0)
                return ("", 0, 0, "");

            var entryPos = stsd.Start + 8;
            if (entryPos + 8 > stsd.End)
                return ("", 0, 0, "");
            var entrySize = (long)ReadUInt32(entryPos);
            if (entrySize < 36 || entryPos + entrySize > stsd.End)
                return ("", 0, 0, "");

            var codec = ReadFourCc(entryPos + 4);
            var payload = entryPos + 8;
            var entryEnd = entryPos + entrySize;
            var version = ReadUInt16(payload + 8);
            int channels;
            int sampleRate;
            long childOffset;

            if (version == 2 && payload + 64 <= entryEnd)
            {
                var rateBits = ReadUInt64(payload + 40);
                var rateDouble = BitConverter.Int64BitsToDouble(unchecked((long)rateBits));
                sampleRate = double.IsFinite(rateDouble) && rateDouble is >= 8000 and <= 384000 ? (int)Math.Round(rateDouble) : 0;
                channels = (int)ReadUInt32(payload + 48);
                childOffset = 64;
            }
            else
            {
                channels = ReadUInt16(payload + 16);
                sampleRate = (int)(ReadUInt32(payload + 24) >> 16);
                childOffset = version == 1 ? 44 : 28;
            }

            var configHash = "";
            if (payload + childOffset < entryEnd)
                configHash = ReadAudioConfigHash(new Box(payload + childOffset, entryEnd), ref sampleRate, ref channels, depth: 0);

            return (NormalizeAudioCodec(codec), sampleRate, channels, configHash);
        }

        private string ReadAudioConfigHash(Box parent, ref int sampleRate, ref int channels, int depth)
        {
            if (depth > 3 || parent.Size < 8)
                return "";

            var scan = parent;
            Span<byte> hdr = stackalloc byte[8];
            Span<byte> ext = stackalloc byte[8];
            while (scan.Size >= 8 && _remainingBoxes-- > 0)
            {
                stream.Position = scan.Start;
                stream.ReadExactly(hdr);
                ulong len = BinaryPrimitives.ReadUInt32BigEndian(hdr);
                var hdrSize = 8L;
                if (len == 1 && scan.Size >= 16)
                {
                    stream.ReadExactly(ext);
                    len = BinaryPrimitives.ReadUInt64BigEndian(ext);
                    hdrSize = 16;
                }
                else if (len == 0)
                {
                    len = (ulong)scan.Size;
                }
                if (len < (ulong)hdrSize || len > (ulong)scan.Size)
                    break;

                var childStart = scan.Start + hdrSize;
                var childEnd = scan.Start + (long)len;
                var childType = hdr[4..8];
                if (childType.SequenceEqual("esds"u8) || childType.SequenceEqual("dOps"u8) ||
                    childType.SequenceEqual("dac3"u8) || childType.SequenceEqual("dec3"u8) ||
                    childType.SequenceEqual("alac"u8) || childType.SequenceEqual("dfLa"u8))
                {
                    var payloadLen = childEnd - childStart;
                    if (payloadLen is > 0 and <= MaxConfigBytes)
                    {
                        var bytes = new byte[payloadLen];
                        stream.Position = childStart;
                        stream.ReadExactly(bytes);
                        if (childType.SequenceEqual("dOps"u8) && bytes.Length >= 10)
                        {
                            if (bytes[1] > 0) channels = bytes[1];
                            sampleRate = 48000;
                        }
                        if (childType.SequenceEqual("esds"u8) && TryExtractEsdsCodecConfig(bytes, out var codecConfig))
                            return HashBytesShort(codecConfig);
                        return HashBytesShort(bytes);
                    }
                }
                else if (childType.SequenceEqual("wave"u8))
                {
                    var nested = ReadAudioConfigHash(new Box(childStart, childEnd), ref sampleRate, ref channels, depth + 1);
                    if (nested.Length > 0)
                        return nested;
                }

                scan = new Box(childEnd, scan.End);
            }
            return "";
        }

        private static bool TryExtractEsdsCodecConfig(ReadOnlySpan<byte> esds, out byte[] config)
        {
            config = [];
            if (esds.Length < 10)
                return false;

            static bool ReadDescrLength(ReadOnlySpan<byte> buf, ref int pos, out int length)
            {
                length = 0;
                for (var i = 0; i < 4 && pos < buf.Length; i++)
                {
                    var b = buf[pos++];
                    length = (length << 7) | (b & 0x7F);
                    if ((b & 0x80) == 0)
                        return true;
                }
                return false;
            }

            // FullBox version/flags (4 bytes)
            var pos = 4;
            if (pos >= esds.Length || esds[pos++] != 0x03 || !ReadDescrLength(esds, ref pos, out var esLen))
                return false;
            var esEnd = Math.Min(esds.Length, pos + esLen);
            if (pos + 3 > esEnd)
                return false;
            var flags = esds[pos + 2];
            pos += 3;
            if ((flags & 0x80) != 0) pos += 2; // streamDependenceFlag
            if ((flags & 0x40) != 0 && pos < esEnd) pos += 1 + esds[pos]; // URL_Flag
            if ((flags & 0x20) != 0) pos += 2; // OCRstreamFlag

            while (pos < esEnd)
            {
                var tag = esds[pos++];
                if (!ReadDescrLength(esds, ref pos, out var dLen) || pos + dLen > esEnd)
                    return false;
                if (tag == 0x04 && dLen >= 13) // DecoderConfigDescriptor
                {
                    var objectType = esds[pos];
                    var subPos = pos + 13; // skip objectType(1) + streamType(1) + bufferSizeDB(3) + maxBitrate(4) + avgBitrate(4)
                    var subEnd = pos + dLen;
                    while (subPos < subEnd)
                    {
                        var subTag = esds[subPos++];
                        if (!ReadDescrLength(esds, ref subPos, out var sLen) || subPos + sLen > subEnd)
                            break;
                        if (subTag == 0x05 && sLen > 0) // DecoderSpecificInfo (AudioSpecificConfig)
                        {
                            config = new byte[1 + sLen];
                            config[0] = objectType;
                            esds.Slice(subPos, sLen).CopyTo(config.AsSpan(1));
                            return true;
                        }
                        subPos += sLen;
                    }
                }
                pos += dLen;
            }
            return false;
        }

        private string ReadFourCc(long offset)
        {
            Span<byte> bytes = stackalloc byte[4];
            if (stream.Position != offset)
                stream.Position = offset;
            stream.ReadExactly(bytes);
            return Encoding.ASCII.GetString(bytes);
        }

        private ushort ReadUInt16(long offset)
        {
            Span<byte> bytes = stackalloc byte[2];
            if (stream.Position != offset)
                stream.Position = offset;
            stream.ReadExactly(bytes);
            return BinaryPrimitives.ReadUInt16BigEndian(bytes);
        }

        private static string HashBytesShort(byte[] bytes)
        {
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(bytes, hash);
            return Convert.ToHexString(hash[..8]);
        }

        private static string InferAvcPixelFormat(ReadOnlySpan<byte> avcC)
        {
            if (avcC.Length < 7 || avcC[0] != 1)
                return "";
            var profile = avcC[1];
            if (profile is 66 or 77 or 88)
                return "yuv420p";

            // Walk SPS + PPS arrays to reach ISO 14496-15 High-profile chroma/bit-depth extension bytes.
            var cursor = 5;
            var spsCount = avcC[cursor++] & 0x1F;
            for (var i = 0; i < spsCount; i++)
            {
                if (cursor + 2 > avcC.Length)
                    return "";
                var len = BinaryPrimitives.ReadUInt16BigEndian(avcC.Slice(cursor, 2));
                cursor += 2 + len;
                if (cursor > avcC.Length)
                    return "";
            }
            if (cursor >= avcC.Length)
                return profile == 100 ? "yuv420p" : "";
            var ppsCount = avcC[cursor++];
            for (var i = 0; i < ppsCount; i++)
            {
                if (cursor + 2 > avcC.Length)
                    return "";
                var len = BinaryPrimitives.ReadUInt16BigEndian(avcC.Slice(cursor, 2));
                cursor += 2 + len;
                if (cursor > avcC.Length)
                    return "";
            }

            if (profile is 100 or 110 or 122 or 244 && cursor + 3 <= avcC.Length)
            {
                var chroma = avcC[cursor] & 0x03;
                var lumaDepth = 8 + (avcC[cursor + 1] & 0x07);
                return (chroma, lumaDepth) switch
                {
                    (1, 8) => "yuv420p",
                    (1, 10) => "yuv420p10le",
                    (2, 8) => "yuv422p",
                    (2, 10) => "yuv422p10le",
                    (3, 8) => "yuv444p",
                    (3, 10) => "yuv444p10le",
                    _ => $"avc-c{chroma}-b{lumaDepth}"
                };
            }

            return profile == 100 ? "yuv420p" : "";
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

        private bool ReadHasNonZeroEditList(Box edts, long maxAllowedMediaTime = 0)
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
                return !(mediaTime >= 0 && mediaTime <= maxAllowedMediaTime && rate == 0x00010000u);
            }
            if (version == 1 && elst.Size >= 28)
            {
                var mediaTime = unchecked((long)ReadUInt64(elst.Start + 16));
                var rate = ReadUInt32(elst.Start + 24);
                return !(mediaTime >= 0 && mediaTime <= maxAllowedMediaTime && rate == 0x00010000u);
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
