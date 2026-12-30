using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class NextGenFeaturesTests
{
    private static string? FindSystemFfmpeg()
    {
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "ffmpeg.exe" }
            : new[] { "/usr/bin/ffmpeg", "/usr/local/bin/ffmpeg", "ffmpeg" };
        foreach (var candidate in candidates)
        {
            if (Path.IsPathRooted(candidate) && File.Exists(candidate))
                return candidate;
            try
            {
                using var p = Process.Start(new ProcessStartInfo(candidate, "-version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                if (p is not null && p.WaitForExit(3000) && p.ExitCode == 0)
                    return candidate;
            }
            catch { }
        }
        return null;
    }

    private static string MakeTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rollclip-nextgen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch { }
    }

    // -------------------------------------------------------------------------
    // 1. AudioWaveform & Adaptive Spike Detection (Zero-FFmpeg + Real FFmpeg)
    // -------------------------------------------------------------------------

    [Fact]
    public void AudioWaveform_ComputeEnvelope_HandlesSilenceImpulsesAndShortMinValue()
    {
        var silent = new short[8000];
        var silentPeaks = AudioWaveform.ComputeEnvelope(silent, 64);
        Assert.Equal(64, silentPeaks.Length);
        Assert.All(silentPeaks, v => Assert.Equal(0f, v));

        var pcm = new short[8000];
        for (var i = 1000; i < 1200; i++) pcm[i] = short.MinValue;
        for (var i = 5000; i < 5200; i++) pcm[i] = 16000;

        var peaks = AudioWaveform.ComputeEnvelope(pcm, 80);
        Assert.Equal(80, peaks.Length);
        Assert.InRange(peaks[10], 0.9f, 1.0f);
        Assert.InRange(peaks[50], 0.35f, 0.7f);
        Assert.Equal(0f, peaks[0]);

        // Clamps bucket count to [MinBuckets, MaxBuckets]
        Assert.Equal(AudioWaveform.MinBuckets, AudioWaveform.ComputeEnvelope(pcm, 2).Length);
        Assert.Equal(AudioWaveform.MaxBuckets, AudioWaveform.ComputeEnvelope(pcm, 9999).Length);
    }

    [Fact]
    public void AudioWaveform_StreamingAccumulator_CompactsLongStreamsInConstantMemory()
    {
        var acc = new AudioWaveform.StreamingAccumulator();
        // Push 20,000 samples (> 4096 slots, forcing multiple compactions) with a loud burst near the middle.
        for (var i = 0; i < 20_000; i++)
        {
            short sample = i is >= 9500 and < 10_500 ? (short)28000 : (short)1500;
            acc.AddSample(sample);
        }
        Assert.Equal(20_000, acc.TotalSamples);
        var peaks = acc.Finish(40);
        Assert.Equal(40, peaks.Length);
        Assert.True(peaks[19] > 0.9f || peaks[20] > 0.9f);
        Assert.True(peaks[0] < 0.2f);
        Assert.True(peaks[39] < 0.2f);
    }

    [Fact]
    public void AudioWaveform_DetectSpikes_FindsProminentBurstsAndIgnoresQuietTracks()
    {
        var quiet = Enumerable.Repeat(0.05f, 100).ToArray();
        Assert.Empty(AudioWaveform.DetectSpikes(quiet, 30.0));
        Assert.Empty(AudioWaveform.DetectSpikes([], 30.0));
        Assert.Empty(AudioWaveform.DetectSpikes(quiet, 0));

        // Baseline ambience (~0.15) with 3 prominent hype peaks at buckets 20 (6s), 50 (15s), 80 (24s)
        var peaks = Enumerable.Repeat(0.15f, 100).ToArray();
        peaks[20] = 0.92f;
        peaks[21] = 0.70f;
        peaks[50] = 1.00f;
        peaks[53] = 0.85f; // Within minGapSeconds of bucket 50 (0.9s apart) -> suppressed
        peaks[80] = 0.88f;

        var spikes = AudioWaveform.DetectSpikes(peaks, 30.0, sensitivity: 2.5, minGapSeconds: 4.0);
        Assert.Equal(3, spikes.Length);
        Assert.InRange(spikes[0], 5.5, 6.8);
        Assert.InRange(spikes[1], 14.5, 15.8);
        Assert.InRange(spikes[2], 23.5, 24.8);

        // Range restriction finds only the middle spike
        var ranged = AudioWaveform.DetectSpikes(peaks, 30.0, sensitivity: 2.5, minGapSeconds: 4.0, startSeconds: 10, endSeconds: 20);
        Assert.Single(ranged);
        Assert.InRange(ranged[0], 14.5, 15.8);
    }

    // -------------------------------------------------------------------------
    // 2. ClipTimeline Multi-Cut Algebra & Filtergraph
    // -------------------------------------------------------------------------

    [Fact]
    public void ClipTimeline_NormalizesOverlapsComputesKeptSegmentsAndMapsBookmarks()
    {
        var cuts = new TimeSegment[]
        {
            new(10, 15),
            new(14, 18), // overlaps previous -> merged [10, 18]
            new(25, 25.01), // tiny -> dropped
            new(2, 4),
            new(double.NaN, 5)
        };

        var normalized = ClipTimeline.NormalizeCuts(0, 30, cuts);
        Assert.Equal([new TimeSegment(2, 4), new TimeSegment(10, 18)], normalized);

        var kept = ClipTimeline.KeptSegments(0, 30, cuts);
        Assert.Equal([new TimeSegment(0, 2), new TimeSegment(4, 10), new TimeSegment(18, 30)], kept);
        Assert.Equal(20.0, ClipTimeline.TotalDuration(kept), 3);

        // Bookmark mapping: 1.0 -> 1.0, 3.0 (in cut) -> dropped, 7.0 -> 5.0, 12.0 (in cut) -> dropped, 20.0 -> 10.0
        var mappedMarks = ClipTimeline.MapBookmarks([1.0, 3.0, 7.0, 12.0, 20.0], kept);
        Assert.Equal([1.0, 5.0, 10.0], mappedMarks);

        var cues = new KillCue[] { new(7.0, 2), new(12.0, 1), new(20.0, 0, Ace: true) };
        var mappedCues = ClipTimeline.MapCues(cues, kept);
        Assert.Equal(2, mappedCues.Length);
        Assert.Equal(5.0, mappedCues[0].Time);
        Assert.Equal(10.0, mappedCues[1].Time);
        Assert.True(mappedCues[1].Ace);

        // Playback skip-over
        Assert.Null(ClipTimeline.NextPlaybackPosition(1.5, normalized));
        Assert.Equal(4.0, ClipTimeline.NextPlaybackPosition(2.5, normalized));
        Assert.Equal(18.0, ClipTimeline.NextPlaybackPosition(12.0, normalized));
    }

    [Fact]
    public void ClipTimeline_BuildMultiSegmentFilterGraph_HandlesSingleDualAndMutedAudio()
    {
        var kept = new[] { new TimeSegment(0, 3), new TimeSegment(6, 10) };

        var singleAudio = ClipTimeline.BuildMultiSegmentFilterGraph(kept, new ExportMix(VideoLayout.Original, 80, 100), 0, mixMicrophone: false, mute: false, hasAudio: true);
        Assert.Contains("trim=start=0.000:end=3.000", singleAudio);
        Assert.Contains("trim=start=6.000:end=10.000", singleAudio);
        Assert.Contains("volume=0.80", singleAudio);
        Assert.Contains("concat=n=2:v=1:a=1[vout][aout]", singleAudio);

        var dualMic = ClipTimeline.BuildMultiSegmentFilterGraph(kept, new ExportMix(VideoLayout.PortraitCrop, 100, 120), 720, mixMicrophone: true, mute: false, hasAudio: true);
        Assert.Contains("[0:a:1]atrim=start=0.000:end=3.000", dualMic);
        Assert.Contains("amix=inputs=2:duration=first:normalize=0,alimiter=", dualMic);
        Assert.Contains("crop=720:1280", dualMic);

        var muted = ClipTimeline.BuildMultiSegmentFilterGraph(kept, ExportMix.Original, 0, mixMicrophone: false, mute: true, hasAudio: true);
        Assert.Contains("concat=n=2:v=1:a=0[vout]", muted);
        Assert.DoesNotContain("atrim", muted);
    }

    // -------------------------------------------------------------------------
    // 3. ClipMerge Logic & Filtergraph
    // -------------------------------------------------------------------------

    [Fact]
    public void ClipMerge_EvaluatesStreamCopyCompatibilityAndBuildsNormalizedGraph()
    {
        var info1080 = new Mp4VideoInfo(TimeSpan.FromSeconds(5), 1920, 1080, false, null, null);
        var info1440 = new Mp4VideoInfo(TimeSpan.FromSeconds(4), 2560, 1440, false, null, null);

        Assert.True(ClipMerge.CanStreamCopy([info1080, info1080], [true, true]));
        Assert.False(ClipMerge.CanStreamCopy([info1080, info1440], [true, true]));
        Assert.False(ClipMerge.CanStreamCopy([info1080, info1080], [true, false]));
        Assert.False(ClipMerge.CanStreamCopy([info1080], [true]));

        Assert.Equal((2560, 1440), ClipMerge.ResolveTargetDimensions([info1080, info1440]));
        Assert.Equal((1920, 1080), ClipMerge.ResolveTargetDimensions([new Mp4VideoInfo(TimeSpan.FromSeconds(1), 0, 0, false, null, null)]));

        var graph = ClipMerge.BuildNormalizeFilterGraph(1920, 1080, [true, false], [5.0, 4.0]);
        Assert.Contains("[0:a:0]aformat=", graph);
        Assert.Contains("anullsrc=channel_layout=stereo:sample_rate=48000,atrim=0:4.000", graph);
        Assert.Contains("concat=n=2:v=1:a=1[vout][aout]", graph);

        var silentGraph = ClipMerge.BuildNormalizeFilterGraph(1280, 720, [false, false], [2.0, 3.0]);
        Assert.Contains("concat=n=2:v=1:a=0[vout]", silentGraph);

        Assert.Equal("C:/Users/O'Brien/clip.mp4".Replace("'", "'\\''"), ClipMerge.EscapeConcatPath(@"C:\Users\O'Brien\clip.mp4"));
    }

    // -------------------------------------------------------------------------
    // 4. LiveMarkerTracker
    // -------------------------------------------------------------------------

    [Fact]
    public void LiveMarkerTracker_MapsRelativeClipAndSessionTimestampsWithDeduplication()
    {
        var tracker = new LiveMarkerTracker();
        var freq = Stopwatch.Frequency;
        var t0 = 100 * freq;

        Assert.True(tracker.Mark(t0 + 10 * freq));
        Assert.False(tracker.Mark(t0 + 10 * freq + freq / 10)); // < 0.25s dedup
        Assert.True(tracker.Mark(t0 + 25 * freq));
        Assert.True(tracker.Mark(t0 + 55 * freq));
        Assert.Equal(3, tracker.Count);

        // Save 30s clip at t0 + 60s -> window [30s, 60s] contains only the marker at 55s -> relative 25s
        var clipMarks = tracker.ExtractForClip(30.0, t0 + 60 * freq);
        Assert.Equal([25.0], clipMarks);

        // Session starting at t0 with duration 60s contains all three: 10s, 25s, 55s
        var sessionMarks = tracker.ExtractForSession(t0, 60.0);
        Assert.Equal([10.0, 25.0, 55.0], sessionMarks);

        tracker.Clear();
        Assert.Equal(0, tracker.Count);
    }

    // -------------------------------------------------------------------------
    // 5. HudPolicy & Placement
    // -------------------------------------------------------------------------

    [Fact]
    public void HudPlacement_ComputesAllCornersClampsAndFormatsStatus()
    {
        var work = new HudRect(0, 0, 1920, 1080);
        var tr = HudPlacement.Calculate(work, 200, 36, HudCorner.TopRight, 16);
        var tl = HudPlacement.Calculate(work, 200, 36, HudCorner.TopLeft, 16);
        var br = HudPlacement.Calculate(work, 200, 36, HudCorner.BottomRight, 16);
        var bl = HudPlacement.Calculate(work, 200, 36, HudCorner.BottomLeft, 16);

        Assert.Equal(new HudPoint(1704, 16), tr);
        Assert.Equal(new HudPoint(16, 16), tl);
        Assert.Equal(new HudPoint(1704, 1028), br);
        Assert.Equal(new HudPoint(16, 1028), bl);

        // Clamps safely on tiny screen
        var tiny = HudPlacement.Calculate(new HudRect(10, 20, 100, 30), 200, 50, HudCorner.BottomRight, 16);
        Assert.Equal(new HudPoint(10, 20), tiny);

        Assert.Equal("REC · 02:15", HudPlacement.FormatStatus(true, TimeSpan.FromSeconds(135), ReplayBufferStorage.Disk, 0, true));
        Assert.Equal("KAYIT · 02:15", HudPlacement.FormatStatus(true, TimeSpan.FromSeconds(135), ReplayBufferStorage.Disk, 0, false));
        Assert.Contains("RAM", HudPlacement.FormatStatus(false, TimeSpan.FromSeconds(60), ReplayBufferStorage.Ram, 128L << 20, true));
        Assert.Contains("guard", HudPlacement.FormatStatus(false, TimeSpan.FromSeconds(45), ReplayBufferStorage.DiskFallback, 0, true));
        Assert.Equal(HudCorner.TopRight, new HudSettings(true, (HudCorner)99).Normalize().Corner);
    }

    // -------------------------------------------------------------------------
    // 6. SessionRecorder (Deterministic Zero-FFmpeg + Argument Builder)
    // -------------------------------------------------------------------------

    [Fact]
    public void SessionRecorder_BuildsCrashSafeFragmentedMp4Arguments()
    {
        var args = SessionRecorder.BuildArguments(["-i", "in"], ["-c:v", "h264_nvenc"], "/tmp/out.partial");
        Assert.Contains("-progress", args);
        Assert.Contains("pipe:1", args);
        Assert.Contains("+frag_keyframe+empty_moov+default_base_moof", args);
        Assert.Equal("/tmp/out.partial", args[^1]);
    }

    [Fact]
    public async Task SessionRecorder_FakeProcess_SignalsReadyAndHandlesUnexpectedCrash()
    {
        var dir = MakeTempDir();
        try
        {
            var dest = Path.Combine(dir, "session.mp4");
            await using var recorder = new SessionRecorder("fake", dest, [], [], (_, wd, _) =>
            {
                var psi = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c echo out_time_us=1000000 & echo progress=continue & ping -n 2 127.0.0.1 >nul & exit /b 2")
                    : new ProcessStartInfo("/bin/sh", "-c \"echo out_time_us=1000000; echo progress=continue; sleep 0.2; exit 2\"");
                psi.WorkingDirectory = wd;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                return Process.Start(psi)!;
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await recorder.WaitUntilReadyAsync(cts.Token);
            Assert.True(recorder.RecordedDuration >= TimeSpan.FromSeconds(1));
            await Assert.ThrowsAsync<CaptureException>(() => recorder.Completion.WaitAsync(cts.Token));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    // -------------------------------------------------------------------------
    // 7. ClipStore Notes, Tags, Search & Safe Recycle Bin Delete
    // -------------------------------------------------------------------------

    [Fact]
    public void ClipStore_UpdatesMetadataSanitizesTagsAndSupportsTagSearch()
    {
        var dir = MakeTempDir();
        try
        {
            var db = Path.Combine(dir, "library.json");
            var store = new ClipStore(db);
            var id = Guid.NewGuid();
            var clip = new Clip(id, Path.Combine(dir, "clip.mp4"), "Clip 1", DateTimeOffset.UtcNow, 1024, TimeSpan.FromSeconds(12), Game: "VALORANT");
            store.Add(clip);

            var parsed = ClipStore.ParseTagsInput("#Clutch, ace; #Ace, #Funny Moment,  , #verylongtagnamethatexceedstwentyfourchars");
            Assert.Equal(["Clutch", "ace", "Funny Moment", "verylongtagnamethatexcee"], parsed);

            var updated = store.UpdateMetadata(id, "1v4 Haven Clutch", "VALORANT", "Last round spike defuse", parsed);
            Assert.NotNull(updated);
            Assert.Equal("1v4 Haven Clutch", updated.Name);
            Assert.Equal("Last round spike defuse", updated.Notes);
            Assert.Equal(4, updated.Tags!.Length);

            Assert.True(ClipStore.MatchesSearch(updated, "#clutch"));
            Assert.True(ClipStore.MatchesSearch(updated, "defuse"));
            Assert.True(ClipStore.MatchesSearch(updated, "Haven"));
            Assert.False(ClipStore.MatchesSearch(updated, "#nonexistent"));

            // Reload from disk verifies persistence & old JSON backwards compatibility
            var reloaded = new ClipStore(db).Find(id);
            Assert.Equal("Last round spike defuse", reloaded!.Notes);
            Assert.Equal(updated.Tags, reloaded.Tags);

            var legacyJson = """[{"Id":"11111111-1111-1111-1111-111111111111","FilePath":"a.mp4","Name":"Old","CreatedAt":"2026-01-01T00:00:00Z","Bytes":100,"Duration":"00:00:10"}]""";
            var legacy = JsonSerializer.Deserialize<Clip[]>(legacyJson);
            Assert.Single(legacy!);
            Assert.Null(legacy![0].Notes);
            Assert.Null(legacy[0].Tags);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void ClipStore_DeleteLocal_WithTrashDelegatePreservesOriginalFilenameAndCleansStageDir()
    {
        var dir = MakeTempDir();
        try
        {
            var db = Path.Combine(dir, "library.json");
            var store = new ClipStore(db);
            var id = Guid.NewGuid();
            var mp4 = Path.Combine(dir, "My Ace Clip.mp4");
            File.WriteAllBytes(mp4, [1, 2, 3, 4]);
            store.Add(new Clip(id, mp4, "My Ace Clip", DateTimeOffset.UtcNow, 4, TimeSpan.FromSeconds(5)));

            string? trashedFileName = null;
            var deleted = store.DeleteLocal(id, dir, out var deferred, trashFile: staged =>
            {
                trashedFileName = Path.GetFileName(staged);
                File.Delete(staged); // Simulate OS moving file to Recycle Bin
                return true;
            });

            Assert.True(deleted);
            Assert.Null(deferred);
            Assert.Equal("My Ace Clip.mp4", trashedFileName);
            Assert.False(File.Exists(mp4));
            Assert.Empty(Directory.GetDirectories(dir)); // Staging subdirectory removed cleanly

            // Fallback to File.Delete when trash delegate returns false
            var id2 = Guid.NewGuid();
            var mp4Two = Path.Combine(dir, "Second.mp4");
            File.WriteAllBytes(mp4Two, [5, 6, 7, 8]);
            store.Add(new Clip(id2, mp4Two, "Second", DateTimeOffset.UtcNow, 4, TimeSpan.FromSeconds(5)));
            Assert.True(store.DeleteLocal(id2, dir, out var deferred2, trashFile: _ => false));
            Assert.Null(deferred2);
            Assert.False(File.Exists(mp4Two));
            Assert.Empty(Directory.GetDirectories(dir));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    // -------------------------------------------------------------------------
    // 8. GamepadCombo, GameCatalog & DisplayTopology
    // -------------------------------------------------------------------------

    [Fact]
    public void GamepadComboDetector_HoldTimerAndEdgeTriggerWorkAcrossPresets()
    {
        var detector = new GamepadComboDetector(GamepadComboPreset.ViewAndMenu, holdMs: 400);
        var save = GamepadButtons.Back | GamepadButtons.Start;

        Assert.Equal(GamepadAction.None, detector.Update(save, 1000));
        Assert.Equal(GamepadAction.None, detector.Update(save, 1300));
        Assert.Equal(GamepadAction.SaveClip, detector.Update(save, 1400));
        // Still held -> must NOT spam
        Assert.Equal(GamepadAction.None, detector.Update(save, 2000));
        // Release and press again -> arms again
        Assert.Equal(GamepadAction.None, detector.Update(GamepadButtons.None, 2100));
        Assert.Equal(GamepadAction.None, detector.Update(save, 2200));
        Assert.Equal(GamepadAction.SaveClip, detector.Update(save, 2650));

        // 3-button marker combo works and takes priority
        detector.Reset();
        var marker = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Back;
        Assert.Equal(GamepadAction.None, detector.Update(marker, 3000));
        Assert.Equal(GamepadAction.DropMarker, detector.Update(marker, 3450));

        // Other presets
        var bumperPreset = new GamepadComboDetector(GamepadComboPreset.BumpersAndMenu, holdMs: 300);
        var bumperSave = GamepadButtons.LeftShoulder | GamepadButtons.RightShoulder | GamepadButtons.Start;
        Assert.Equal(GamepadAction.None, bumperPreset.Update(bumperSave, 100));
        Assert.Equal(GamepadAction.SaveClip, bumperPreset.Update(bumperSave, 450));

        var sticksPreset = new GamepadComboDetector(GamepadComboPreset.BothSticks, holdMs: 300);
        var sticksSave = GamepadButtons.LeftThumb | GamepadButtons.RightThumb;
        Assert.Equal(GamepadAction.None, sticksPreset.Update(sticksSave, 100));
        Assert.Equal(GamepadAction.SaveClip, sticksPreset.Update(sticksSave, 450));

        Assert.Contains("View + Menu", GamepadComboDetector.DescribePreset(GamepadComboPreset.ViewAndMenu, true));
        Assert.Contains("L3 + R3", GamepadComboDetector.DescribePreset(GamepadComboPreset.BothSticks, false));
    }

    [Fact]
    public void GameCatalog_ResolvesKnownGamesAndExcludesLaunchersAndGenericRuntimes()
    {
        Assert.True(GameCatalog.Count >= 60);
        Assert.Equal("VALORANT", GameCatalog.ResolveDisplayName("VALORANT-Win64-Shipping.exe"));
        Assert.Equal("Counter-Strike 2", GameCatalog.ResolveDisplayName(@"C:\Games\cs2.exe"));
        Assert.Equal("ELDEN RING", GameCatalog.ResolveDisplayName("eldenring"));
        Assert.True(GameCatalog.IsAutoDetectableGame("Marvel-Win64-Shipping"));
        // Generic Java runtime should map name but NOT auto-start capture on random Java IDEs
        Assert.Equal("Minecraft", GameCatalog.ResolveDisplayName("javaw"));
        Assert.False(GameCatalog.IsAutoDetectableGame("javaw"));
        // Excluded anti-cheat/launchers never resolve
        Assert.Null(GameCatalog.ResolveDisplayName("steam"));
        Assert.Null(GameCatalog.ResolveDisplayName("vgc"));
        Assert.Null(GameCatalog.ResolveDisplayName(""));
    }

    [Fact]
    public void DisplayTopology_AndCapturePipeline_SupportMultiMonitorDxgiOutputIndex()
    {
        DisplayOutput[] displays =
        [
            new(0, @"\\.\DISPLAY1", "ASUS VG27AQ", 2560, 1440, 165, true),
            new(1, @"\\.\DISPLAY2", "LG UltraWide", 3440, 1440, 144, false)
        ];

        Assert.Equal(1, DisplayTopology.ClampOutputIndex(1, displays.Length));
        Assert.Equal(1, DisplayTopology.ClampOutputIndex(9, displays.Length));
        Assert.Equal(0, DisplayTopology.ClampOutputIndex(-2, displays.Length));
        Assert.Equal((3440, 1440), DisplayTopology.ResolveSize(displays, 1));
        Assert.Contains("Display 1", displays[0].FormatLabel(true));
        Assert.Contains("Primary", displays[0].FormatLabel(true));
        Assert.Contains("Ekran 2", displays[1].FormatLabel(false));

        Assert.Equal("DXGI · Output 2", DisplayTopology.SourceLabel(2));
        Assert.True(DisplayTopology.IsValidSourceLabel("DXGI · Output 2"));
        Assert.False(DisplayTopology.IsValidSourceLabel("DXGI · Output 99"));
        Assert.False(DisplayTopology.IsValidSourceLabel("Unknown"));

        var format = RecordingFormat.Resolve(RecordingQuality.High);
        var attempts = CapturePipeline.BuildAttempts(CaptureMethod.Dxgi, "0", format, (3440, 1440), dxgiOutputIndex: 1);
        Assert.NotEmpty(attempts);
        Assert.All(attempts, a => Assert.Contains("ddagrab=output_idx=1:", string.Join(' ', a.VideoInputs)));

        var diag = new ReplayDiagnostics();
        diag.CaptureStarted("DXGI · Output 1", "NVIDIA NVENC", "");
        Assert.Contains("Capture method: DXGI · Output 1", diag.BuildReport(new Version(2, 2, 0), true));
    }

    [Fact]
    public void ReplayRecorder_IsValidPng_ValidatesSignature()
    {
        var dir = MakeTempDir();
        try
        {
            var good = Path.Combine(dir, "ok.png");
            var bad = Path.Combine(dir, "bad.png");
            byte[] validBytes = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 1, 0, 0, 0, 1];
            File.WriteAllBytes(good, validBytes);
            File.WriteAllBytes(bad, "not a png file at all!!!!"u8.ToArray());

            Assert.True(ReplayRecorder.IsValidPng(good));
            Assert.False(ReplayRecorder.IsValidPng(bad));
            Assert.False(ReplayRecorder.IsValidPng(Path.Combine(dir, "missing.png")));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task AudioWaveform_ExtractAsync_HandlesMissingFileAndSimulatedPcmPipe()
    {
        var dir = MakeTempDir();
        try
        {
            // Missing file returns null cleanly without launching anything
            Assert.Null(await AudioWaveform.ExtractAsync("nonexistent-ffmpeg", Path.Combine(dir, "missing.mp4"), 32, CancellationToken.None));

            // Create a fake dummy media file and a cross-platform script/executable that writes raw s16le PCM bytes to stdout
            var dummyMedia = Path.Combine(dir, "dummy.mp4");
            File.WriteAllBytes(dummyMedia, [0, 1, 2, 3]);
            var fakeBin = Path.Combine(dir, OperatingSystem.IsWindows() ? "fake-pcm.cmd" : "fake-pcm.sh");
            if (OperatingSystem.IsWindows())
            {
                // Write valid raw bytes via powershell one-liner inside cmd wrapper so stdout receives >1000 PCM samples
                File.WriteAllText(fakeBin,
                    "@echo off\r\npowershell -NoProfile -Command \"$s=[Console]::OpenStandardOutput(); $b=New-Object byte[] 4000; for($i=1000;$i -lt 1200;$i+=2){$b[$i]=0;$b[$i+1]=120}; $s.Write($b,0,$b.Length)\"\r\n");
            }
            else
            {
                File.WriteAllText(fakeBin,
                    "#!/bin/sh\npython3 -c 'import sys; b=bytearray(4000); b[1000:1200]=b\"\\x00\\x78\"*100; sys.stdout.buffer.write(b)'\n");
                File.SetUnixFileMode(fakeBin, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            var data = await AudioWaveform.ExtractAsync(fakeBin, dummyMedia, 40, CancellationToken.None, 0, knownDurationSeconds: 1.0);
            Assert.NotNull(data);
            Assert.Equal(40, data.Peaks.Length);
            Assert.Contains(data.Peaks, p => p > 0.8f);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task ClipMerge_BoxInspectionAndValidationGuards_WorkWithoutFfmpeg()
    {
        var dir = MakeTempDir();
        try
        {
            static byte[] Box(string type, byte[] payload)
            {
                var len = 8 + payload.Length;
                var buf = new byte[len];
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)len);
                System.Text.Encoding.ASCII.GetBytes(type, buf.AsSpan(4, 4));
                payload.CopyTo(buf, 8);
                return buf;
            }

            var hdlrPayload = new byte[12];
            System.Text.Encoding.ASCII.GetBytes("soun", hdlrPayload.AsSpan(8, 4));
            var withAudioMp4 = Path.Combine(dir, "with-audio.mp4");
            File.WriteAllBytes(withAudioMp4, Box("moov", Box("trak", Box("mdia", Box("hdlr", hdlrPayload)))));
            Assert.True(ClipMerge.HasAudioTrack(withAudioMp4));

            var videPayload = new byte[12];
            System.Text.Encoding.ASCII.GetBytes("vide", videPayload.AsSpan(8, 4));
            var videoOnlyMp4 = Path.Combine(dir, "video-only.mp4");
            File.WriteAllBytes(videoOnlyMp4, Box("moov", Box("trak", Box("mdia", Box("hdlr", videPayload)))));
            Assert.False(ClipMerge.HasAudioTrack(videoOnlyMp4));
            Assert.False(ClipMerge.HasAudioTrack(Path.Combine(dir, "missing.mp4")));

            // Guard checks
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ClipMerge.MergeAsync("ffmpeg", [withAudioMp4], Path.Combine(dir, "out.mp4"), CancellationToken.None));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ClipMerge.MergeAsync("ffmpeg", Enumerable.Repeat(withAudioMp4, 13).ToArray(), Path.Combine(dir, "out.mp4"), CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() =>
                ClipMerge.MergeAsync("ffmpeg", [Path.Combine(dir, "missing1.mp4"), Path.Combine(dir, "missing2.mp4")], Path.Combine(dir, "out.mp4"), CancellationToken.None));
            await Assert.ThrowsAsync<IOException>(() =>
                ClipMerge.MergeAsync("ffmpeg", [withAudioMp4, videoOnlyMp4], Path.Combine(dir, "out.mp4"), CancellationToken.None));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task SessionRecorder_FakeStopPaths_ValidateMissingPartialAndDoubleStop()
    {
        var dir = MakeTempDir();
        try
        {
            var dest = Path.Combine(dir, "session-stop.mp4");
            await using var recorder = new SessionRecorder("fake", dest, [], [], (_, wd, _) =>
            {
                var psi = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c echo out_time_ms=1500000 & echo frame=45 & set /p _=")
                    : new ProcessStartInfo("/bin/sh", "-c \"echo out_time_ms=1500000; echo frame=45; read _\"");
                psi.WorkingDirectory = wd;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                return Process.Start(psi)!;
            });

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await recorder.WaitUntilReadyAsync(cts.Token);
            Assert.True(recorder.RecordedDuration >= TimeSpan.FromSeconds(1));
            Assert.True(recorder.Elapsed >= TimeSpan.Zero);

            // Since fake process did not create the partial MP4, StopAsync reports CaptureException cleanly
            await Assert.ThrowsAsync<CaptureException>(() => recorder.StopAsync(cts.Token));
            Assert.True(recorder.IsStopping);
            // Second StopAsync throws InvalidOperationException
            await Assert.ThrowsAsync<InvalidOperationException>(() => recorder.StopAsync(cts.Token));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task ReplayRecorder_CaptureScreenshotAsync_WorksWithSimulatedDiskAndRamPipelines()
    {
        var dir = MakeTempDir();
        try
        {
            static Process StartPngWriter(string workingDir, string targetPngPath, bool withStdin)
            {
                // Write a valid 24-byte PNG header file at targetPngPath and exit 0
                var psi = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", $"/c powershell -NoProfile -Command \"[IO.File]::WriteAllBytes('{targetPngPath.Replace("'", "''")}', [byte[]](137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,1,0,0,0,1))\"")
                    : new ProcessStartInfo("/bin/sh", $"-c \"python3 -c 'import pathlib; pathlib.Path(\\\"{targetPngPath}\\\").write_bytes(bytes([137,80,78,71,13,10,26,10,0,0,0,13,73,72,68,82,0,0,0,1,0,0,0,1]))'\"");
                psi.WorkingDirectory = workingDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = withStdin;
                psi.RedirectStandardOutput = false;
                psi.RedirectStandardError = true;
                return Process.Start(psi)!;
            }

            // Disk pipeline screenshot simulation
            var diskCache = Path.Combine(dir, "disk");
            await using (var rec = new ReplayRecorder(
                "fake", diskCache, 3, [], [],
                launch: (_, wd, args, stdout) =>
                {
                    var list = args.ToList();
                    if (!stdout)
                        return StartPngWriter(wd, list[^1], withStdin: false);

                    File.WriteAllBytes(Path.Combine(wd, "part00000000.ts"), new byte[188]);
                    var psi = OperatingSystem.IsWindows()
                        ? new ProcessStartInfo("cmd.exe", "/c echo part00000000.ts,0.000000,1.000000 & ping -n 10 127.0.0.1 >nul")
                        : new ProcessStartInfo("/bin/sh", "-c \"echo part00000000.ts,0.000000,1.000000; sleep 10\"");
                    psi.WorkingDirectory = wd;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    return Process.Start(psi)!;
                }))
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await rec.WaitUntilReadyAsync(cts.Token);
                var pngOut = Path.Combine(dir, "disk-shot.png");
                await rec.CaptureScreenshotAsync(pngOut, cts.Token);
                Assert.True(ReplayRecorder.IsValidPng(pngOut));
            }

            // RAM pipeline screenshot simulation
            var ramCache = Path.Combine(dir, "ram");
            var ramOpts = new ReplayBufferOptions(new ReplayBufferSettings(ReplayBufferMode.Ram, 256), 4, 0,
                MemoryProbe: () => new SystemMemorySnapshot(16L << 30, 8L << 30));
            var tsFile = Path.Combine(dir, "synth.ts");
            var tsBytes = BuildMinimalTwoSegmentTs();
            File.WriteAllBytes(tsFile, tsBytes);

            await using (var rec = new ReplayRecorder(
                "fake", ramCache, 3, [], [], ramOpts,
                launch: (_, wd, _, _) =>
                {
                    var psi = OperatingSystem.IsWindows()
                        ? new ProcessStartInfo("cmd.exe", $"/c type \"{tsFile}\" & ping -n 10 127.0.0.1 >nul")
                        : new ProcessStartInfo("/bin/sh", $"-c \"cat '{tsFile}'; sleep 10\"");
                    psi.WorkingDirectory = wd;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    return Process.Start(psi)!;
                },
                launchWithStdin: (_, wd, args) => StartPngWriter(wd, args.Last(), withStdin: true)))
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                await rec.WaitUntilReadyAsync(cts.Token);
                var pngOut = Path.Combine(dir, "ram-shot.png");
                await rec.CaptureScreenshotAsync(pngOut, cts.Token);
                Assert.True(ReplayRecorder.IsValidPng(pngOut));
            }
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static byte[] BuildMinimalTwoSegmentTs()
    {
        // Build 2 minimal 188-byte MPEG-TS keyframe packets (PAT + PMT + 2x video RAI keyframes 1s apart)
        using var ms = new MemoryStream();
        void WritePacket(int pid, bool pusi, bool rai, long? pts90k = null)
        {
            var pkt = new byte[188];
            pkt[0] = 0x47;
            pkt[1] = (byte)((pusi ? 0x40 : 0) | ((pid >> 8) & 0x1F));
            pkt[2] = (byte)(pid & 0xFF);
            var offset = 4;
            if (rai)
            {
                pkt[3] = 0x30; // adaptation + payload
                pkt[4] = 1;    // adaptation length
                pkt[5] = 0x40; // random access indicator
                offset = 6;
            }
            else
            {
                pkt[3] = 0x10;
            }

            if (pid == 0 && pusi)
            {
                // Minimal PAT pointing program 1 -> PMT PID 0x1000
                pkt[offset++] = 0x00; // pointer field
                pkt[offset++] = 0x00; // table_id PAT
                pkt[offset++] = 0xB0;
                pkt[offset++] = 0x0D; // section_length = 13
                pkt[offset++] = 0x00; pkt[offset++] = 0x01; // ts_id
                pkt[offset++] = 0xC1; pkt[offset++] = 0x00; pkt[offset++] = 0x00;
                pkt[offset++] = 0x00; pkt[offset++] = 0x01; // program_number 1
                pkt[offset++] = 0xF0; pkt[offset++] = 0x00; // PMT PID 0x1000
            }
            else if (pid == 0x1000 && pusi)
            {
                // Minimal PMT declaring H.264 (0x1B) on video PID 0x0100
                pkt[offset++] = 0x00; // pointer
                pkt[offset++] = 0x02; // table_id PMT
                pkt[offset++] = 0xB0;
                pkt[offset++] = 0x12; // section_length = 18
                pkt[offset++] = 0x00; pkt[offset++] = 0x01;
                pkt[offset++] = 0xC1; pkt[offset++] = 0x00; pkt[offset++] = 0x00;
                pkt[offset++] = 0xE1; pkt[offset++] = 0x00; // PCR PID 0x0100
                pkt[offset++] = 0xF0; pkt[offset++] = 0x00; // program_info_length 0
                pkt[offset++] = 0x1B; // H.264 stream_type
                pkt[offset++] = 0xE1; pkt[offset++] = 0x00; // elementary PID 0x0100
                pkt[offset++] = 0xF0; pkt[offset++] = 0x00; // ES_info_length 0
            }
            else if (pts90k is { } pts)
            {
                pkt[offset++] = 0x00; pkt[offset++] = 0x00; pkt[offset++] = 0x01; pkt[offset++] = 0xE0; // video PES
                pkt[offset++] = 0x00; pkt[offset++] = 0x00; // length
                pkt[offset++] = 0x80; pkt[offset++] = 0x80; // PTS present
                pkt[offset++] = 0x05;
                pkt[offset++] = (byte)(0x21 | (((pts >> 30) & 0x07) << 1));
                pkt[offset++] = (byte)((pts >> 22) & 0xFF);
                pkt[offset++] = (byte)(0x01 | (((pts >> 15) & 0x7F) << 1));
                pkt[offset++] = (byte)((pts >> 7) & 0xFF);
                pkt[offset++] = (byte)(0x01 | ((pts & 0x7F) << 1));
            }
            ms.Write(pkt, 0, 188);
        }

        WritePacket(0, pusi: true, rai: false);
        WritePacket(0x1000, pusi: true, rai: false);
        WritePacket(0x0100, pusi: true, rai: true, pts90k: 90_000);
        WritePacket(0, pusi: true, rai: false);
        WritePacket(0x1000, pusi: true, rai: false);
        WritePacket(0x0100, pusi: true, rai: true, pts90k: 180_000);
        return ms.ToArray();
    }

    // -------------------------------------------------------------------------
    // 9. Real-FFmpeg End-to-End Verification (runs when ffmpeg is available)
    // -------------------------------------------------------------------------

    [Fact]
    public async Task RealFfmpeg_WaveformSpikesMultiCutMergeScreenshotAndSessionWorkEndToEnd()
    {
        var ffmpeg = FindSystemFfmpeg();
        if (ffmpeg is null)
            return;

        var dir = MakeTempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var vcodec = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
            var clipA = Path.Combine(dir, "clip-a.mp4");
            var clipB = Path.Combine(dir, "clip-b.mp4");

            // Synthesize 6s clip with a loud audio burst at t=3.0..3.6s (quiet elsewhere)
            await RunFfmpegAsync(ffmpeg, [
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=6",
                "-f", "lavfi", "-i", "aevalsrc=if(between(t\\,3.0\\,3.6)\\,0.9*sin(2*PI*880*t)\\,0.03*sin(2*PI*220*t)):s=48000:d=6",
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", vcodec, "-b:v", "2M", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", clipA
            ], cts.Token);

            // Synthesize 3s clip at different resolution (320x180) without audio to verify normalized merge
            await RunFfmpegAsync(ffmpeg, [
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=3",
                "-c:v", vcodec, "-b:v", "1M", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p",
                "-movflags", "+faststart", clipB
            ], cts.Token);

            // 1. AudioWaveform extraction + Audio-Spike detection
            Assert.True(ClipMerge.HasAudioTrack(clipA));
            Assert.False(ClipMerge.HasAudioTrack(clipB));
            var waveform = await AudioWaveform.ExtractAsync(ffmpeg, clipA, 120, cts.Token, 0, 6.0);
            Assert.NotNull(waveform);
            Assert.Equal(120, waveform.Peaks.Length);
            var spikes = AudioWaveform.DetectSpikes(waveform.Peaks, 6.0, sensitivity: 2.2, minGapSeconds: 2.0);
            Assert.NotEmpty(spikes);
            Assert.Contains(spikes, t => t is >= 2.6 and <= 4.0);

            // 2. Multi-Cut Export: remove middle 2.0..4.0s from 6.0s clip -> ~4.0s output
            var multiCutOut = Path.Combine(dir, "multicut.mp4");
            await ClipExport.CreateAsync(ffmpeg, clipA, multiCutOut, 0, 6.0, discord: false,
                mixMicrophone: false, mute: false, cts.Token, encoder: vcodec,
                cuts: [new TimeSegment(2.0, 4.0)]);
            var multiCutDur = Mp4.ReadDuration(multiCutOut);
            Assert.NotNull(multiCutDur);
            Assert.InRange(multiCutDur.Value.TotalSeconds, 3.6, 4.4);

            // 3. Multi-Clip Merge: lossless same-spec AND mixed-resolution normalized
            var losslessMerge = Path.Combine(dir, "merged-lossless.mp4");
            await ClipMerge.MergeAsync(ffmpeg, [clipA, clipA], losslessMerge, cts.Token, encoders: [vcodec]);
            var losslessDur = Mp4.ReadDuration(losslessMerge);
            Assert.NotNull(losslessDur);
            Assert.InRange(losslessDur.Value.TotalSeconds, 11.4, 12.6);

            var mixedMerge = Path.Combine(dir, "merged-mixed.mp4");
            await ClipMerge.MergeAsync(ffmpeg, [clipA, clipB], mixedMerge, cts.Token, encoders: [vcodec]);
            var mixedInfo = Mp4.ReadVideoInfo(mixedMerge);
            Assert.NotNull(mixedInfo);
            Assert.Equal(640, mixedInfo.Width);
            Assert.Equal(360, mixedInfo.Height);
            Assert.InRange(mixedInfo.Duration.TotalSeconds, 8.4, 9.6);

            // 4. Instant PNG screenshot from live RAM ReplayRecorder
            var ramOpts = new ReplayBufferOptions(new ReplayBufferSettings(ReplayBufferMode.Ram, 256), 2, 1);
            await using (var recorder = new ReplayRecorder(ffmpeg, Path.Combine(dir, "ram-cache"), 3,
                ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440"],
                ["-map", "0:v:0", "-map", "1:a:0", "-c:v", vcodec, "-b:v", "1M", "-g", "30", "-bf", "0",
                 "-force_key_frames", "expr:gte(t,n_forced)", "-c:a", "aac"],
                ramOpts))
            {
                await recorder.WaitUntilReadyAsync(cts.Token);
                await Task.Delay(1800, cts.Token);
                var shot = Path.Combine(dir, "live-shot.png");
                await recorder.CaptureScreenshotAsync(shot, cts.Token);
                Assert.True(ReplayRecorder.IsValidPng(shot));
            }

            // 5. Crash-safe Full-Session Recorder
            var sessionPath = Path.Combine(dir, "full-session.mp4");
            await using (var session = new SessionRecorder(ffmpeg, sessionPath,
                ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440"],
                ["-map", "0:v:0", "-map", "1:a:0", "-c:v", vcodec, "-b:v", "1M", "-g", "30", "-bf", "0",
                 "-c:a", "aac"]))
            {
                await session.WaitUntilReadyAsync(cts.Token);
                await Task.Delay(1800, cts.Token);
                var result = await session.StopAsync(cts.Token);
                Assert.True(File.Exists(result.FilePath));
                Assert.True(result.Duration.TotalSeconds >= 1.0);
                Assert.True(result.Bytes > 1000);
            }
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static async Task RunFfmpegAsync(string ffmpeg, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new IOException("Could not start ffmpeg");
        var err = await p.StandardError.ReadToEndAsync(ct);
        await p.WaitForExitAsync(ct);
        if (p.ExitCode != 0)
            throw new IOException($"FFmpeg exited {p.ExitCode}: {err}");
    }
}
