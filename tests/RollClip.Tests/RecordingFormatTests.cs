using RollClip.Core;

namespace RollClip.Tests;

public sealed class RecordingFormatTests
{
    [Theory]
    [InlineData(RecordingQuality.High, 1920, 1080, 60, 12, 14, true)]
    [InlineData(RecordingQuality.Balanced, 1920, 1080, 30, 8, 10, true)]
    [InlineData(RecordingQuality.Light, 1280, 720, 30, 4, 6, true)]
    public void PresetsKeepExistingDefaultsAndSoftwarePolicy(
        RecordingQuality quality, int width, int height, int fps, int mbps, int maxMbps, bool softwareAllowed)
    {
        var format = RecordingFormat.Select(quality);
        Assert.Equal((width, height, fps, mbps, maxMbps),
            (format.Width, format.Height, format.Fps, format.Mbps, format.MaxMbps));
        Assert.Equal(softwareAllowed, format.SupportsSoftwareFallback);
    }

    [Theory]
    [InlineData(RecordingResolution.P720, 30, 1280, 720, true)]
    [InlineData(RecordingResolution.P1080, 60, 1920, 1080, true)]
    [InlineData(RecordingResolution.P1080, 120, 1920, 1080, false)]
    [InlineData(RecordingResolution.P1440, 60, 2560, 1440, false)]
    [InlineData(RecordingResolution.P1440, 120, 2560, 1440, false)]
    [InlineData(RecordingResolution.P2160, 60, 3840, 2160, false)]
    [InlineData(RecordingResolution.P2160, 144, 3840, 2160, false)]
    [InlineData(RecordingResolution.Native, 144, 0, 0, false)]
    public void CustomProfileSupportsAllResolutionsAndFrameRates(
        RecordingResolution resolution, int fps, int expectedWidth, int expectedHeight, bool softwareAllowed)
    {
        var custom = new CustomRecordingSettings(resolution, fps);
        var format = RecordingFormat.Resolve(RecordingQuality.Custom, custom);
        Assert.Equal((expectedWidth, expectedHeight, fps), (format.Width, format.Height, format.Fps));
        Assert.Equal(softwareAllowed, format.SupportsSoftwareFallback);
        Assert.True(format.Mbps >= 4);
        Assert.True(format.MaxMbps >= format.Mbps + 2);
    }

    [Theory]
    // Never upscales above source resolution
    [InlineData(RecordingQuality.Custom, RecordingResolution.P2160, 1920, 1080, 1920, 1080)]
    [InlineData(RecordingQuality.Custom, RecordingResolution.P1440, 1280, 720, 1280, 720)]
    [InlineData(RecordingQuality.High, RecordingResolution.P1080, 1280, 720, 1280, 720)]
    // Ultrawide & alternate aspect-ratio preservation
    [InlineData(RecordingQuality.Custom, RecordingResolution.P1080, 3440, 1440, 2580, 1080)]
    [InlineData(RecordingQuality.Custom, RecordingResolution.P1440, 3440, 1440, 3440, 1440)]
    [InlineData(RecordingQuality.Custom, RecordingResolution.P2160, 5120, 1440, 5120, 1440)]
    [InlineData(RecordingQuality.Custom, RecordingResolution.P1080, 1920, 1200, 1728, 1080)]
    [InlineData(RecordingQuality.Custom, RecordingResolution.Native, 3440, 1440, 3440, 1440)]
    // Odd dimensions aligned down to even
    [InlineData(RecordingQuality.Custom, RecordingResolution.Native, 1919, 1079, 1918, 1078)]
    public void DimensionResolutionNeverUpscalesAndPreservesAspectRatio(
        RecordingQuality quality, RecordingResolution resolution, int srcW, int srcH, int expectedW, int expectedH)
    {
        var custom = new CustomRecordingSettings(resolution, 60);
        var format = RecordingFormat.Resolve(quality, custom, (srcW, srcH));
        Assert.Equal((expectedW, expectedH), (format.Width, format.Height));
        Assert.Equal(0, format.Width % 2);
        Assert.Equal(0, format.Height % 2);
    }

