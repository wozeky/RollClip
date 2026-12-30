using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using RollClip.Core;

namespace RollClip.Tests;

[Collection("ReplayRecorder")]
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
        static Mp4AudioTrackInfo Audio(
            string codec = "aac", uint timescale = 48000, int sr = 48000, int ch = 2,
            string cfg = "ABCD1234", bool edit = false, string? layout = "stereo") =>
            new(codec, timescale, sr, ch, cfg, edit, layout);

        static Mp4MediaProfile Profile(
            int w = 1920, int h = 1080, string vcodec = "h264", string vcfg = "11223344",
            double fps = 60, uint tbn = 15360, string pix = "yuv420p", bool edit = false,
            Mp4AudioTrackInfo[]? tracks = null) =>
            new(TimeSpan.FromSeconds(5), w, h, vcodec, vcfg, fps, tbn, pix, edit, tracks ?? [Audio()]);

        var baseProfile = Profile();
        var dualAudio = Profile(tracks: [Audio(), Audio(cfg: "MIC12345")]);

        // Matching 1-track and 2-track profiles allow lossless stream copy
        Assert.True(ClipMerge.CanStreamCopy([baseProfile, Profile()]));
        Assert.True(ClipMerge.CanStreamCopy([dualAudio, Profile(tracks: [Audio(), Audio(cfg: "MIC12345")])]));

        // Reject any stream/container mismatch
        Assert.False(ClipMerge.CanStreamCopy([baseProfile]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(w: 2560, h: 1440)]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(vcodec: "hevc")]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(vcfg: "99999999")]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(fps: 30)]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tbn: 90000)]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(pix: "yuv444p")]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(pix: "")]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(edit: true)]));
        Assert.False(ClipMerge.CanStreamCopy([dualAudio, baseProfile])); // 2 tracks vs 1 track
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [])])); // 1 track vs 0 tracks
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(codec: "opus")])]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(sr: 44100)])]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(ch: 1, layout: "mono")])]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(timescale: 44100)])]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(cfg: "DIFF0000")])]));
        Assert.False(ClipMerge.CanStreamCopy([baseProfile, Profile(tracks: [Audio(edit: true)])]));

        // FFmpeg stderr probe enrichment (multiple audio tracks, 90k tbn, pixel format with color tags)
        var probeStderr = """
            Input #0, mov,mp4,m4a,3gp,3g2,mj2, from 'sample.mp4':
              Stream #0:0[0x1](und): Video: hevc (Main 10) (hvc1 / 0x31637668), yuv420p10le(tv, bt2020nc), 3840x2160 [SAR 1:1 DAR 16:9], 32000 kb/s, 144 fps, 144 tbr, 90k tbn (default)
              Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 48000 Hz, stereo, fltp, 160 kb/s (default)
              Stream #0:2[0x3](und): Audio: opus (Opus / 0x7375704F), 48000 Hz, mono, fltp, 96 kb/s
            """;
        var enriched = ClipMerge.ApplyFfmpegProbeOutput(Profile(w: 3840, h: 2160, vcodec: "", pix: "", fps: 0, tbn: 0, tracks: []), probeStderr);
        Assert.Equal("hevc", enriched.VideoCodec);
        Assert.Equal("yuv420p10le", enriched.PixelFormat);
        Assert.Equal(144, enriched.Fps);
        Assert.Equal(90_000u, enriched.VideoTimescale);
        Assert.Equal(2, enriched.AudioTracks.Count);
        Assert.Equal("aac", enriched.AudioTracks[0].Codec);
        Assert.Equal(48000, enriched.AudioTracks[0].SampleRate);
        Assert.Equal("stereo", enriched.AudioTracks[0].ChannelLayout);
        Assert.Equal("opus", enriched.AudioTracks[1].Codec);
        Assert.Equal(1, enriched.AudioTracks[1].Channels);
        Assert.Equal("mono", enriched.AudioTracks[1].ChannelLayout);

        Assert.Equal((2560, 1440), ClipMerge.ResolveTargetDimensions([baseProfile, Profile(w: 2560, h: 1440)]));
        Assert.Equal((1920, 1080), ClipMerge.ResolveTargetDimensions([new Mp4VideoInfo(TimeSpan.FromSeconds(1), 0, 0, false, null, null)]));
        Assert.Equal(144, ClipMerge.ResolveTargetFps([Profile(fps: 60), Profile(fps: 144)]));

        // Multi-audio normalized graph: clip 0 has desktop+mic (2), clip 1 has desktop only (1) -> preserves both tracks!
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ClipMerge.BuildNormalizeFilterGraph(1920, 1080, 60, [5, 1], [5.0, 4.0]));
        var dualGraph = ClipMerge.BuildNormalizeFilterGraph(1920, 1080, 60, [2, 1], [5.0, 4.0]);
        Assert.Contains("[0:v:0]fps=60,", dualGraph);
        Assert.Contains("[0:a:0]aformat=", dualGraph);
        Assert.Contains("[0:a:1]aformat=", dualGraph);
        Assert.Contains("[1:a:0]aformat=", dualGraph);
        Assert.Contains("anullsrc=channel_layout=stereo:sample_rate=48000,atrim=0:4.000,asetpts=PTS-STARTPTS[a1_1];", dualGraph);
        Assert.Contains("[v0][a0_0][a0_1][v1][a1_0][a1_1]concat=n=2:v=1:a=2[vout][aout0][aout1]", dualGraph);

        var silentGraph = ClipMerge.BuildNormalizeFilterGraph(1280, 720, 30, [0, 0], [2.0, 3.0]);
        Assert.Contains("[0:v:0]fps=30,", silentGraph);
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

            // When Recycle Bin fails (returns false), NEVER permanently delete: restore both file and library record.
            var id2 = Guid.NewGuid();
            var mp4Two = Path.Combine(dir, "Second.mp4");
            byte[] originalBytes = [5, 6, 7, 8, 9, 10];
            File.WriteAllBytes(mp4Two, originalBytes);
            store.Add(new Clip(id2, mp4Two, "Second", DateTimeOffset.UtcNow, originalBytes.Length, TimeSpan.FromSeconds(5)));

            Assert.Equal(LocalDeleteStatus.RecycleBinFailed, store.TryDeleteLocal(id2, dir, out var deferred2, trashFile: _ => false));
            Assert.Null(deferred2);
            Assert.True(File.Exists(mp4Two));
            Assert.Equal(originalBytes, File.ReadAllBytes(mp4Two));
            Assert.NotNull(store.Find(id2));
            Assert.NotNull(new ClipStore(db).Find(id2));
            Assert.Empty(Directory.GetDirectories(dir));

            // When trash delegate throws IOException, restore both file and library record.
            Assert.Equal(LocalDeleteStatus.RecycleBinFailed, store.TryDeleteLocal(id2, dir, out _, trashFile: _ => throw new IOException("Recycle Bin disabled")));
            Assert.True(File.Exists(mp4Two));
            Assert.NotNull(store.Find(id2));
            Assert.Empty(Directory.GetDirectories(dir));

            // When trash delegate returns true but leaves staged file behind, treat as failure and restore cleanly.
            Assert.Equal(LocalDeleteStatus.RecycleBinFailed, store.TryDeleteLocal(id2, dir, out _, trashFile: _ => true));
            Assert.True(File.Exists(mp4Two));
            Assert.NotNull(store.Find(id2));
            Assert.Empty(Directory.GetDirectories(dir));

            // Simulate a competing file appearing at the original path during rollback.
            Assert.Equal(LocalDeleteStatus.RollbackIncomplete, store.TryDeleteLocal(id2, dir, out _, trashFile: _ =>
            {
                File.WriteAllBytes(mp4Two, [42]);
                return false;
            }));
            Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(mp4Two));
            var stranded = Assert.Single(Directory.GetDirectories(dir));
            Assert.Equal(originalBytes, File.ReadAllBytes(Path.Combine(stranded, Path.GetFileName(mp4Two))));
            File.Delete(mp4Two);
            store.RecoverLocalClips(dir, sessionStartedUtc: DateTime.UtcNow.AddMinutes(1));
            Assert.Equal(originalBytes, File.ReadAllBytes(mp4Two));
            // Permanent deletion happens ONLY when trashFile is explicitly null.
            Assert.Equal(LocalDeleteStatus.Deleted, store.TryDeleteLocal(id2, dir, out var deferredPerm, trashFile: null));
            Assert.Null(deferredPerm);
            Assert.False(File.Exists(mp4Two));
            Assert.Null(store.Find(id2));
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
        Assert.NotNull(ffmpeg);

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

    [Fact]
    public async Task SessionRecorder_RemuxFailureCancellationAndCrashDispose_PreserveFragmentedMp4AndReportProgress()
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

            static byte[] MakeMinimalFragmentedMp4()
            {
                var ftyp = Box("ftyp", "isom\0\0\0\x01isomiso5"u8.ToArray());
                var moov = Box("moov", new byte[64]);
                var moof = Box("moof", new byte[32]);
                var mdat = Box("mdat", new byte[256]);
                var all = new byte[ftyp.Length + moov.Length + moof.Length + mdat.Length];
                var o = 0;
                ftyp.CopyTo(all, o); o += ftyp.Length;
                moov.CopyTo(all, o); o += moov.Length;
                moof.CopyTo(all, o); o += moof.Length;
                mdat.CopyTo(all, o);
                return all;
            }

            static Process LaunchFakeSessionWriter(string wd, string partialPath, byte[] bytes)
            {
                File.WriteAllBytes(partialPath, bytes);
                var psi = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c echo out_time_us=2500000 & echo progress=continue & set /p _=")
                    : new ProcessStartInfo("/bin/sh", "-c \"echo out_time_us=2500000; echo progress=continue; read _\"");
                psi.WorkingDirectory = wd;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardInput = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                return Process.Start(psi)!;
            }

            var fragBytes = MakeMinimalFragmentedMp4();
            var stages = new List<SessionFinalizeStage>();
            var progress = new SyncProgress<SessionFinalizeProgress>(p => stages.Add(p.Stage));

            // 1. Remux failure MUST NOT delete recoverable fragmented MP4 or metadata sidecar.
            var failDest = Path.Combine(dir, "fail-remux.mp4");
            var meta = new SessionMetadata(Guid.NewGuid(), "Ranked Match", "VALORANT", SeparateMicrophone: true, DateTimeOffset.UtcNow, [1.5, 4.2]);
            string failPartial;
            await using (var rec = new SessionRecorder(
                "fake", failDest, [], [],
                (_, wd, args) => LaunchFakeSessionWriter(wd, args.Last(), fragBytes),
                metadata: meta,
                remuxAsync: (_, _, _, _, remuxProg, _) =>
                {
                    remuxProg?.Report(0.5);
                    throw new IOException("Simulated disk full during remux");
                }))
            {
                failPartial = rec.PartialPath;
                using var readyCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await rec.WaitUntilReadyAsync(readyCts.Token);

                var ex = await Assert.ThrowsAsync<SessionFinalizeException>(() => rec.StopAsync(readyCts.Token, progress));
                Assert.Equal(failPartial, ex.RecoverablePartialPath);
                Assert.Contains(SessionFinalizeStage.StoppingEncoder, stages);
                Assert.Contains(SessionFinalizeStage.Remuxing, stages);
            }

            // Even after DisposeAsync, recoverable partial + metadata remain intact on disk!
            Assert.True(File.Exists(failPartial));
            Assert.True(File.Exists(SessionRecorder.MetadataPathFor(failPartial)));
            Assert.True(SessionRecorder.IsRecoverableFragmentedMp4(failPartial));

            var discovered = SessionRecorder.FindRecoverableSessions(dir);
            var item = Assert.Single(discovered);
            Assert.Equal(failPartial, item.PartialPath);
            Assert.Equal(failDest, item.DestinationPath);
            Assert.NotNull(item.Metadata);
            Assert.Equal("Ranked Match", item.Metadata!.Name);
            Assert.Equal("VALORANT", item.Metadata.Game);
            Assert.True(item.Metadata.SeparateMicrophone);
            Assert.NotNull(item.Metadata.Bookmarks);
            Assert.Equal([1.5, 4.2], item.Metadata.Bookmarks!);

            // 2. Cancellation during remux MUST preserve recoverable partial MP4.
            var cancelDest = Path.Combine(dir, "cancel-remux.mp4");
            string cancelPartial;
            await using (var rec = new SessionRecorder(
                "fake", cancelDest, [], [],
                (_, wd, args) => LaunchFakeSessionWriter(wd, args.Last(), fragBytes),
                remuxAsync: async (_, _, _, _, _, ct) =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }))
            {
                cancelPartial = rec.PartialPath;
                using var readyCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await rec.WaitUntilReadyAsync(readyCts.Token);
                using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rec.StopAsync(cancelCts.Token));
            }
            Assert.True(File.Exists(cancelPartial));
            Assert.True(SessionRecorder.IsRecoverableFragmentedMp4(cancelPartial));

            // 3. Sudden crash / DisposeAsync without StopAsync MUST preserve recoverable partial MP4.
            var crashDest = Path.Combine(dir, "crash-dispose.mp4");
            string crashPartial;
            await using (var rec = new SessionRecorder(
                "fake", crashDest, [], [],
                (_, wd, args) => LaunchFakeSessionWriter(wd, args.Last(), fragBytes)))
            {
                crashPartial = rec.PartialPath;
                using var readyCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await rec.WaitUntilReadyAsync(readyCts.Token);
            }
            Assert.True(File.Exists(crashPartial));
            Assert.True(SessionRecorder.IsRecoverableFragmentedMp4(crashPartial));
            Assert.Equal(3, SessionRecorder.FindRecoverableSessions(dir).Count);

            // Non-recoverable truncated garbage is rejected cleanly.
            var corruptPath = Path.Combine(dir, "corrupt.mp4" + SessionRecorder.PartialExtension);
            File.WriteAllBytes(corruptPath, new byte[512]);
            Assert.False(SessionRecorder.IsRecoverableFragmentedMp4(corruptPath));
            Assert.Equal(3, SessionRecorder.FindRecoverableSessions(dir).Count);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void LiveMarkerTracker_EndTolerance_And_GamepadComboDetector_BackwardClock()
    {
        var tracker = new LiveMarkerTracker();
        var freq = Stopwatch.Frequency;
        var sessionStart = Stopwatch.GetTimestamp();
        tracker.Mark(sessionStart + (long)(10.15 * freq)); // 0.15s past 10.0s clip duration -> clamped to 10.0s
        tracker.Mark(sessionStart + (long)(12.00 * freq)); // Way past tolerance -> excluded

        var marks = tracker.ExtractForSession(sessionStart, 10.0);
        Assert.Equal([10.0], marks);

        var detector = new GamepadComboDetector(GamepadComboPreset.ViewAndMenu, holdMs: 400);
        var save = GamepadButtons.Back | GamepadButtons.Start;
        Assert.Equal(GamepadAction.None, detector.Update(save, 5000));
        // Clock jumps backward -> resets anchor without negative wrap or premature trigger
        Assert.Equal(GamepadAction.None, detector.Update(save, 4000));
        Assert.Equal(GamepadAction.None, detector.Update(save, 4350));
        Assert.Equal(GamepadAction.SaveClip, detector.Update(save, 4400));
    }

    [Fact]
    public async Task RealFfmpeg_SessionRecorder_CrashKillAndRecovery_RestoresPlayableDualAudioMp4AndMetadata()
    {
        var ffmpeg = FindSystemFfmpeg();
        Assert.NotNull(ffmpeg);

        var dir = MakeTempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            var vcodec = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
            var dest = Path.Combine(dir, "crashed-session.mp4");
            var meta = new SessionMetadata(Guid.NewGuid(), "Clutch Session", "Counter-Strike 2", SeparateMicrophone: true, DateTimeOffset.UtcNow, [0.8]);

            string partialPath;
            await using (var session = new SessionRecorder(ffmpeg, dest,
                ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30",
                 "-f", "lavfi", "-i", "sine=frequency=440",
                 "-f", "lavfi", "-i", "sine=frequency=880"],
                ["-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
                 "-c:v", vcodec, "-b:v", "1M", "-g", "15", "-bf", "0", "-pix_fmt", "yuv420p",
                 "-c:a", "aac", "-b:a", "128k", "-ar", "48000"],
                metadata: meta))
            {
                partialPath = session.PartialPath;
                await session.WaitUntilReadyAsync(cts.Token);
                var deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 10;
                while (session.RecordedDuration < TimeSpan.FromSeconds(1.8) && Stopwatch.GetTimestamp() < deadline)
                    await Task.Delay(100, cts.Token);
                await Task.Delay(400, cts.Token);
                // Simulate sudden app close / crash (DisposeAsync without StopAsync)
            }

            Assert.False(File.Exists(dest));
            Assert.True(File.Exists(partialPath));
            Assert.True(SessionRecorder.IsRecoverableFragmentedMp4(partialPath));
            Assert.True(SessionRecorder.EstimateFragmentedDurationSeconds(partialPath) >= 0.5);

            var recoverable = SessionRecorder.FindRecoverableSessions(dir);
            var found = Assert.Single(recoverable);
            Assert.Equal("Clutch Session", found.Metadata?.Name);
            Assert.True(found.Metadata?.SeparateMicrophone);

            var progressValues = new List<double>();
            var recovered = await SessionRecorder.RecoverSessionAsync(
                ffmpeg, found.PartialPath, found.DestinationPath,
                new SyncProgress<double>(v => progressValues.Add(v)), cts.Token);

            Assert.True(File.Exists(recovered.FilePath));
            Assert.True(recovered.Duration.TotalSeconds >= 1.0);
            Assert.Equal(2, Mp4.CountAudioTracks(recovered.FilePath));
            Assert.False(File.Exists(partialPath));
            Assert.False(File.Exists(SessionRecorder.MetadataPathFor(partialPath)));
            Assert.Contains(progressValues, v => v >= 1.0);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task RealFfmpeg_ClipMerge_PreservesSeparateMicrophoneAndRejectsIncompatibleStreamCopy()
    {
        var ffmpeg = FindSystemFfmpeg();
        Assert.NotNull(ffmpeg);

        var dir = MakeTempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            var vcodec = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
            var dual30A = Path.Combine(dir, "dual-30-a.mp4");
            var dual30B = Path.Combine(dir, "dual-30-b.mp4");
            var single60 = Path.Combine(dir, "single-60.mp4");
            var dual44k = Path.Combine(dir, "dual-44k.mp4");

            // Two identical 30fps clips with 2 separate audio tracks (desktop + mic)
            foreach (var target in new[] { dual30A, dual30B })
            {
                await RunFfmpegAsync(ffmpeg, [
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                    "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=2",
                    "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000:duration=2",
                    "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
                    "-c:v", vcodec, "-b:v", "1500k", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p",
                    "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", target
                ], cts.Token);
            }

            // 60fps clip with only 1 audio track (different FPS + different audio track count)
            await RunFfmpegAsync(ffmpeg, [
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=60:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=330:sample_rate=48000:duration=2",
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", vcodec, "-b:v", "1500k", "-g", "60", "-bf", "0", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-ar", "48000", "-ac", "2", "-movflags", "+faststart", single60
            ], cts.Token);

            // 30fps clip with 44.1 kHz audio (mismatched audio sample rate -> MUST reject stream copy!)
            await RunFfmpegAsync(ffmpeg, [
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=44100:duration=2",
                "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
                "-c:v", vcodec, "-b:v", "1500k", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-ar", "44100", "-ac", "2", "-movflags", "+faststart", dual44k
            ], cts.Token);

            // Verify Mp4.ReadMediaProfile extracts codec, fps, timescale, pixel format, and both audio tracks
            var profileA = Mp4.ReadMediaProfile(dual30A);
            Assert.NotNull(profileA);
            Assert.Equal("h264", profileA!.VideoCodec);
            Assert.InRange(profileA.Fps, 29.5, 30.5);
            Assert.Equal(2, profileA.AudioTracks.Count);
            Assert.Equal(48000, profileA.AudioTracks[0].SampleRate);
            Assert.Equal(48000, profileA.AudioTracks[1].SampleRate);

            // 1. Identical dual-audio clips -> lossless stream copy preserving BOTH audio tracks!
            var copyOut = Path.Combine(dir, "merged-dual-copy.mp4");
            var copyRes = await ClipMerge.MergeDetailedAsync(ffmpeg, [dual30A, dual30B], copyOut, cts.Token, encoders: [vcodec]);
            Assert.True(copyRes.UsedStreamCopy);
            Assert.Equal(2, copyRes.AudioTrackCount);
            Assert.True(copyRes.SeparateMicrophone);
            Assert.Equal(2, Mp4.CountAudioTracks(copyOut));
            Assert.InRange(Mp4.ReadDuration(copyOut)!.Value.TotalSeconds, 3.6, 4.4);

            // 2. Mixed 30fps dual-audio + 60fps single-audio -> MUST NOT stream copy, MUST preserve separate mic track & normalize FPS!
            var mixedFpsOut = Path.Combine(dir, "merged-mixed-fps-dual.mp4");
            var mixedFpsRes = await ClipMerge.MergeDetailedAsync(ffmpeg, [dual30A, single60], mixedFpsOut, cts.Token, encoders: [vcodec]);
            Assert.False(mixedFpsRes.UsedStreamCopy);
            Assert.Equal(2, mixedFpsRes.AudioTrackCount);
            Assert.True(mixedFpsRes.SeparateMicrophone);
            Assert.Equal(2, Mp4.CountAudioTracks(mixedFpsOut));
            var mixedProfile = Mp4.ReadMediaProfile(mixedFpsOut);
            Assert.NotNull(mixedProfile);
            Assert.InRange(mixedProfile!.Fps, 58.0, 62.0);
            Assert.InRange(mixedProfile.Duration.TotalSeconds, 3.6, 4.4);

            // 3. Mismatched sample rate (48kHz vs 44.1kHz) -> MUST reject stream copy and normalize cleanly while keeping 2 tracks!
            var mixedRateOut = Path.Combine(dir, "merged-mixed-sr.mp4");
            var mixedRateRes = await ClipMerge.MergeDetailedAsync(ffmpeg, [dual30A, dual44k], mixedRateOut, cts.Token, encoders: [vcodec]);
            Assert.False(mixedRateRes.UsedStreamCopy);
            Assert.Equal(2, mixedRateRes.AudioTrackCount);
            Assert.Equal(2, Mp4.CountAudioTracks(mixedRateOut));
            Assert.InRange(Mp4.ReadDuration(mixedRateOut)!.Value.TotalSeconds, 3.6, 4.4);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task RealFfmpeg_ReplayRecorder_ConcurrentScreenshotDuringFallbackFlush_Succeeds()
    {
        var ffmpeg = FindSystemFfmpeg();
        Assert.NotNull(ffmpeg);

        var dir = MakeTempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var vcodec = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
            var probeCalls = 0;
            var options = new ReplayBufferOptions(
                new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
                VideoMbps: 2,
                AudioTracks: 1,
                MemoryProbe: () =>
                {
                    var call = Interlocked.Increment(ref probeCalls);
                    var avail = call <= 2 ? 12L << 30 : 256L << 20;
                    return new SystemMemorySnapshot(16L << 30, avail);
                });

            await using var recorder = new ReplayRecorder(
                ffmpeg, Path.Combine(dir, "cache"), 4,
                ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30", "-f", "lavfi", "-i", "sine=frequency=440"],
                ["-map", "0:v:0", "-map", "1:a:0", "-c:v", vcodec, "-b:v", "1M", "-g", "30", "-bf", "0",
                 "-force_key_frames", "expr:gte(t,n_forced)", "-c:a", "aac"],
                options,
                launch: null,
                writeSegmentFile: async (path, seg, token) =>
                {
                    flushStarted.TrySetResult();
                    await releaseFlush.Task.WaitAsync(token);
                    await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
                    if (!seg.StartsWithPat && seg.PsiHeader.Length > 0)
                        await fs.WriteAsync(seg.PsiHeader, token);
                    for (var c = 0; c < seg.ChunkCount; c++)
                        await fs.WriteAsync(seg.GetChunk(c), token);
                    await fs.FlushAsync(token);
                    return fs.Length;
                });

            try
            {
                await recorder.WaitUntilReadyAsync(cts.Token);
                await flushStarted.Task.WaitAsync(cts.Token);

                // Mid-fallback flush: RAM history is still intact, so instant PNG screenshot MUST succeed!
                Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
                var shot = Path.Combine(dir, "mid-fallback.png");
                await recorder.CaptureScreenshotAsync(shot, cts.Token);
                Assert.True(ReplayRecorder.IsValidPng(shot));
            }
            finally
            {
                releaseFlush.TrySetResult();
            }
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task RealFfmpeg_AudioWaveformCancellation_And_ClipExportMissingMicTrackGuard()
    {
        var ffmpeg = FindSystemFfmpeg();
        Assert.NotNull(ffmpeg);

        var dir = MakeTempDir();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        try
        {
            var vcodec = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
            var singleTrack = Path.Combine(dir, "single-track.mp4");
            await RunFfmpegAsync(ffmpeg, [
                "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
                "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-map", "0:v:0", "-map", "1:a:0",
                "-c:v", vcodec, "-b:v", "1M", "-g", "30", "-bf", "0", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart", singleTrack
            ], cts.Token);

            // 1. Pre-cancelled AudioWaveform must throw OperationCanceledException cleanly.
            using var canceledCts = new CancellationTokenSource();
            canceledCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                AudioWaveform.ExtractAsync(ffmpeg, singleTrack, 120, canceledCts.Token));

            // 2. ClipExport with mixMicrophone=true on a 1-audio-track MP4 must fall back cleanly (single-cut & multi-cut).
            var singleOut = Path.Combine(dir, "export-single-nomic.mp4");
            await ClipExport.CreateAsync(ffmpeg, singleTrack, singleOut, 0, 3.0, discord: false,
                mixMicrophone: true, mute: false, cts.Token, encoder: vcodec);
            Assert.True(File.Exists(singleOut));
            Assert.InRange(Mp4.ReadDuration(singleOut)!.Value.TotalSeconds, 2.6, 3.4);

            var multiOut = Path.Combine(dir, "export-multicut-nomic.mp4");
            await ClipExport.CreateAsync(ffmpeg, singleTrack, multiOut, 0, 4.0, discord: false,
                mixMicrophone: true, mute: false, cts.Token, encoder: vcodec,
                cuts: [new TimeSegment(1.0, 2.0)]);
            Assert.True(File.Exists(multiOut));
            Assert.InRange(Mp4.ReadDuration(multiOut)!.Value.TotalSeconds, 2.6, 3.4);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public void Mp4_ReadMediaProfile_And_FragmentedDurationEstimation_ParseSyntheticContainersAccurately()
    {
        var dir = MakeTempDir();
        try
        {
            var mp4A = Path.Combine(dir, "profile-a.mp4");
            var mp4B = Path.Combine(dir, "profile-b.mp4");
            var mp410Bit = Path.Combine(dir, "profile-10bit.mp4");

            File.WriteAllBytes(mp4A, BuildSyntheticProfileMp4(
                width: 1920, height: 1080, fps: 60, durationSeconds: 4,
                avcProfile: 100, chroma: 1, bitDepth: 8,
                audioAvgBitrate: 128_000, includeOpusSecondTrack: true, audioPrimingMediaTime: 1024));
            File.WriteAllBytes(mp4B, BuildSyntheticProfileMp4(
                width: 1920, height: 1080, fps: 60, durationSeconds: 4,
                avcProfile: 100, chroma: 1, bitDepth: 8,
                audioAvgBitrate: 160_000, includeOpusSecondTrack: true, audioPrimingMediaTime: 1024));
            File.WriteAllBytes(mp410Bit, BuildSyntheticProfileMp4(
                width: 1920, height: 1080, fps: 60, durationSeconds: 4,
                avcProfile: 110, chroma: 1, bitDepth: 10,
                audioAvgBitrate: 128_000, includeOpusSecondTrack: false, audioPrimingMediaTime: 0));

            var profA = Mp4.ReadMediaProfile(mp4A);
            var profB = Mp4.ReadMediaProfile(mp4B);
            var prof10 = Mp4.ReadMediaProfile(mp410Bit);
            Assert.NotNull(profA);
            Assert.NotNull(profB);
            Assert.NotNull(prof10);

            Assert.Equal(1920, profA!.Width);
            Assert.Equal(1080, profA.Height);
            Assert.Equal("h264", profA.VideoCodec);
            Assert.Equal("yuv420p", profA.PixelFormat);
            Assert.InRange(profA.Fps, 59.9, 60.1);
            Assert.Equal(15360u, profA.VideoTimescale);
            Assert.False(profA.HasEditList);
            Assert.Equal(2, profA.AudioTracks.Count);
            Assert.Equal("aac", profA.AudioTracks[0].Codec);
            Assert.Equal(48000, profA.AudioTracks[0].SampleRate);
            Assert.Equal(2, profA.AudioTracks[0].Channels);
            Assert.False(profA.AudioTracks[0].HasEditList); // Standard 1024-sample AAC priming allowed
            Assert.Equal("opus", profA.AudioTracks[1].Codec);
            Assert.Equal(48000, profA.AudioTracks[1].SampleRate);
            Assert.Equal(2, profA.AudioTracks[1].Channels);

            // Different esds avgBitrate must NOT alter AudioSpecificConfig hash -> stream copy remains compatible
            Assert.Equal(profA.AudioTracks[0].ConfigHash, profB!.AudioTracks[0].ConfigHash);
            Assert.True(ClipMerge.CanStreamCopy([profA, profB]));

            // 10-bit High10 pixel format inferred from avcC extension bytes -> stream copy rejected
            Assert.Equal("yuv420p10le", prof10!.PixelFormat);
            Assert.False(ClipMerge.CanStreamCopy([profA, prof10]));

            // Fragmented MP4 duration estimation (moov + mvex/trex + moof/traf/tfhd/trun + mdat)
            var fragPath = Path.Combine(dir, "frag-sample.mp4" + SessionRecorder.PartialExtension);
            File.WriteAllBytes(fragPath, BuildSyntheticFragmentedMp4(timescale: 15360, sampleCount: 120, sampleDuration: 256)); // 120 * 256 / 15360 = 2.0s
            Assert.True(SessionRecorder.IsRecoverableFragmentedMp4(fragPath));
            Assert.InRange(SessionRecorder.EstimateFragmentedDurationSeconds(fragPath), 1.95, 2.05);
            Assert.Equal(0, SessionRecorder.EstimateFragmentedDurationSeconds(Path.Combine(dir, "missing.partial")));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task SessionRecorder_ProgressCurve_LegacyNaming_And_SimulatedRemuxRecovery()
    {
        var dir = MakeTempDir();
        try
        {
            // OverallFraction monotonic curve across stages & clamping
            Assert.Equal(0.0, new SessionFinalizeProgress(SessionFinalizeStage.StoppingEncoder, 0).OverallFraction, 3);
            Assert.Equal(0.1, new SessionFinalizeProgress(SessionFinalizeStage.StoppingEncoder, 1).OverallFraction, 3);
            Assert.Equal(0.525, new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, 0.5).OverallFraction, 3);
            Assert.Equal(0.95, new SessionFinalizeProgress(SessionFinalizeStage.Verifying, 0).OverallFraction, 3);
            Assert.Equal(1.0, new SessionFinalizeProgress(SessionFinalizeStage.Verifying, 1).OverallFraction, 3);
            Assert.Equal(0.1, new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, double.NaN).OverallFraction, 3);

            // File name recognition and collision-safe destination resolution
            Assert.True(SessionRecorder.IsSessionPartialFileName("clip.mp4.session.partial"));
            Assert.True(SessionRecorder.IsSessionPartialFileName("clip.mp4.0123456789abcdef0123456789abcdef.partial"));
            Assert.False(SessionRecorder.IsSessionPartialFileName("clip.mp4.partial")); // ReplayRecorder temp, not session
            Assert.False(SessionRecorder.IsSessionPartialFileName("clip.tmp"));

            var existingDest = Path.Combine(dir, "already.mp4");
            File.WriteAllBytes(existingDest, [1, 2, 3]);
            var resolved = SessionRecorder.ResolveRecoveredDestinationPath(existingDest + SessionRecorder.PartialExtension);
            Assert.EndsWith("already-recovered.mp4", resolved, StringComparison.OrdinalIgnoreCase);

            // Simulated FFmpeg remux script that copies a valid synthetic MP4 to the last argument and reports progress
            var templateMp4 = Path.Combine(dir, "template.mp4");
            File.WriteAllBytes(templateMp4, BuildSyntheticProfileMp4(640, 360, 30, 3, 100, 1, 8, 128_000, includeOpusSecondTrack: false, audioPrimingMediaTime: 0));
            var fakeRemuxExe = CreateFakeFfmpegScript(dir, templateMp4, probeVideoCodec: "h264", probeFps: 30, probeAudioCount: 1);

            // RecoverSessionAsync happy path: remuxes, verifies duration, moves to destination, deletes partial + sidecar
            var fragPath = Path.Combine(dir, "recover-me.mp4" + SessionRecorder.PartialExtension);
            File.WriteAllBytes(fragPath, BuildSyntheticFragmentedMp4(timescale: 15360, sampleCount: 180, sampleDuration: 256));
            AtomicJson.Write(SessionRecorder.MetadataPathFor(fragPath),
                new SessionMetadata(Guid.NewGuid(), "Recovered", "VALORANT", false, DateTimeOffset.UtcNow));

            var progressHits = new List<double>();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var recovered = await SessionRecorder.RecoverSessionAsync(
                fakeRemuxExe, fragPath, null, new SyncProgress<double>(v => progressHits.Add(v)), cts.Token);

            Assert.True(File.Exists(recovered.FilePath));
            Assert.InRange(recovered.Duration.TotalSeconds, 2.8, 3.2);
            Assert.False(File.Exists(fragPath));
            Assert.False(File.Exists(SessionRecorder.MetadataPathFor(fragPath)));
            Assert.Contains(progressHits, v => v > 0 && v < 1);
            Assert.Contains(progressHits, v => v >= 1.0);

            // StopAsync full success path with fake encoder + real RemuxFaststartAsync against fakeRemuxExe
            // A long audio stream can mask a truncated video in the movie header.
            var shortVideo = File.ReadAllBytes(templateMp4);
            var mdhd = shortVideo.AsSpan().IndexOf("mdhd"u8);
            Assert.True(mdhd > 0);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(shortVideo.AsSpan(mdhd + 20), 15360u);
            var shortVideoPath = Path.Combine(dir, "short-video.mp4");
            File.WriteAllBytes(shortVideoPath, shortVideo);
            Assert.Equal(TimeSpan.FromSeconds(1), Mp4.ReadVideoTrackDuration(shortVideoPath));
            Assert.Equal(TimeSpan.FromSeconds(3), Mp4.ReadDuration(shortVideoPath));

            // Even exit code zero and a playable short output must not consume a long raw recording.
            var damaged = Path.Combine(dir, "short.mp4" + SessionRecorder.PartialExtension);
            var raw = BuildSyntheticFragmentedMp4(15360, 720, 256);
            File.WriteAllBytes(damaged, raw);
            AtomicJson.Write(SessionRecorder.MetadataPathFor(damaged),
                new SessionMetadata(Guid.NewGuid(), "Raw", null, false, DateTimeOffset.UtcNow));
            await Assert.ThrowsAsync<CaptureException>(() =>
                SessionRecorder.RecoverSessionAsync(fakeRemuxExe, damaged, cancellationToken: cts.Token));
            Assert.Equal(raw, File.ReadAllBytes(damaged));
            Assert.True(File.Exists(SessionRecorder.MetadataPathFor(damaged)));
            var intact = BuildSyntheticFragmentedMp4(15360, 180, 256);
            File.WriteAllBytes(damaged, [.. intact, .. new byte[256]]);
            Assert.Throws<CaptureException>(() => SessionRecorder.VerifyRemux(damaged, templateMp4, 3));
            File.WriteAllBytes(damaged, intact);
            AtomicJson.Write(SessionRecorder.MetadataPathFor(damaged),
                new SessionMetadata(Guid.NewGuid(), "Mic", null, true, DateTimeOffset.UtcNow));
            Assert.Throws<CaptureException>(() => SessionRecorder.VerifyRemux(damaged, templateMp4, 3));

            var stopDest = Path.Combine(dir, "stop-ok.mp4");
            var fragData = BuildSyntheticFragmentedMp4(timescale: 15360, sampleCount: 180, sampleDuration: 256);
            var stopStages = new List<SessionFinalizeStage>();
            await using (var rec = new SessionRecorder(
                fakeRemuxExe, stopDest, [], [],
                (_, wd, args) =>
                {
                    File.WriteAllBytes(args.Last(), fragData);
                    var psi = OperatingSystem.IsWindows()
                        ? new ProcessStartInfo("cmd.exe", "/c echo out_time_us=3000000 & set /p _=")
                        : new ProcessStartInfo("/bin/sh", "-c \"echo out_time_us=3000000; read _\"");
                    psi.WorkingDirectory = wd;
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;
                    psi.RedirectStandardInput = true;
                    psi.RedirectStandardOutput = true;
                    psi.RedirectStandardError = true;
                    return Process.Start(psi)!;
                },
                metadata: new SessionMetadata(Guid.NewGuid(), "Full Ok", "CS2", false, DateTimeOffset.UtcNow)))
            {
                await rec.WaitUntilReadyAsync(cts.Token);
                var result = await rec.StopAsync(cts.Token, new SyncProgress<SessionFinalizeProgress>(p => stopStages.Add(p.Stage)));
                Assert.Equal(stopDest, result.FilePath);
                Assert.True(File.Exists(stopDest));
                Assert.False(File.Exists(rec.PartialPath));
                Assert.False(File.Exists(SessionRecorder.MetadataPathFor(rec.PartialPath)));
            }
            Assert.Contains(SessionFinalizeStage.StoppingEncoder, stopStages);
            Assert.Contains(SessionFinalizeStage.Remuxing, stopStages);
            Assert.Contains(SessionFinalizeStage.Verifying, stopStages);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task ClipMerge_SimulatedProbeAndMergeDetailedAsync_ExercisesStreamCopyAndReencodePaths()
    {
        var dir = MakeTempDir();
        try
        {
            var clipA = Path.Combine(dir, "sim-a.mp4");
            var clipB = Path.Combine(dir, "sim-b.mp4");
            var clipDiff = Path.Combine(dir, "sim-diff.mp4");
            var mergedTemplateDual = Path.Combine(dir, "merged-template-dual.mp4");

            File.WriteAllBytes(clipA, BuildSyntheticProfileMp4(1280, 720, 60, 2, 100, 1, 8, 128_000, includeOpusSecondTrack: true, audioPrimingMediaTime: 1024));
            File.WriteAllBytes(clipB, BuildSyntheticProfileMp4(1280, 720, 60, 2, 100, 1, 8, 160_000, includeOpusSecondTrack: true, audioPrimingMediaTime: 1024));
            File.WriteAllBytes(clipDiff, BuildSyntheticProfileMp4(1920, 1080, 30, 2, 100, 1, 8, 128_000, includeOpusSecondTrack: false, audioPrimingMediaTime: 0));
            File.WriteAllBytes(mergedTemplateDual, BuildSyntheticProfileMp4(1920, 1080, 60, 4, 100, 1, 8, 128_000, includeOpusSecondTrack: true, audioPrimingMediaTime: 0));

            var fakeFfmpeg = CreateFakeFfmpegScript(dir, mergedTemplateDual, probeVideoCodec: "h264", probeFps: 60, probeAudioCount: 2);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

            // Matching clips -> lossless stream copy preserving 2 audio tracks
            var copyDest = Path.Combine(dir, "sim-copy.mp4");
            var copyResult = await ClipMerge.MergeDetailedAsync(fakeFfmpeg, [clipA, clipB], copyDest, cts.Token, encoders: ["libx264"]);
            Assert.True(copyResult.UsedStreamCopy);
            Assert.Equal(2, copyResult.AudioTrackCount);
            Assert.True(copyResult.SeparateMicrophone);
            Assert.True(File.Exists(copyDest));

            // Mismatched clips -> normalized re-encode path preserving max (2) audio tracks
            var normDest = Path.Combine(dir, "sim-norm.mp4");
            var normResult = await ClipMerge.MergeDetailedAsync(fakeFfmpeg, [clipA, clipDiff], normDest, cts.Token, encoders: ["libx264"]);
            Assert.False(normResult.UsedStreamCopy);
            Assert.Equal(2, normResult.AudioTrackCount);
            Assert.True(File.Exists(normDest));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    private static string CreateFakeFfmpegScript(string dir, string templateMp4Path, string probeVideoCodec, int probeFps, int probeAudioCount)
    {
        if (OperatingSystem.IsWindows())
        {
            var script = Path.Combine(dir, $"fake-ffmpeg-{Guid.NewGuid():N}.cmd");
            var audioLines = string.Join("\r\n", Enumerable.Range(0, probeAudioCount)
                .Select(i => $"echo   Stream #0:{i + 1}[0x{i + 2}](und): Audio: aac (LC), 48000 Hz, stereo, fltp 1>&2"));
            var content = $"""
                @echo off
                setlocal
                set "last="
                set "ismerge=0"
                :loop
                if "%~1"=="" goto done
                set "last=%~1"
                if "%~1"=="-movflags" set "ismerge=1"
                shift
                goto loop
                :done
                if "%ismerge%"=="0" goto probe
                echo out_time_us=1500000
                echo out_time_ms=1500000
                copy /y "{templateMp4Path}" "%last%" >nul
                exit /b 0
                :probe
                echo Input #0, mov,mp4, from '%last%': 1>&2
                echo   Stream #0:0[0x1](und): Video: {probeVideoCodec} (High), yuv420p(tv), 1280x720, {probeFps} fps, {probeFps} tbr, 15360 tbn 1>&2
                {audioLines}
                exit /b 1
                """;
            File.WriteAllText(script, content);
            return script;
        }
        else
        {
            var script = Path.Combine(dir, $"fake-ffmpeg-{Guid.NewGuid():N}.sh");
            var audioLines = string.Join("\n", Enumerable.Range(0, probeAudioCount)
                .Select(i => $"  echo \"  Stream #0:{i + 1}[0x{i + 2}](und): Audio: aac (LC), 48000 Hz, stereo, fltp\" >&2"));
            var content = $"""
                #!/bin/sh
                ismerge=0
                last=""
                for arg in "$@"; do
                  last="$arg"
                  if [ "$arg" = "-movflags" ]; then ismerge=1; fi
                done
                if [ "$ismerge" = "0" ]; then
                  echo "Input #0, mov,mp4, from '$last':" >&2
                  echo "  Stream #0:0[0x1](und): Video: {probeVideoCodec} (High), yuv420p(tv), 1280x720, {probeFps} fps, {probeFps} tbr, 15360 tbn" >&2
                {audioLines}
                  exit 1
                fi
                echo "out_time_us=1500000"
                echo "out_time_ms=1500000"
                cp "{templateMp4Path}" "$last"
                exit 0
                """;
            File.WriteAllText(script, content);
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return script;
        }
    }

    private static byte[] MakeBox(string type, params byte[][] parts)
    {
        var payloadLen = parts.Sum(p => p.Length);
        var buf = new byte[8 + payloadLen];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(buf, (uint)buf.Length);
        System.Text.Encoding.ASCII.GetBytes(type, buf.AsSpan(4, 4));
        var offset = 8;
        foreach (var p in parts)
        {
            p.CopyTo(buf, offset);
            offset += p.Length;
        }
        return buf;
    }

    private static byte[] BuildSyntheticProfileMp4(
        int width, int height, int fps, int durationSeconds,
        byte avcProfile, byte chroma, byte bitDepth,
        uint audioAvgBitrate, bool includeOpusSecondTrack, int audioPrimingMediaTime)
    {
        var ftyp = MakeBox("ftyp", "isom\0\0\0\x01isommp41"u8.ToArray());

        var mvhd = new byte[100];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(12), 1000u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mvhd.AsSpan(16), (uint)(durationSeconds * 1000));

        // Video track
        var tkhd = new byte[84];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), 1u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(76), (uint)width << 16);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(80), (uint)height << 16);

        var mdhdV = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mdhdV.AsSpan(12), 15360u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mdhdV.AsSpan(16), (uint)(15360 * durationSeconds));

        var hdlrV = new byte[16];
        System.Text.Encoding.ASCII.GetBytes("vide", hdlrV.AsSpan(8, 4));

        // avcC box (profile + 0 SPS + 0 PPS + chroma/bitdepth extension for High profiles)
        byte[] avcCPayload = [1, avcProfile, 0, 41, 0xFF, 0xE0, 0, (byte)(0xFC | chroma), (byte)(0xF8 | (bitDepth - 8)), (byte)(0xF8 | (bitDepth - 8))];
        var avcCBox = MakeBox("avcC", avcCPayload);
        var avc1Header = new byte[78];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(avc1Header.AsSpan(24), (ushort)width);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(avc1Header.AsSpan(26), (ushort)height);
        var avc1Entry = MakeBox("avc1", avc1Header, avcCBox);
        var stsdVHead = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(stsdVHead.AsSpan(4), 1u);
        var stsdV = MakeBox("stsd", stsdVHead, avc1Entry);

        var sttsV = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sttsV.AsSpan(4), 1u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sttsV.AsSpan(8), (uint)(fps * durationSeconds));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(sttsV.AsSpan(12), (uint)(15360 / fps));

        var videoTrak = MakeBox("trak",
            MakeBox("tkhd", tkhd),
            MakeBox("mdia",
                MakeBox("mdhd", mdhdV),
                MakeBox("hdlr", hdlrV),
                MakeBox("minf", MakeBox("stbl", stsdV, MakeBox("stts", sttsV)))));

        // Audio track 1: AAC-LC with esds (including configurable avgBitrate) + optional priming elst
        var mdhdA = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mdhdA.AsSpan(12), 48000u);
        var hdlrA = new byte[16];
        System.Text.Encoding.ASCII.GetBytes("soun", hdlrA.AsSpan(8, 4));

        var esdsPayload = new byte[4 + 2 + 3 + 2 + 13 + 2 + 2];
        var ep = 4;
        esdsPayload[ep++] = 0x03;
        esdsPayload[ep++] = (byte)(esdsPayload.Length - 6);
        ep += 3; // ES_ID + flags
        esdsPayload[ep++] = 0x04; esdsPayload[ep++] = 17; // DecoderConfigDescriptor
        esdsPayload[ep++] = 0x40; // objectTypeIndication = MPEG-4 Audio
        esdsPayload[ep++] = 0x15;
        ep += 3; // bufferSizeDB
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(esdsPayload.AsSpan(ep), audioAvgBitrate); ep += 4;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(esdsPayload.AsSpan(ep), audioAvgBitrate); ep += 4;
        esdsPayload[ep++] = 0x05; esdsPayload[ep++] = 2; // DecoderSpecificInfo (AudioSpecificConfig)
        esdsPayload[ep++] = 0x11; esdsPayload[ep++] = 0x90; // AAC-LC 48kHz stereo

        var mp4aHead = new byte[28];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(mp4aHead.AsSpan(16), 2);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mp4aHead.AsSpan(24), 48000u << 16);
        var stsdAHead = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(stsdAHead.AsSpan(4), 1u);
        var stsdA = MakeBox("stsd", stsdAHead, MakeBox("mp4a", mp4aHead, MakeBox("esds", esdsPayload)));

        var audioTrakParts = new List<byte[]>
        {
            MakeBox("mdia", MakeBox("mdhd", mdhdA), MakeBox("hdlr", hdlrA), MakeBox("minf", MakeBox("stbl", stsdA)))
        };
        if (audioPrimingMediaTime > 0)
        {
            var elst = new byte[20];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(4), 1u);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(8), (uint)(durationSeconds * 1000));
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(12), (uint)audioPrimingMediaTime);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(elst.AsSpan(16), 0x00010000u);
            audioTrakParts.Insert(0, MakeBox("edts", MakeBox("elst", elst)));
        }
        var audioTrak1 = MakeBox("trak", [.. audioTrakParts]);

        var moovParts = new List<byte[]> { MakeBox("mvhd", mvhd), videoTrak, audioTrak1 };

        if (includeOpusSecondTrack)
        {
            var dOps = new byte[11];
            dOps[0] = 0; // version
            dOps[1] = 2; // output channel count = 2
            var opusHead = new byte[28];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(opusHead.AsSpan(16), 2);
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(opusHead.AsSpan(24), 48000u << 16);
            var stsdOpus = MakeBox("stsd", stsdAHead, MakeBox("Opus", opusHead, MakeBox("dOps", dOps)));
            moovParts.Add(MakeBox("trak", MakeBox("mdia", MakeBox("mdhd", mdhdA), MakeBox("hdlr", hdlrA), MakeBox("minf", MakeBox("stbl", stsdOpus)))));
        }

        var moov = MakeBox("moov", [.. moovParts]);
        var mdat = MakeBox("mdat", new byte[64]);
        var combined = new byte[ftyp.Length + moov.Length + mdat.Length];
        ftyp.CopyTo(combined, 0);
        moov.CopyTo(combined, ftyp.Length);
        mdat.CopyTo(combined, ftyp.Length + moov.Length);
        return combined;
    }

    private static byte[] BuildSyntheticFragmentedMp4(uint timescale, uint sampleCount, uint sampleDuration)
    {
        var ftyp = MakeBox("ftyp", "isom\0\0\0\x01isomiso5"u8.ToArray());

        var tkhd = new byte[84];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(12), 1u);
        var mdhd = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(mdhd.AsSpan(12), timescale);
        var hdlr = new byte[16];
        System.Text.Encoding.ASCII.GetBytes("vide", hdlr.AsSpan(8, 4));
        var trex = new byte[20];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(trex.AsSpan(4), 1u);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(trex.AsSpan(12), sampleDuration);

        var moov = MakeBox("moov",
            MakeBox("trak", MakeBox("tkhd", tkhd), MakeBox("mdia", MakeBox("mdhd", mdhd), MakeBox("hdlr", hdlr))),
            MakeBox("mvex", MakeBox("trex", trex)));

        var tfhd = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(0), 0x00000008u); // default-sample-duration-present
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(4), 1u); // track_id = 1
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(tfhd.AsSpan(8), sampleDuration);

        var trun = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(trun.AsSpan(4), sampleCount);

        var moof = MakeBox("moof", MakeBox("traf", MakeBox("tfhd", tfhd), MakeBox("trun", trun)));
        var mdat = MakeBox("mdat", new byte[256]);
        var all = new byte[ftyp.Length + moov.Length + moof.Length + mdat.Length];
        var o = 0;
        ftyp.CopyTo(all, o); o += ftyp.Length;
        moov.CopyTo(all, o); o += moov.Length;
        moof.CopyTo(all, o); o += moof.Length;
        mdat.CopyTo(all, o);
        return all;
    }

    private sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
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
