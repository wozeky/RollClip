using RollClip.Core;

namespace RollClip.Tests;

public class DockWaveTests
{
    [Fact]
    public void PressureTravelsFromPressedButtonThenSettles()
    {
        var first = DockWave.At(0, .14);
        Assert.True(first.Left > 0.75);
        Assert.Equal(0, first.Right);
        var later = DockWave.At(0, .46);
        Assert.True(later.Right > later.Left);
        Assert.Equal(new DockWave(later.Right, later.Middle, later.Left), DockWave.At(2, .46));
        Assert.Equal(default, DockWave.At(1, 0));
        Assert.Equal(default, DockWave.At(1, 1));
    }

    [Fact]
    public void CenterPushIsSymmetricAndReboundsWithoutClipping()
    {
        var rebound = false;
        for (int i = 0; i <= 100; i++)
        {
            var wave = DockWave.At(1, i / 100d);
            Assert.Equal(wave.Left, wave.Right);
            Assert.InRange(wave.Middle, -.5, 1);
            rebound |= wave.Middle < -.1;
        }
        Assert.True(rebound);
    }
}