    [Fact]
    public void ManualBitrateAndNormalizationClampSafely()
    {
        var normalizedLow = new CustomRecordingSettings((RecordingResolution)99, 75, 1).Normalize();
        Assert.Equal(RecordingResolution.P1080, normalizedLow.Resolution);
        Assert.Equal(60, normalizedLow.Fps);
        Assert.Equal(CustomRecordingSettings.MinManualMbps, normalizedLow.BitrateMbps);

        var normalizedAuto = new CustomRecordingSettings(RecordingResolution.P2160, 120, 0).Normalize();
        Assert.Null(normalizedAuto.BitrateMbps);

        var normalizedHigh = new CustomRecordingSettings(RecordingResolution.P2160, 144, 999).Normalize();
        Assert.Equal(CustomRecordingSettings.MaxManualMbps, normalizedHigh.BitrateMbps);

        var manualFormat = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1440, 120, 45), (2560, 1440));
        Assert.Equal(45, manualFormat.Mbps);
        Assert.Equal(54, manualFormat.MaxMbps);
    }

    [Fact]
    public void AutoBitrateScalesWithPixelsAndFrameRate()
    {
        var hd60 = RecordingFormat.AutoBitrateMbps(1920, 1080, 60);
        var qhd60 = RecordingFormat.AutoBitrateMbps(2560, 1440, 60);
        var uwqhd60 = RecordingFormat.AutoBitrateMbps(3440, 1440, 60);
        var uhd60 = RecordingFormat.AutoBitrateMbps(3840, 2160, 60);
        var uhd144 = RecordingFormat.AutoBitrateMbps(3840, 2160, 144);

        Assert.Equal(12, hd60);
        Assert.True(qhd60 > hd60);
        Assert.True(uwqhd60 > qhd60);
        Assert.True(uhd60 > uwqhd60);
        Assert.True(uhd144 > uhd60);
        Assert.InRange(uhd144, 50, CustomRecordingSettings.MaxManualMbps);
    }

    [Fact]
    public void DescribeUnsupportedProvidesExplicitAlternativesInBothLanguages()
    {
        var wideFormat = RecordingFormat.Resolve(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.Native, 144, 80), (5120, 1440));
        var en = RecordingFormat.DescribeUnsupported(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.Native, 144, 80), wideFormat, CaptureMethod.Dxgi, english: true);
        var tr = RecordingFormat.DescribeUnsupported(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.Native, 144, 80), wideFormat, CaptureMethod.Dxgi, english: false);

        Assert.Contains("5120x1440@144", en);
        Assert.Contains("4096", en);
        Assert.Contains("WGC", en);
        Assert.Contains("5120x1440@144", tr);
        Assert.Contains("4096", tr);
        Assert.Contains("WGC", tr);
    }

    [Fact]
    public void FormatSummaryReflectsPresetsAndCustomSettings()
    {
        Assert.Equal("High · 1080p60", RecordingFormat.FormatSummary(RecordingQuality.High, null, english: true));
        Assert.Equal("Yüksek · 1080p60", RecordingFormat.FormatSummary(RecordingQuality.High, null, english: false));
        Assert.Equal("Balanced · 1080p30", RecordingFormat.FormatSummary(RecordingQuality.Balanced, null, english: true));
        Assert.Equal("Light · 720p30", RecordingFormat.FormatSummary(RecordingQuality.Light, null, english: true));
        Assert.Equal("1440p120 · 45 Mbps", RecordingFormat.FormatSummary(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.P1440, 120, 45), english: true));
        Assert.Equal("Doğal144 · Oto", RecordingFormat.FormatSummary(RecordingQuality.Custom,
            new CustomRecordingSettings(RecordingResolution.Native, 144), english: false));
    }

    [Fact]
    public void NeedsScalingDetectsMismatchOnlyWhenTargetSpecified()
    {
        var native = RecordingFormat.Resolve(RecordingQuality.Custom, new CustomRecordingSettings(RecordingResolution.Native, 60));
        Assert.False(native.NeedsScaling((3440, 1440)));

        var qhd = RecordingFormat.Resolve(RecordingQuality.Custom, new CustomRecordingSettings(RecordingResolution.P1440, 60), (2560, 1440));
        Assert.False(qhd.NeedsScaling((2560, 1440)));
        Assert.True(qhd.NeedsScaling((3840, 2160)));
        Assert.True(qhd.NeedsScaling(null));
    }
}
