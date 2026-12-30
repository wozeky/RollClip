using RollClip.Core;

namespace RollClip.Tests;

public sealed class ReplayDurationsTests
{
    [Fact]
    public void DefaultsToSixtySeconds()
    {
        Assert.Equal(60, ReplayDurations.Default);
        Assert.Equal([15, 30, 60, 120, 180, 300, 600], ReplayDurations.Options);
    }
}
