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
    public void ReplaysLicensedCs2SamplesWithHeadshotAndNoSpectatorCredit()
    {
        using var stream = typeof(KillSignalsTests).Assembly.GetManifestResourceStream("cs2-round.json")!;
        using var json = JsonDocument.Parse(stream);
        var tracker = new KillSignals.Counter();
        int Observe(string name, long ms) => tracker.Observe(KillSignals.CounterStrike(json.RootElement.GetProperty(name)), ms);
        Assert.Equal(0, Observe("warmup", 0));
        Assert.Equal(0, Observe("before_kill", 1000));
        Assert.Equal(1, Observe("after_kill", 3000));
        Assert.Equal(1, tracker.Headshots);
        Assert.Equal(0, Observe("before_kill", 3050));
        Assert.Equal(0, Observe("after_kill", 3200));
        Assert.Equal(0, Observe("spectating_teammate", 3500));
        Assert.Equal(0, Observe("before_assist", 4000));
        Assert.Equal(0, Observe("after_assist", 6000));
        Assert.Equal(0, Observe("match_end", 8000));
    }

    [Fact]
    public void NewMapAndReorderedScoresCannotDoubleCount()
    {
        var c = new KillSignals.Counter();
        Assert.Equal(0, c.Observe(new("a", 4, 1, 4), 1000));
        Assert.Equal(0, c.Observe(new("a", 6, 2, 0), 2000));
        Assert.Equal(1, c.Observe(new("a", 7, 2, 0), 2100));
        Assert.Equal(0, c.Observe(new("a", 6, 2, 0), 2200));
        Assert.Equal(0, c.Observe(new("a", 7, 2, 0), 2300));
    }

    [Fact]
    public void LeagueUsesOnlyConfirmedEventsWithDistinctIds()
    {
        var player = new { riotIdGameName = "P", riotIdTagLine = "TR1", scores = new { kills = 2 } };
        var data = JsonSerializer.SerializeToElement(new
        {
            activePlayer = player, allPlayers = new[] { player }, gameData = new { gameTime = 12 },
            events = new { Events = new[]
            {
                new { EventID = 1, EventName = "ChampionKill", KillerName = "P#TR1", EventTime = 10.0 },
                new { EventID = 2, EventName = "ChampionKill", KillerName = "P#TR1", EventTime = 11.5 },
                new { EventID = 2, EventName = "ChampionKill", KillerName = "P#TR1", EventTime = 11.5 },
                new { EventID = 3, EventName = "ChampionKill", KillerName = "P#EU", EventTime = 11.6 },
                new { EventID = 4, EventName = "Multikill", KillerName = "P#TR1", EventTime = 11.6 }
            }}
        });
        var score = KillSignals.League(data)!.Value;
        Assert.Equal(new long[] { 8000, 9500 }, KillSignals.LeagueMoments(data, score, 2, 10000));
        Assert.Null(KillSignals.LeagueMoments(data, score, 3, 10000));
        Assert.Null(KillSignals.LeagueMoments(data, score, 0, 10000));
        Assert.Null(KillSignals.LeagueMoments(data, score with { Clock = 22 }, 1, 10000));
        var streak = new KillStreak();
        streak.Add(new KillPulse(10000, true, 2, Moments: [8000, 9500]));
        Assert.Equal(new double[] { 10, 11.5 }, streak.Take(13000, 2, true)!.Markers(15));
    }

    [Fact]
    public void FeedRejectsFlickerButRecognizesReplacementsAndReordering()
    {
        var tracker = new FeedTracker();
        int Frame(long now, params string[] victims) => tracker.Observe(victims, now);
        Assert.Equal(0, Frame(0));
        Assert.Equal(0, Frame(400));
        Assert.Equal(0, Frame(800, "A"));
        Assert.Equal(1, Frame(1200, "A"));
        Assert.Equal(0, Frame(1600));
        Assert.Equal(0, Frame(2000, "A"));
        Assert.Equal(0, Frame(2400, "A"));
        Assert.Equal(0, Frame(2800, "B"));
        Assert.Equal(1, Frame(3200, "B"));
        Assert.Equal(0, Frame(3600, "B", "C"));
        Assert.Equal(1, Frame(4000, "C", "B"));
        Assert.Equal(0, Frame(4400, "B", "C"));
        Assert.Equal(0, Frame(8000, "D"));
        Assert.Equal(0, Frame(8400, "D"));
        Assert.Equal(0, Frame(8800, "", ""));
        Assert.Equal(1, Frame(9200, "", ""));
    }

    [Theory]
    [InlineData(1920,1080,599,302,75)]
    [InlineData(2560,1440,798,403,100)]
    [InlineData(3440,1440,798,403,100)]
    public void ScalesHudAndRejectsVictimSide(int width, int height, int w, int h, int top)
    {
        Assert.Equal((w,h,top), FeedGeometry.Region(width, height));
        Assert.True(FeedGeometry.KillerSide(w * 0.5, w));
        Assert.False(FeedGeometry.KillerSide(w * 0.86, w));
        Assert.True(FeedGeometry.IsLetter(190, 187, 189));
        Assert.False(FeedGeometry.IsLetter(245, 120, 110));
        Assert.False(FeedGeometry.IsLetter(160, 153, 159));
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(5, 2)]
    [InlineData(7, 2)]
    public void ConfigurableGapUsesActualVideoEnd(int gap, int expected)
    {
        var streak = new KillStreak();
        streak.Add(1, 1000);
        streak.Add(1, 5100);
        var clip = Assert.IsType<KillHighlight>(streak.Take(11000, 1, true, gapSeconds: gap, segmentAgeMs: 650));
        Assert.Equal(expected, clip.Count);
        Assert.Equal(5.65, clip.Markers(15)[0], 2);
    }

    [Fact]
    public void WaitsForPendingVideoAndRejectsVeryOldPackets()
    {
        var streak = new KillStreak();
        streak.Add(1, 5000);
        Assert.Null(streak.Take(8500, 1, true, segmentAgeMs: 2500));
        Assert.Equal(1, streak.Take(9000, 1, true, segmentAgeMs: 200)?.Count);
        var counter = new KillSignals.Counter();
        Assert.Equal(0, counter.Observe(new("cs", 5, 30, 3), 0));
        Assert.Equal(0, counter.Observe(new("cs", 3, 20, 3), 500));
        Assert.Equal(0, counter.Observe(new("cs", 5, 31, 3), 1000));
    }

    [Fact]
    public void BusyRecorderNeverCombinesDistantFightsOrCountsExpiredKills()
    {
        var streak = new KillStreak();
        streak.Add(new KillPulse(100, true, 2, 1));
        streak.Add(1, 6000);
        Assert.Null(streak.Take(9500, 1, false));
        Assert.Equal("2K · 1HS", streak.Take(9600, 1, true)!.Label);
        Assert.Equal("1K", streak.Take(9600, 1, true)!.Label);
        streak.Add(1, 10000);
        Assert.Null(streak.Take(14500, 1, true, 3));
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

    [Fact]
    public void KdaNeedsAStableBaselineAndConfirmsOnlyNewKills()
    {
        var s = new RecordedKda();
        Assert.Equal(0, s.Observe("10:21  5 / 0 / 4", 0));
        Assert.Equal(0, s.Observe("5/0/4", 500));
        Assert.Equal(0, s.Observe("8/0/4", 1000));
        Assert.Equal(0, s.Observe("5/0/4", 1500));
        Assert.Equal(0, s.Observe("7/0/5", 2000));
        Assert.Equal(2, s.Observe("7/0/5", 2500));
        Assert.Equal(0, s.Observe("7/0/5", 3000));
        Assert.Equal(0, s.Observe("9/0/5", 7200));
        Assert.Equal(0, s.Observe("9/0/5", 8200));
    }

    [Theory]
    [InlineData("2/3")]
    [InlineData("2/3/4 7/7/7")]
    [InlineData("22:34")]
    [InlineData("5/0/3/4")]
    public void KdaRejectsAmbiguousText(string sample)
    {
        var s = new RecordedKda();
        s.Observe("1/0/0", 0);
        s.Observe("1/0/0", 500);
        Assert.Equal(0, s.Observe(sample, 1000));
        Assert.Equal(0, s.Observe(sample, 1500));
    }

    [Theory]
    [InlineData("LoL", "", true)]
    [InlineData("CS2", "AA", false)]
    [InlineData("VALORANT", "!!!", false)]
    [InlineData("CS2", "Joe", true)]
    [InlineData("VALORANT", "J03", true)]
    [InlineData("desktop", "Player", false)]
    public void RestrictsVideoProfiles(string game, string name, bool allowed) =>
        Assert.Equal(allowed, RecordedHud.CanScan(game, name));

    [Fact]
    public void NameMaskRequiresTeamColor()
    {
        Assert.True(RecordedHud.IsCsName(234,196,85,true));
        Assert.True(RecordedHud.IsCsName(110,177,240,false));
        Assert.False(RecordedHud.IsCsName(251,251,251,true));
        Assert.False(RecordedHud.IsCsName(251,251,251,false));
    }

    [Fact]
    public void VideoMarkersPreserveExistingAndNeverOverflow()
    {
        double[] hits = [-1, 0, 1.1, 2, 2, 5, double.NaN];
        var merged = RecordedHud.MergeMarkers([1, 4.5], hits, 5);
        Assert.Equal(new[] { 0d, 1, 2, 4.5 }, merged);
        Assert.Equal(merged, RecordedHud.MergeMarkers(merged, hits, 5));
        Assert.Equal(100, RecordedHud.MergeMarkers([150], Enumerable.Range(0, 120).Select(i => (double)i), 160).Length);
    }

    [Fact]
    public void RapidRowsGetIndividualConfirmationTimes()
    {
        var feed = new FeedTracker();
        feed.Observe([], 0);
        feed.Observe([], 500);
        Assert.Equal(0, feed.Observe(["One"], 1100));
        Assert.Equal(1, feed.Observe(["Two", "One"], 1600));
        Assert.Equal(1100, feed.EventTime);
        Assert.Equal(1, feed.Observe(["Two", "Three", "One"], 2100));
        Assert.Equal(1600, feed.EventTime);
        Assert.Equal(1, feed.Observe(["Three", "Two"], 2600));
        Assert.Equal(2100, feed.EventTime);
        Assert.Equal(0, feed.Observe(["Three", "Two"], 3100));
    }

    [Theory]
    [InlineData("ALPH4X")]
    [InlineData("ALPHAXX")]
    [InlineData("ALPAX")]
    public void DoesNotReplayMinorOcrChanges(string changed)
    {
        var feed = new FeedTracker();
        feed.Observe(["ALPHAX"], 0);
        feed.Observe(["ALPHAX"], 500);
        Assert.Equal(0, feed.Observe([changed], 1000));
        Assert.Equal(0, feed.Observe([changed], 1500));
        Assert.Equal(0, feed.Observe(["ALPHAX"], 2000));
    }

    [Fact]
    public void SimilarButSimultaneouslyVisibleOpponentsAreSeparate()
    {
        var feed = new FeedTracker();
        feed.Observe(["ALPHA1"], 0);
        feed.Observe(["ALPHA1"], 500);
        feed.Observe(["ALPHA1","ALPHA2"], 1000);
        Assert.Equal(1, feed.Observe(["ALPHA1","ALPHA2"], 1500));
    }

    [Fact]
    public void KdaBounceAndImpossibleJumpDoNotRewriteScore()
    {
        var kda = new RecordedKda();
        long ms = 0;
        int Pair(int kills)
        {
            kda.Observe($"{kills}/0/0", ms += 500);
            int hits = kda.Observe($"{kills}/0/0", ms += 500);
            Assert.Equal(ms-500, kda.EventTime);
            return hits;
        }
        Assert.Equal(0, Pair(8));
        Assert.Equal(0, Pair(5));
        Assert.Equal(0, Pair(8));
        Assert.Equal(0, Pair(88));
        Assert.Equal(1, Pair(9));
    }

    [Theory]
    [InlineData(false,2)]
    [InlineData(true,4)]
    public void RangeContextConfirmsWithoutPublishingOutsideSelection(bool detailed, int fps)
    {
        var plan = new ScanWindow(11.5, 20, 30, detailed);
        Assert.Equal(fps, plan.Fps);
        Assert.Equal(9.5, plan.Start);
        Assert.Equal(11.5, plan.Length);
        Assert.Null(plan.Marker(1500));
        Assert.Equal(11.5, plan.Marker(2000));
        Assert.Equal(19.75, plan.Marker(10250));
        Assert.Null(plan.Marker(10500));
        plan = new ScanWindow(.25, 29.5, 30, detailed);
        Assert.Equal(0, plan.Start);
        Assert.Equal(30, plan.Length);
    }

    [Fact]
    public void OnlyOneFlaggedRandomAccessVideoUnitQualifiesForStreaming()
    {
        var ts = new byte[188];
        ts[0] = 0x47; ts[1] = 0x41; ts[3] = 0x30; ts[4] = 1; ts[5] = 0x40;
        ts[8] = 1; ts[9] = 0xe0;
        var audio = ts.ToArray(); audio[9] = 0xc0;
        Assert.True(ReplayTransport.HasSingleVideoStart([.. audio, .. ts]));
        Assert.False(ReplayTransport.HasSingleVideoStart(audio));
        Assert.False(ReplayTransport.HasSingleVideoStart([.. ts, .. ts]));
        Assert.False(ReplayTransport.HasSingleVideoStart(ts.AsSpan(1)));
        ts[4] = 183;
        Assert.False(ReplayTransport.HasSingleVideoStart(ts));
        ts[0] = 1;
        Assert.False(ReplayTransport.HasSingleVideoStart(ts));
    }
}

