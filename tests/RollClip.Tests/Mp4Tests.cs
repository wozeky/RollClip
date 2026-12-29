using System.Buffers.Binary;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class Mp4Tests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void ReadsMovieDurationFromVersionedHeaders(int version)
    {
        var file = Path.GetTempFileName();
        try
        {
            var offset = version == 0 ? 12 : 20;
            var bytes = new byte[16 + offset + (version == 0 ? 8 : 12)];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)bytes.Length);
            "moov"u8.CopyTo(bytes.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), (uint)bytes.Length - 8);
            "mvhd"u8.CopyTo(bytes.AsSpan(12));
            bytes[16] = (byte)version;
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16 + offset), 1000);
            if (version == 0)
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20 + offset), 16250);
            else
                BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(20 + offset), 16250);
            File.WriteAllBytes(file, bytes);
            Assert.Null(Mp4.ReadDuration(file));
            byte[] media = [0, 0, 0, 10, (byte)'m', (byte)'d', (byte)'a', (byte)'t', 0, 1];
            File.WriteAllBytes(file, [.. bytes, .. media[..^1]]);
            Assert.Null(Mp4.ReadDuration(file));
            File.WriteAllBytes(file, [.. media, .. bytes, 1]);
            Assert.Null(Mp4.ReadDuration(file));
            File.WriteAllBytes(file, [.. bytes, .. media]);
            Assert.Equal(TimeSpan.FromSeconds(16.25), Mp4.ReadDuration(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void SupportsExtended64BitAndEofBoxesAndRejectsCorruptVariants()
    {
        var file = Path.GetTempFileName();
        try
        {
            // Valid 64-bit extended moov box + length=0 (EOF) mdat box
            var mvhd = new byte[28];
            BinaryPrimitives.WriteUInt32BigEndian(mvhd, 28);
            "mvhd"u8.CopyTo(mvhd.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(20), 1000);
            BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(24), 4500);

            var moov = new byte[16 + mvhd.Length];
            BinaryPrimitives.WriteUInt32BigEndian(moov, 1); // 64-bit extended size marker
            "moov"u8.CopyTo(moov.AsSpan(4));
            BinaryPrimitives.WriteUInt64BigEndian(moov.AsSpan(8), (ulong)moov.Length);
            mvhd.CopyTo(moov.AsSpan(16));

            byte[] eofMdat = [0, 0, 0, 0, (byte)'m', (byte)'d', (byte)'a', (byte)'t', 0xAA, 0xBB];
            File.WriteAllBytes(file, [.. moov, .. eofMdat]);
            Assert.Equal(TimeSpan.FromSeconds(4.5), Mp4.ReadDuration(file));

            // Invalid: size == 1 with 64-bit largesize == 0 must be rejected
            var badExtended = (byte[])moov.Clone();
            BinaryPrimitives.WriteUInt64BigEndian(badExtended.AsSpan(8), 0);
            File.WriteAllBytes(file, [.. badExtended, .. eofMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            // Empty mdat (no payload bytes) must be rejected
            byte[] emptyMdat = [0, 0, 0, 8, (byte)'m', (byte)'d', (byte)'a', (byte)'t'];
            File.WriteAllBytes(file, [.. moov, .. emptyMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            // Unknown duration (uint.MaxValue) and scale == 0 and sub-tick rounding to zero must be rejected
            var badMvhd = (byte[])mvhd.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(badMvhd.AsSpan(24), uint.MaxValue);
            badMvhd.CopyTo(moov.AsSpan(16));
            File.WriteAllBytes(file, [.. moov, .. eofMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            BinaryPrimitives.WriteUInt32BigEndian(badMvhd.AsSpan(20), 0);
            BinaryPrimitives.WriteUInt32BigEndian(badMvhd.AsSpan(24), 100);
            badMvhd.CopyTo(moov.AsSpan(16));
            File.WriteAllBytes(file, [.. moov, .. eofMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            BinaryPrimitives.WriteUInt32BigEndian(badMvhd.AsSpan(20), uint.MaxValue);
            BinaryPrimitives.WriteUInt32BigEndian(badMvhd.AsSpan(24), 1);
            badMvhd.CopyTo(moov.AsSpan(16));
            File.WriteAllBytes(file, [.. moov, .. eofMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            // Invalid mvhd version
            badMvhd[8] = 9;
            badMvhd.CopyTo(moov.AsSpan(16));
            File.WriteAllBytes(file, [.. moov, .. eofMdat]);
            Assert.Null(Mp4.ReadDuration(file));

            // Empty file
            File.WriteAllBytes(file, []);
            Assert.Null(Mp4.ReadDuration(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void RejectsExcessiveBoxCountAndOutOfRangeVersion1Duration()
    {
        var file = Path.GetTempFileName();
        try
        {
            // More than 4096 empty 8-byte 'free' boxes must bail out safely.
            const int count = 4100;
            var flood = new byte[count * 8];
            for (var i = 0; i < count; i++)
            {
                var offset = i * 8;
                BinaryPrimitives.WriteUInt32BigEndian(flood.AsSpan(offset), 8);
                "free"u8.CopyTo(flood.AsSpan(offset + 4));
            }
            File.WriteAllBytes(file, flood);
            Assert.Null(Mp4.ReadDuration(file));

            // Version-1 mvhd with ticks near TimeSpan.MaxValue must return null instead of throwing.
            var moov = new byte[48];
            BinaryPrimitives.WriteUInt32BigEndian(moov, (uint)moov.Length);
            "moov"u8.CopyTo(moov.AsSpan(4));
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(8), (uint)moov.Length - 8);
            "mvhd"u8.CopyTo(moov.AsSpan(12));
            moov[16] = 1; // version 1
            BinaryPrimitives.WriteUInt32BigEndian(moov.AsSpan(36), 1); // scale = 1
            BinaryPrimitives.WriteUInt64BigEndian(moov.AsSpan(40), (ulong)TimeSpan.MaxValue.TotalSeconds);
            byte[] media = [0, 0, 0, 10, (byte)'m', (byte)'d', (byte)'a', (byte)'t', 0, 1];
            File.WriteAllBytes(file, [.. moov, .. media]);
            Assert.Null(Mp4.ReadDuration(file));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void ReadsVideoInfoDimensionsKeyframesAndEditListFlag()
    {
        var file = Path.GetTempFileName();
        try
        {
            byte[] Box(string type, byte[] payload)
            {
                var buffer = new byte[8 + payload.Length];
                BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)buffer.Length);
                System.Text.Encoding.ASCII.GetBytes(type).CopyTo(buffer.AsSpan(4));
                payload.CopyTo(buffer.AsSpan(8));
                return buffer;
            }

            var mvhd = new byte[20];
            BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 1000);
            BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), 5000);

            var tkhd = new byte[84];
            BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(76), 3440u << 16);
            BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(80), 1440u << 16);

            var hdlr = new byte[12];
            "vide"u8.CopyTo(hdlr.AsSpan(8));

            var mdhd = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(12), 60); // timescale = 60 ticks/s

            // stts: 300 frames, delta = 1 tick (60 fps)
            var stts = new byte[16];
            BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(8), 300);
            BinaryPrimitives.WriteUInt32BigEndian(stts.AsSpan(12), 1);

            // stss: keyframes at sample 1 (0s), 61 (1s), 121 (2s)
            var stss = new byte[20];
            BinaryPrimitives.WriteUInt32BigEndian(stss.AsSpan(4), 3);
            BinaryPrimitives.WriteUInt32BigEndian(stss.AsSpan(8), 1);
            BinaryPrimitives.WriteUInt32BigEndian(stss.AsSpan(12), 61);
            BinaryPrimitives.WriteUInt32BigEndian(stss.AsSpan(16), 121);

            var stbl = Box("stbl", [.. Box("stts", stts), .. Box("stss", stss)]);
            var minf = Box("minf", stbl);
            var mdia = Box("mdia", [.. Box("mdhd", mdhd), .. Box("hdlr", hdlr), .. minf]);
            var trak = Box("trak", [.. Box("tkhd", tkhd), .. mdia]);
            var moov = Box("moov", [.. Box("mvhd", mvhd), .. trak]);
            var mdat = Box("mdat", [1, 2, 3, 4]);

            File.WriteAllBytes(file, [.. moov, .. mdat]);
            var info = Mp4.ReadVideoInfo(file);
            Assert.NotNull(info);
            Assert.Equal(TimeSpan.FromSeconds(5), info.Duration);
            Assert.Equal(3440, info.Width);
            Assert.Equal(1440, info.Height);
            Assert.False(info.HasEditList);
            Assert.NotNull(info.KeyframeSeconds);
            Assert.Equal([0.0, 1.0, 2.0], info.KeyframeSeconds);
            Assert.True(info.IsKeyframeAligned(0.0));
            Assert.True(info.IsKeyframeAligned(1.004));
            Assert.False(info.IsKeyframeAligned(1.5));

            // Identity edit list (media_time=0, rate=1.0, as written by FFmpeg) keeps stream-copy alignment enabled.
            var identityElst = new byte[20];
            BinaryPrimitives.WriteUInt32BigEndian(identityElst.AsSpan(4), 1);
            BinaryPrimitives.WriteUInt32BigEndian(identityElst.AsSpan(8), 5000);
            BinaryPrimitives.WriteUInt32BigEndian(identityElst.AsSpan(12), 0);
            BinaryPrimitives.WriteUInt32BigEndian(identityElst.AsSpan(16), 0x00010000u);
            var trakIdentityEdts = Box("trak", [.. Box("tkhd", tkhd), .. Box("edts", Box("elst", identityElst)), .. mdia]);
            File.WriteAllBytes(file, [.. Box("moov", [.. Box("mvhd", mvhd), .. trakIdentityEdts]), .. mdat]);
            var identityInfo = Mp4.ReadVideoInfo(file);
            Assert.NotNull(identityInfo);
            Assert.False(identityInfo.HasEditList);
            Assert.True(identityInfo.IsKeyframeAligned(1.0));

            // Non-zero edit-list offset disables stream-copy alignment.
            var offsetElst = (byte[])identityElst.Clone();
            BinaryPrimitives.WriteUInt32BigEndian(offsetElst.AsSpan(12), 1000);
            var trakWithEdts = Box("trak", [.. Box("tkhd", tkhd), .. Box("edts", Box("elst", offsetElst)), .. mdia]);
            File.WriteAllBytes(file, [.. Box("moov", [.. Box("mvhd", mvhd), .. trakWithEdts]), .. mdat]);
            var editedInfo = Mp4.ReadVideoInfo(file);
            Assert.NotNull(editedInfo);
            Assert.True(editedInfo.HasEditList);
            Assert.False(editedInfo.IsKeyframeAligned(1.0));
        }
        finally { File.Delete(file); }
    }
}
