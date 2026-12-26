using RollClip.Core;

namespace RollClip.Tests;

public class AdaptiveSurfaceTests
{
    [Fact]
    public void FlatAndDetailedRegionsAtSameBrightnessNeedDifferentDiffusion()
    {
        var flat = AdaptiveSurface.Measure([128,128,128,128], false);
        var busy = AdaptiveSurface.Measure([1,255,1,255], false);
        Assert.Equal(flat.Light, busy.Light, 3);
        Assert.True(busy.Blur > flat.Blur);
        Assert.True(busy.Wash > flat.Wash);
        Assert.InRange(busy.Wash, 0, .48);
    }

    [Fact]
    public void InkHoldsAcrossNeutralBandAndReversesOnStrongChange()
    {
        Assert.True(AdaptiveSurface.Measure([250], false).DarkInk);
        Assert.True(AdaptiveSurface.Measure([180], true).DarkInk);
        Assert.False(AdaptiveSurface.Measure([180], false).DarkInk);
        Assert.False(AdaptiveSurface.Measure([25], true).DarkInk);
        Assert.Throws<ArgumentException>(() => AdaptiveSurface.Measure([], false));
    }
}