public sealed class AceTests
{
    [Theory]
    [InlineData("B E L A", "Roll Clip", true)]
    [InlineData("ACE", "rollclip#123", true)]
    [InlineData("TEAM ACE", "RollClip", false)]
    [InlineData("ACE", "Other", false)]
    [InlineData("ACE", "RollClip2", false)]
    [InlineData("WON", "RollClip", false)]
    public void OnlyPersonalBanner(string title, string name, bool expected) =>
        Assert.Equal(expected, AceTracker.Matches(title, name, "RollClip"));

    [Fact]
    public void AceNeedsBannerAndKeepsDistantKillsWithinVideo()
    {
        var tracker = new AceTracker();
        tracker.Observe(1000, 2, 0, false);
        tracker.Observe(16000, 3, 15000, false);
        Assert.Null(tracker.Take(19000, 30, true));
        tracker.Observe(20000, 0, 0, true);
        tracker.Observe(21000, 0, 0, true);
        Assert.Null(tracker.Take(21000, 30, true));
        Assert.Null(tracker.Take(22000, 30, false));
        var ace = Assert.IsType<KillHighlight>(tracker.Take(23000, 30, true));
        Assert.Equal("ACE", ace.Label);
        Assert.Equal(new KillCue[] { new(7, 2), new(22, 3), new(27, 0, true) }, ace.Cues(30));
        Assert.Equal(new double[] { 7, 12 }, ace.Markers(15));
        Assert.Null(tracker.Take(24000, 30, true));
    }

