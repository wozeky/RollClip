using System.Buffers.Binary;
using System.Text;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class Mp4FrameTimingTests
{
    [Theory]
    [InlineData(0, 90000, 3000)]
    [InlineData(1, 90000, 1500)]
    [InlineData(0, 24000, 1001)]
    public void UsesVideoTimescaleAndMostCommonFrameInterval(int version, int scale, int delta)
    {
        var audio = Track("soun", 0, 48000, Timing(1, 128, 1024));
        var video = Track("vide", version, scale, Timing(3, 1, 100, 150, (uint)delta, 1, 90));
        var movie = Box("moov", [.. audio, .. video]);
        Assert.Equal((double)delta / scale, Read([.. Box("mdat", [0]), .. movie]));
    }

    [Fact]
    public void SnapshotSelectsVisibleFrameAndIgnoresTrailingAudio()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, Box("moov", Track("vide", 0, 90000, Timing(1, 90, 3000))));
            var timing = Assert.IsType<Mp4FrameTiming>(Mp4FrameTiming.Read(path));
            Assert.Equal(0, timing.FrameStart(0.010));
            Assert.Equal(1d / 30, timing.FrameStart(0.034), 7);
            Assert.Equal(1d / 30, timing.FrameStart(0.0333333), 7);
            Assert.Equal(89d / 30, timing.FrameStart(3.015374), 7);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void HandlesExtendedSizeAndEndOfFileBoxes()
    {
        var video = Track("vide", 0, 600, Timing(1, 10, 10));
        byte[] extended = [.. UInt(1), .. "moov"u8, .. UInt(0), .. UInt((uint)video.Length + 16), .. video];
        Assert.Equal(1d / 60, Read(extended));
        Assert.Equal(1d / 60, Read([.. UInt(0), .. "moov"u8, .. video]));
    }

    [Fact]
    public void RejectsMissingOrInvalidTiming()
    {
        Assert.Null(Read(Box("moov", Track("soun", 0, 48000, Timing(1, 10, 1024)))));
        Assert.Null(Read(Box("moov", Track("vide", 0, 0, Timing(1, 10, 10)))));
        Assert.Null(Read(Box("moov", Track("vide", 2, 600, Timing(1, 10, 10)))));
        Assert.Null(Read(Box("moov", Track("vide", 0, 600, Timing(1, 0, 10)))));
        Assert.Null(Read(Box("moov", Track("vide", 0, 600, Timing(1, 10, 0)))));
        Assert.Null(Read(Box("moov", Track("vide", 0, 600, Timing(uint.MaxValue, 10, 10)))));
        Assert.Null(Mp4FrameTiming.Read(Path.GetRandomFileName()));
    }

    [Fact]
    public void LimitsMetadataWorkAndRejectsImplausibleIntervals()
    {
        var emptyBoxes = Enumerable.Repeat(Box("free", []), 4096).SelectMany(box => box);
        var movie = Box("moov", Track("vide", 0, 600, Timing(1, 10, 10)));
        Assert.Null(Read([.. emptyBoxes, .. movie]));
        Assert.Null(Read(Box("moov", Track("vide", 0, 600, Timing(1, 10, uint.MaxValue)))));
        Assert.Null(Read(Box("moov", Track("vide", 0, 90000, Timing(1, 10, 1)))));
    }

    [Fact]
    public void RejectsBoxesThatOverrunTheirParent()
    {
        var video = Track("vide", 0, 600, Timing(1, 10, 10));
        Assert.Null(Read([.. UInt(16), .. "moov"u8, .. video]));
        Assert.Null(Read([.. UInt(1), .. "moov"u8, .. UInt(uint.MaxValue), .. UInt(uint.MaxValue), .. video]));
        Assert.Null(Read([.. UInt(1), .. "moov"u8]));
        Assert.Null(Read([.. UInt(2), .. "moov"u8]));
        Assert.Null(Read(Box("moov", Track("vide", 0, 600, Timing(1, 10, 10)[..^1]))));
    }

    private static byte[] Track(string type, int version, int scale, byte[] timing)
    {
        var header = new byte[version == 0 ? 24 : 36];
        header[0] = (byte)version;
        UInt((uint)scale).CopyTo(header, version == 0 ? 12 : 20);
        var handler = Box("hdlr", [.. new byte[8], .. Encoding.ASCII.GetBytes(type)]);
        var media = Box("mdia", [.. Box("mdhd", header), .. handler, .. Box("minf", Box("stbl", timing))]);
        return Box("trak", media);
    }

    private static byte[] Timing(params uint[] entries) =>
        Box("stts", [.. UInt(0), .. entries.SelectMany(UInt)]);

    private static byte[] Box(string type, byte[] data) =>
        [.. UInt((uint)data.Length + 8), .. Encoding.ASCII.GetBytes(type), .. data];

    private static byte[] UInt(uint value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        return bytes;
    }

    private static double? Read(byte[] bytes)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, bytes);
            return Mp4FrameTiming.Read(path)?.FrameSeconds;
        }
        finally { File.Delete(path); }
    }
}
