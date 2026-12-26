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
        Assert.InRange(fast.Zoom, 1.20, 1.26);
        Assert.InRange(fast.ScaleX, 1, 1.16);
        Assert.InRange(fast.ScaleY, 0.9, 1.1);
    }

    [Fact]
    public void Trail_ExtendsOnlyTheTrailingEdge_AndMirrorsWhenDirectionChanges()
    {
        var baseline = NavigationLens.Resolve(1.07, 630, Default);
        var right = NavigationLens.Resolve(1.07, 630, Default, -0.3);
        var left = NavigationLens.Resolve(1.07, -630, Default, 0.3);
        Assert.InRange(right.Trail, -0.30, -0.15);
        Assert.Equal(-right.Trail, left.Trail, 6);
        Assert.Equal(right.ScaleX, left.ScaleX, 6);
        Assert.Equal(baseline.ScaleX, right.ScaleX + right.Trail, 6);
        Assert.Equal(baseline.ScaleX, left.ScaleX - left.Trail, 6);
        Assert.Equal(0, NavigationLens.Resolve(1, 0, Default).Trail);
    }

    [Fact]
    public void Trail_LagsLeadingEdgeThenReboundsAndSettles()
    {
        var front = new SpringStepResult(0, 0, false);
        var rear = front;
        var min = 0.0;
        var max = 0.0;
        for (var i = 0; i < 150; i++)
        {
            front = SpringPhysics.Step(front.Value, front.Velocity, 100, NavigationLens.LeadingEdge, 1d / 60);
            rear = SpringPhysics.Step(rear.Value, rear.Velocity, 100, GlassMotion.ThumbSlide, 1d / 60);
            var frame = NavigationLens.Resolve(1.07, front.Velocity, Default, (rear.Value - front.Value) / 80);
            min = Math.Min(min, frame.Trail);
            max = Math.Max(max, frame.Trail);
        }
        Assert.True(min < -0.15 && max > 0.05);
        Assert.True(front.Settled && rear.Settled);
    }

    [Theory]
    [InlineData(GlassStyleProfile.Lite, false)]
    [InlineData(GlassStyleProfile.Crystal, true)]
    public void Lens_SuppressesOpticsInReducedModes(GlassStyleProfile profile, bool reduced)
    {
        var lens = NavigationLens.Resolve(1.07, 480, GlassProfileMetrics.Resolve(profile, reduced), 0.3);
        Assert.Equal(0, lens.Trail);
        Assert.Equal(1, lens.Zoom);
        Assert.Equal(0, lens.Refraction);
        Assert.Equal(0, lens.Dispersion);
    }
}