    [Fact]
    public void CoincidentKillAndBannerRemainOneButton()
    {
        var tracker = new AceTracker();
        tracker.Observe(6000, 1, 6000, true);
        Assert.Equal(new KillCue(13, 1, true), Assert.Single(tracker.Take(8000, 15, true)!.Cues(15)));
        tracker.Observe(30000, 0, 0, true);
        Assert.Null(tracker.Take(49000, 15, true));
    }
}

public sealed class RoundHighlightTests
{
    [Fact]
    public void RoundKeepsSeparatedKillsAndWaitsForPostRoll()
    {
        var t = new AceTracker();
        t.Observe(1000, 1, 500, false);
        t.BuyPhase(6000);
        foreach (long ms in new long[] { 12000, 28000, 47000, 65000, 89000 })
            t.Observe(ms + 1000, 1, ms, false, headshots: ms == 28000 ? 1 : 0);
        t.Observe(90000, 0, 90000, true);
        Assert.Null(t.Take(94000, 90, true, true));
        Assert.Equal(88, t.Window(95000, 120));
        Assert.Equal(60, t.Window(95000, 60));
        var clip = Assert.IsType<KillHighlight>(t.Take(95000, 88, true, true));
        Assert.Equal(5, clip.Count);
        Assert.Equal(new double[] { 5, 21, 40, 58, 82, 83 }, clip.Markers(88));
        Assert.True(clip.Cues(88)[1].Headshot);
        Assert.True(clip.Cues(88)[5].Ace);
        Assert.Equal(0, t.Window(96000, 120));
    }

