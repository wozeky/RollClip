using System.Text.Json;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class KillSignalsTests
{
    [Fact]
    public void LeagueMatchesTheFullRiotIdAndSkipsAmbiguousLegacyNames()
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            activePlayer = new { riotId = "player#TR1" }, gameData = new { gameTime = 45.5 },
            allPlayers = new[] { new { riotId = "player#EUW", scores = new { kills = 8 } },
                                new { riotId = "player#TR1", scores = new { kills = 2 } } }
        });
        Assert.Equal(new KillScore("player#TR1", 2, 45.5), KillSignals.League(data));
        var row = new { summonerName = "old", scores = new { kills = 3 } };
        Assert.Null(KillSignals.League(JsonSerializer.SerializeToElement(new
            { activePlayer = row, gameData = new { gameTime = 1 }, allPlayers = new[] { row, row } })));
        Assert.Equal(3, KillSignals.League(JsonSerializer.SerializeToElement(new
            { activePlayer = row, gameData = new { gameTime = 1 }, allPlayers = new[] { row } }))?.Total);
        Assert.Null(KillSignals.League(default));
    }

    [Theory]
    [InlineData("123", "playing", "live", true)]
    [InlineData("321", "playing", "live", false)]
    [InlineData("123", "menu", "live", false)]
    [InlineData("123", "playing", "warmup", false)]
    public void CsRejectsSpectatorAndWarmup(string steamid, string activity, string phase, bool valid)
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            provider = new { steamid = "123", appid = 730, timestamp = 200 },
            map = new { name = "de_dust2", phase },
            player = new { steamid, activity, match_stats = new { kills = 4 } }
        });
        Assert.Equal(valid, KillSignals.CounterStrike(data).HasValue);
        Assert.Null(KillSignals.CounterStrike(default));
    }

    [Fact]
    public void CounterNeverReplaysHistoryOrMissedSessions()
    {
        var c = new KillSignals.Counter();
        Assert.Equal(0, c.Observe(new("a", 6, 1), 0));
        Assert.Equal(2, c.Observe(new("a", 8, 2), 1000));
        Assert.Equal(0, c.Observe(new("a", 8, 2), 1500));
        Assert.Equal(0, c.Observe(new("b", 9, 3), 2000));
        Assert.Equal(0, c.Observe(new("b", 10, 1), 2500));
        Assert.Equal(0, c.Observe(new("b", 11, 9), 12000));
        Assert.Equal(0, c.Observe(null, 12500));
        Assert.Equal(0, c.Observe(new("b", 12, 10), 13000));
        Assert.Equal(0, c.Observe(new("b", 0, 11), 14000));
        Assert.Equal(1, c.Observe(new("b", 1, 12), 15000));
    }

    [Fact]
    public void VisibleRowsMustStabilizeAndDoNotRetrigger()
    {
        var feed = new KillSignals.Feed();
        int[] rows = [1,1,0,0,1,0,1,1,1,1,2,2,1,1,0,0];
        Assert.Equal(new[] {0,0,0,0,0,0,0,1,0,0,0,1,0,0,0,0}, rows.Select(feed.Observe));
    }

    [Fact]
    public void GroupsQuickKillsAndKeepsBusyAndExpiredSavesSeparate()
    {
        var s = new KillStreak();
        s.Add(1, 100);
        s.Add(2, 2000);
        Assert.Null(s.Take(4800, 2, true));
        Assert.Null(s.Take(5000, 2, false));
        var clip = Assert.IsType<KillHighlight>(s.Take(5100, 2, true));
        Assert.Equal(3, clip.Count);
        Assert.Equal(new[] {10d, 11.9}, clip.Markers(15));
        Assert.Empty(clip.Markers(2));
        Assert.Equal(0, s.Count);
        Assert.Null(s.Take(6000, 1, true));
        s.Add(1, 7300);
        Assert.Null(s.Take(11000, 2, true));
        s.Add(1, 12000);
        Assert.Null(s.Take(26000, 1, true));
        s.Add(1, 27000);
        s.Add(1, 35900);
        Assert.Equal(1, s.Take(36000, 1, true)?.Count);
        Assert.Equal(1, s.Count);
    }
}
