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
}