    [Fact]
    public void ClutchHasSeparateIdentityAndCanHaveNoKills()
    {
        Assert.True(AceTracker.IsBuyPhase("SATIN ALMA EVRESİ"));
        Assert.True(AceTracker.IsBuyPhase("Buy Phase"));
        Assert.True(AceTracker.Matches("CLUTCH", "Me123", "Me123", true));
        Assert.False(AceTracker.Matches("CLUTCH", "Me123", "Me123"));
        Assert.False(AceTracker.Matches("ACE", "Me123", "Me123", true));
        Assert.False(AceTracker.Matches("CLUTCH", "Other", "Me123", true));
        var t = new AceTracker();
        t.BuyPhase(5000);
        t.Observe(75000, 0, 75000, true, true);
        Assert.Equal(75, t.Window(80000, 180));
        var clip = Assert.IsType<KillHighlight>(t.Take(80000, 75, true, true));
        Assert.Equal("CLUTCH", clip.Label);
        Assert.True(Assert.Single(clip.Cues(75)).Clutch);
    }

    [Fact]
    public void LateConfirmationAndNoBuyPhaseAreBounded()
    {
        var t = new AceTracker();
        t.Observe(100000, 0, 100000, true);
        t.Observe(101000, 1, 100000, true);
        Assert.Equal(35, t.Window(105000, 180));
        Assert.Equal(1, t.Take(105000, 35, true, true)!.Count);
        Assert.True(RecordedHud.CanScan("VALORANT", ""));
        Assert.False(RecordedHud.CanScan("CS2", ""));
    }

