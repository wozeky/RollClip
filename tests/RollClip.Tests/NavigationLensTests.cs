using RollClip.Core;

namespace RollClip.Tests;

public sealed class NavigationLensTests
{
    private static readonly GlassProfileMetrics Default = GlassProfileMetrics.Resolve(GlassStyleProfile.Default, false);

    [Fact]
    public void Lens_ReturnsToUnscaledLabelsAfterRelease()
    {
        var rest = NavigationLens.Resolve(1, 0, Default);
        Assert.Equal(1, rest.ScaleX);
        Assert.Equal(1, rest.ScaleY);
        Assert.Equal(1, rest.Zoom);
        Assert.Equal(0, rest.Refraction);
    }

    [Fact]
    public void Lens_AcceleratesSymmetricallyWithoutStretchingGlyphsPastBounds()
    {
        var press = NavigationLens.Resolve(1.07, 0, Default);
        var drag = NavigationLens.Resolve(1.07, 620, Default);
        Assert.Equal(drag, NavigationLens.Resolve(1.07, -620, Default));
        Assert.True(press.Zoom > 1 && drag.Zoom > press.Zoom);
        Assert.True(drag.Refraction > press.Refraction);
        Assert.True(drag.ScaleX > press.ScaleX && drag.ScaleY < press.ScaleY);
        var fast = NavigationLens.Resolve(1.12, double.MaxValue, Default);
        Assert.InRange(fast.Zoom, 1, 1.16);
        Assert.InRange(fast.ScaleX, 1, 1.16);
        Assert.InRange(fast.ScaleY, 0.9, 1.1);
    }

    [Theory]
    [InlineData(GlassStyleProfile.Lite, false)]
    [InlineData(GlassStyleProfile.Crystal, true)]
    public void Lens_SuppressesOpticsInReducedModes(GlassStyleProfile profile, bool reduced)
    {
        var lens = NavigationLens.Resolve(1.07, 480, GlassProfileMetrics.Resolve(profile, reduced));
        Assert.Equal(1, lens.Zoom);
        Assert.Equal(0, lens.Refraction);
        Assert.Equal(0, lens.Dispersion);
    }
}
