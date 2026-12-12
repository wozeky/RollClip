using RollClip.Core;

namespace RollClip.Tests;

public sealed class RecordingFormatTests
{
    [Theory]
    [InlineData(RecordingQuality.High, false, 1920, 1080, 60)]
    [InlineData(RecordingQuality.Balanced, false, 1920, 1080, 30)]
    [InlineData(RecordingQuality.Light, false, 1280, 720, 30)]
    [InlineData(RecordingQuality.High, true, 1280, 720, 30)]
    [InlineData(RecordingQuality.Balanced, true, 1280, 720, 30)]
    [InlineData(RecordingQuality.Light, true, 1280, 720, 30)]
    public void FormatRespectsProfileAndSoftwareLimit(RecordingQuality quality, bool software, int width, int height, int fps)
    {
        var format = RecordingFormat.Select(quality, software);
        Assert.Equal((width, height, fps), (format.Width, format.Height, format.Fps));
    }

    [Fact]
    public void LightProfileReducesBitrateEvenWithSoftwareEncoder()
    {
        var light = RecordingFormat.Select(RecordingQuality.Light, true);
        var highSw = RecordingFormat.Select(RecordingQuality.High, true);
        var highHw = RecordingFormat.Select(RecordingQuality.High, false);
        var balancedHw = RecordingFormat.Select(RecordingQuality.Balanced, false);

        Assert.Equal((4, 6), (light.Mbps, light.MaxMbps));
        Assert.Equal((6, 8), (highSw.Mbps, highSw.MaxMbps));
        Assert.Equal((8, 10), (balancedHw.Mbps, balancedHw.MaxMbps));
        Assert.Equal((12, 14), (highHw.Mbps, highHw.MaxMbps));
        Assert.True(light.Mbps < highSw.Mbps);
    }
}
