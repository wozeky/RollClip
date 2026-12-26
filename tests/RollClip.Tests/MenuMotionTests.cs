using RollClip.Core;

namespace RollClip.Tests;

public sealed class MenuMotionTests
{
    [Fact]
    public void SecondActionWaitsForFirstToLeaveTheAnchor()
    {
        Assert.True(MenuMotion.Sample(0.36, false, 44).Opacity > 0.5);
        Assert.Equal(0, MenuMotion.Sample(0.36, true, 89).Opacity);
        Assert.True(MenuMotion.Sample(0.65, true, 89).OffsetY < MenuMotion.Sample(0.65, false, 44).OffsetY);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OvershootIsBoundedAndRestingGeometryIsExact(bool trailing)
    {
        Assert.Equal(0, MenuMotion.Sample(-0.2, trailing, 89).Opacity);
        Assert.Equal(-89, MenuMotion.Sample(0, trailing, 89).OffsetY);
        var overshoot = MenuMotion.Sample(1.5, trailing, 89);
        Assert.InRange(overshoot.ScaleX, 1, 1.13);
        Assert.Equal(1, overshoot.Opacity);
        Assert.Equal(new MenuMotion(1, 1, 0, 1), MenuMotion.Sample(1, trailing, 89));
    }
}
