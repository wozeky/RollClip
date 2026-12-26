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

    [Fact]
    public void GlassNeckStretchesPinchesOffAndReformsForSecondDrop()
    {
        var early = Bridge(0.4);
        var late = Bridge(0.57);
        Assert.True(early.Opacity > 0.8 && late.Opacity > 0.8);
        Assert.True(late.End > early.End && late.Waist < early.Waist);
        Assert.Equal(default(MenuNeck), Bridge(0.68));
        Assert.True(Bridge(0.82).Opacity > 0.8);
        Assert.True(Bridge(0.92).Waist < Bridge(0.82).Waist);
    }

    [Fact]
    public void SettledAndOvershootingMenusLeaveNoGlassBehind()
    {
        foreach (var phase in new[] { -0.1, 0, 0.99, 1, 1.1 })
            Assert.Equal(default(MenuNeck), Bridge(phase));
    }

    [Fact]
    public void ActionsKeepTheirVerticalOrderInBothDirections()
    {
        for (var i = 0; i <= 120; i++)
        {
            var phase = i / 100d;
            var lower = MenuMotion.Sample(phase, false, MenuMotion.FarCenter);
            var upper = MenuMotion.Sample(phase, true, MenuMotion.NearCenter);
            var separation = MenuMotion.FarCenter + lower.OffsetY - (MenuMotion.NearCenter + upper.OffsetY);
            Assert.True(separation >= 0);
            if (upper.Opacity > 0.8)
                Assert.True(separation > 38);
        }
    }

    private static MenuNeck Bridge(double phase) => MenuMotion.Neck(phase,
        MenuMotion.Sample(phase, false, MenuMotion.FarCenter),
        MenuMotion.Sample(phase, true, MenuMotion.NearCenter));
}
