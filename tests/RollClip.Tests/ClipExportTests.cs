using System.Buffers.Binary;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class ClipExportTests
{
    [Theory]
    [InlineData(480, "468:832")]
    [InlineData(720, "720:1280")]
    [InlineData(1080, "1080:1920")]
    [InlineData(2160, "1080:1920")]
    public void PortraitOutputUsesExactEvenFrames(int height, string size)
    {
        var mix = new ExportMix(VideoLayout.PortraitCrop, 75, 25);
        mix.Validate();
        Assert.Contains("crop=" + size, mix.VideoFilter(height));
        Assert.Contains("pad=" + size, (mix with { Layout = VideoLayout.PortraitFit }).VideoFilter(height));
        Assert.DoesNotContain("crop=", ExportMix.Original.VideoFilter(height));
        Assert.Equal("volume=0.75", mix.AudioFilter(false));
        Assert.Contains("volume=0.25", mix.AudioFilter(true));
        Assert.Throws<ArgumentOutOfRangeException>(() => (mix with { MainPercent = -1 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (mix with { MicPercent = 151 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (mix with { Layout = (VideoLayout)99 }).Validate());
    }

    [Fact]
    public void VideoBudgetReservesSpaceForAudioAndMp4()
    {
        const int seconds = 60;
        var rate = ClipExport.VideoBudget(seconds, ClipExport.DiscordBytes);
        var mutedRate = ClipExport.VideoBudget(seconds, ClipExport.DiscordBytes, mute: true);

        Assert.InRange(rate, 2_000_000, 2_400_000);
        Assert.True((rate + 96_000L) * seconds / 8 < ClipExport.DiscordBytes);
        Assert.Equal(rate + 96_000, mutedRate);
    }

    [Fact]
    public void VeryShortClipsDoNotRequestAnExcessiveBitrate()
    {
        Assert.Equal(8_000_000, ClipExport.VideoBudget(1, ClipExport.DiscordBytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipExport.VideoBudget(double.NaN, ClipExport.DiscordBytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipExport.VideoBudget(0.1, ClipExport.DiscordBytes));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipExport.VideoBudget(10, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => ClipExport.VideoBudget(10, -5));
    }

    [Fact]
    public async Task CreateAsyncValidatesInputsAndCancellationBeforeLaunchingEncoder()
    {
        using var root = new TempDir();
        var src = Path.Combine(root.Path, "source.mp4");
        var dst = Path.Combine(root.Path, "out.mp4");

        await Assert.ThrowsAsync<ArgumentException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, -1, 5, true, false, false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, 2, 2.1, true, false, false, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, 0, 5, true, false, false, CancellationToken.None, encoder: "-bad"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, 0, 5, true, false, false, CancellationToken.None, maxBytes: 0));

        // Too long for minimum bitrate under 1 MB fails immediately without spawning FFmpeg.
        var tooLong = await Assert.ThrowsAsync<IOException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, 0, 120, true, false, false, CancellationToken.None, maxBytes: 500_000));
        Assert.Contains("0.5 MB", tooLong.Message);

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClipExport.CreateAsync("ffmpeg", src, dst, 0, 5, true, false, false, cancelled.Token));

        // Exercise RunAsync error handling & temp file cleanup on both copyWholeClip and re-encode paths
        File.WriteAllBytes(src, BuildMp4(5.0));
        await Assert.ThrowsAsync<IOException>(() =>
            ClipExport.CreateAsync("dotnet", src, dst, 0, 5.0, discord: false, mixMicrophone: false, mute: false,
                CancellationToken.None, copyWholeClip: true));
        await Assert.ThrowsAsync<IOException>(() =>
            ClipExport.CreateAsync("dotnet", src, dst, 0, 2.0, discord: false, mixMicrophone: true, mute: false,
                CancellationToken.None, copyWholeClip: false));
        Assert.Empty(Directory.GetFiles(root.Path, "*.partial"));
    }

    [Fact]
    public void VerifyDurationEnforcesProportionalTolerance()
    {
        using var root = new TempDir();
        var file = Path.Combine(root.Path, "clip.mp4");
        File.WriteAllBytes(file, BuildMp4(5.0));

        ClipExport.VerifyDuration(file, 5.0);
        ClipExport.VerifyDuration(file, 4.7);
        Assert.Throws<IOException>(() => ClipExport.VerifyDuration(file, 6.0));

        File.WriteAllBytes(file, BuildMp4(0.05));
        Assert.Throws<IOException>(() => ClipExport.VerifyDuration(file, 0.30));

        File.WriteAllBytes(file, []);
        Assert.Throws<IOException>(() => ClipExport.VerifyDuration(file, 1.0));
    }

    [Fact]
    public void ExistingLinksWithoutAnExpiryRemainUsable()
    {
        var now = DateTimeOffset.UtcNow;
        var clip = new Clip(Guid.NewGuid(), "clip.mp4", "Clip", now, 200, null);
        Assert.False(clip.LinkExpired(now));
        Assert.True((clip with { LinkExpiresAt = now }).LinkExpired(now));
    }

    [Fact]
    public void CanReplaceLocalAllowsUnsharedLocalFailedOrCancelledClipsOnly()
    {
        var now = DateTimeOffset.UtcNow;
        var clip = new Clip(Guid.NewGuid(), "clip.mp4", "Clip", now, 200, TimeSpan.FromSeconds(5));
        Assert.True(clip.CanReplaceLocal);
        Assert.True((clip with { State = UploadState.Failed }).CanReplaceLocal);
        Assert.True((clip with { State = UploadState.Cancelled }).CanReplaceLocal);
        Assert.False((clip with { State = UploadState.Queued }).CanReplaceLocal);
        Assert.False((clip with { State = UploadState.Uploading }).CanReplaceLocal);
        Assert.False((clip with { State = UploadState.Uploaded }).CanReplaceLocal);
        Assert.False((clip with { ShareUrl = "https://gofile.io/d/abc" }).CanReplaceLocal);
        Assert.False((clip with { BackupCopiedAt = now }).CanReplaceLocal);
        Assert.False((clip with { PendingArchiveFolder = "/backup" }).CanReplaceLocal);
        Assert.False((clip with { LocalRemovedAt = now }).CanReplaceLocal);
    }

    [Fact]
    public void UploadTimingResponseWaitClampsNegativeDeltaToZero()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), new UploadTiming(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)).ResponseWait);
        Assert.Equal(TimeSpan.Zero, new UploadTiming(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(3)).ResponseWait);
    }

    [Fact]
    public void OriginalExportPreservesHighBitrateAndUltrawideAspectRatio()
    {
        using var root = new TempDir();
        var src = Path.Combine(root.Path, "high4k.mp4");
        // Write a 1-second duration header with ~42 MB/s equivalent payload size? Keep small file + short duration via 42_000_000 bps ratio:
        // 5.25 MB over 1.0s => 42 Mbps
        var mp4 = BuildMp4(1.0);
        var padded = new byte[5_250_000];
        mp4.AsSpan(0, 36).CopyTo(padded);
        BinaryPrimitives.WriteUInt32BigEndian(padded.AsSpan(36), (uint)(padded.Length - 36));
        "mdat"u8.CopyTo(padded.AsSpan(40));
        File.WriteAllBytes(src, padded);

        var rate = ClipExport.EstimateOriginalVideoRate(src, null);
        Assert.InRange(rate, 40_000_000, 50_000_000);

        // Large size preset (> 19 MB) is not capped at 8 Mbps
        Assert.True(ClipExport.VideoBudget(10, 500_000_000) > 8_000_000);

        // Original layout with height=0 keeps native 4K and 32:9 ultrawide without 16:9 width cap
        Assert.Equal("scale=trunc(iw/2)*2:trunc(ih/2)*2,format=yuv420p", ExportMix.Original.VideoFilter(0));
        Assert.Contains("scale=-2:'min(trunc(ih/2)*2,1080)'", ExportMix.Original.VideoFilter(1080));
        Assert.DoesNotContain("1920", ExportMix.Original.VideoFilter(1080));
    }

    [Fact]
    public void ResolveEncoderChainKeepsHardwareFallbackWithoutPreemptive4096LockAndBuildsVendorArgs()
    {
        var wide = new Mp4VideoInfo(TimeSpan.FromSeconds(5), 5120, 1440, false, 1.0 / 60, [0.0]);
        var chain = ClipExport.ResolveEncoderChain("h264_nvenc", ClipExport.HardwareFallbackEncoders, wide);
        Assert.Equal(ClipExport.HardwareFallbackEncoders, chain);

        var qhd = new Mp4VideoInfo(TimeSpan.FromSeconds(5), 2560, 1440, false, 1.0 / 60, [0.0]);
        Assert.Equal(ClipExport.HardwareFallbackEncoders,
            ClipExport.ResolveEncoderChain("h264_nvenc", ClipExport.HardwareFallbackEncoders, qhd));

        Assert.Contains("vbr", ClipExport.BuildVideoEncoderArgs("h264_nvenc", 45_000_000, sizeConstrained: false));
        Assert.Contains("cbr", ClipExport.BuildVideoEncoderArgs("h264_nvenc", 8_000_000, sizeConstrained: true));
        Assert.Contains("vbr_peak", ClipExport.BuildVideoEncoderArgs("h264_amf", 45_000_000, sizeConstrained: false));
        Assert.Contains("h264_qsv", ClipExport.BuildVideoEncoderArgs("h264_qsv", 45_000_000, sizeConstrained: false));
        Assert.Contains("-hw_encoding", ClipExport.BuildVideoEncoderArgs("h264_mf", 12_000_000, sizeConstrained: false));
    }

    private static byte[] BuildMp4(double seconds)
    {
        var bytes = new byte[45];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 36);
        "moov"u8.CopyTo(bytes.AsSpan(4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 28);
        "mvhd"u8.CopyTo(bytes.AsSpan(12));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28), 1000);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(32), (uint)Math.Round(seconds * 1000));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(36), 9);
        "mdat"u8.CopyTo(bytes.AsSpan(40));
        return bytes;
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rollclip-export-").FullName;
        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
