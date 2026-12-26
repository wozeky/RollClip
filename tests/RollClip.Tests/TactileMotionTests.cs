using RollClip.Core;

namespace RollClip.Tests;

public sealed class TactileMotionTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void SwitchSettlesAtRest(double progress, bool enabled)
    {
        Assert.Equal((0d, 1d, 1d), TactileMotion.SwitchPose(progress, enabled, 18));
    }

    [Fact]
    public void ToggleReversalPreservesPositionAndFitsTrack()
    {
        for (var i = -20; i <= 120; i++)
        {
            var progress = i / 100d;
            var on = TactileMotion.SwitchPose(progress, true, 18);
            var off = TactileMotion.SwitchPose(progress, false, 18);
            Assert.Equal(on.Offset + 18, off.Offset, 8);
            Assert.Equal(on.ScaleX, off.ScaleX);
            Assert.InRange(off.Offset - 7 * off.ScaleX, -10, 28);
            Assert.InRange(off.Offset + 7 * off.ScaleX, -10, 28);
            Assert.InRange(on.ScaleY, 0.8, 1.1);
        }

        var middle = TactileMotion.SwitchPose(0.5, true, 18);
        Assert.True(middle.ScaleX > 1.3 && middle.ScaleY < 1);
    }
}
