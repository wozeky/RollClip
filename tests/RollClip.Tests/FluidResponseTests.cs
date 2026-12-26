using RollClip.Core;
namespace RollClip.Tests;

public class FluidResponseTests
{
    [Fact]
    public void PullIsLocalBoundedAndSymmetric()
    {
        Assert.Equal(0, FluidResponse.Pull(0));
        Assert.Equal(-FluidResponse.Pull(20), FluidResponse.Pull(-20));
        Assert.InRange(FluidResponse.Pull(900), 11, 12);
    }

    [Fact]
    public void SurfaceOpensFromTabAndCoversPageAtRest()
    {
        var start = FluidResponse.Open(0, .7);
        var end = FluidResponse.Open(1, .7);
        Assert.InRange(.7, start.X, start.X + start.Width);
        Assert.True(start.Height < .1);
        Assert.Equal((0d,1d,1d), end);
        Assert.Equal(end, FluidResponse.Open(1.1, .25));
    }
}
