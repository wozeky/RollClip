using System.Text.Json;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class ReleaseFeedTests
{
    [Theory]
    [InlineData(false, "v0.3.2")]
    [InlineData(true, "v0.4.0-rc.1")]
    public void SelectsNewerReleaseAndRespectsChannel(bool previews, string expected)
    {
        using var releases = JsonDocument.Parse("""
        [
          {"tag_name":"v8.0.0","draft":true,"prerelease":false},
          {"tag_name":"v0.3.2","draft":false,"prerelease":false},
          {"tag_name":"v0.4.0-rc.1","draft":false,"prerelease":true},
          {"tag_name":"v0.3.1","draft":false,"prerelease":false}
        ]
        """);
        Assert.Equal(expected, ReleaseFeed.LatestNewerTag(releases.RootElement, new Version(0, 3, 1), previews));
        Assert.Null(ReleaseFeed.LatestNewerTag(releases.RootElement, new Version(0, 4, 0), previews));
    }

    [Fact]
    public void OrdersPrereleasesUsingSemVerAndPrefersStableOverSameVersionPrerelease()
    {
        using var releases = JsonDocument.Parse("""
        [
          {"tag_name":"v0.6.0-rc.1","draft":false,"prerelease":true},
          {"tag_name":"v0.6.0-rc.10","draft":false,"prerelease":true},
          {"tag_name":"v0.6.0-rc.2","draft":false,"prerelease":true}
        ]
        """);
        Assert.Equal("v0.6.0-rc.10", ReleaseFeed.LatestNewerTag(releases.RootElement, new Version(0, 5, 0), includePreviews: true));
        Assert.Null(ReleaseFeed.LatestNewerTag(releases.RootElement, new Version(0, 5, 0), includePreviews: false));

        using var mixed = JsonDocument.Parse("""
        [
          {"tag_name":"v0.6.0-rc.1","draft":false,"prerelease":true},
          {"tag_name":"v0.6.0","draft":false,"prerelease":false}
        ]
        """);
        Assert.Equal("v0.6.0", ReleaseFeed.LatestNewerTag(mixed.RootElement, new Version(0, 5), includePreviews: true));
    }

    [Fact]
    public void IgnoresMalformedEntriesAndInvalidTags()
    {
        using var nonArray = JsonDocument.Parse("""{"message":"rate limited"}""");
        Assert.Null(ReleaseFeed.LatestNewerTag(nonArray.RootElement, new Version(0, 5, 0), true));
        Assert.Throws<ArgumentNullException>(() => ReleaseFeed.LatestNewerTag(nonArray.RootElement, null!, true));

        using var messy = JsonDocument.Parse("""
        [
          "not-an-object",
          {"draft":false},
          {"tag_name":null,"draft":false,"prerelease":false},
          {"tag_name":"vvvv0.9.0","draft":false,"prerelease":false},
          {"tag_name":"v0.9.0-","draft":false,"prerelease":true},
          {"tag_name":"v0.9.0-rc..1","draft":false,"prerelease":true},
          {"tag_name":"v0.6.1","draft":false,"prerelease":false}
        ]
        """);
        Assert.Equal("v0.6.1", ReleaseFeed.LatestNewerTag(messy.RootElement, new Version(0, 5, 0), true));
    }
}