    [Fact]
    public void PortraitRequiresOpposingTeamAndRejectsSelfRevive()
    {
        byte[] p = new byte[640 * 360 * 4];
        Assert.Empty(ValorantVision.PersonalRows([]));
        for (int y = 90; y <= 120; y++)
        for (int x = 250; x <= 565; x++)
        {
            int i = (640 * y + x) * 4;
            if (x < 300 && (y == 90 || y == 120)) p[i+1] = p[i+2] = 230;
            else if (x < 460) p[i+1] = 180;
        }
        Assert.Empty(ValorantVision.PersonalRows(p));
        for (int y = 90; y <= 120; y++)
        for (int x = 465; x <= 555; x++) p[(640*y+x)*4+2] = 200;
        Assert.Equal(105, Assert.Single(ValorantVision.PersonalRows(p)));
        Assert.False(ValorantVision.Headshot(p, 105));
        for (int y = 90; y <= 120; y++)
        for (int x = 595; x <= 620; x++) p[(640*y+x)*4+1] = p[(640*y+x)*4+2] = 245;
        Assert.Empty(ValorantVision.PersonalRows(p));
    }

    [Fact]
    public void GlyphNeedsBothArmsAndRedContext()
    {
        byte[] p = new byte[640 * 360 * 4];
        for (int y = -10; y <= 10; y++)
        for (int x = -10; x <= 10; x++)
        {
            int a = Math.Min(Math.Abs(x), Math.Abs(y)), b = Math.Max(Math.Abs(x), Math.Abs(y));
            if (!(a == 0 && b >= 4 || a >= 4 && a + b is >= 10 and <= 12)) continue;
            int i = ((105+y)*640 + 440+x)*4;
            p[i] = p[i+1] = p[i+2] = 255;
        }
        Assert.False(ValorantVision.Headshot(p, 105));
        for (int x = 460; x < 540; x++) p[(105*640+x)*4+2] = 245;
        Assert.True(ValorantVision.Headshot(p, 105));
    }
}
