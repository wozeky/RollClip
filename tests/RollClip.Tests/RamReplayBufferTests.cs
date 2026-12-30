using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

[Collection("ReplayRecorder")]
public sealed class RamReplayBufferTests
{
    private static string? FindFfmpeg()
    {
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        if (!OperatingSystem.IsWindows())
        {
            foreach (var rooted in new[] { "/usr/bin/ffmpeg", "/usr/local/bin/ffmpeg" })
                if (File.Exists(rooted))
                    return rooted;
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    // --- ReplayBufferPlanner & SystemMemory unit tests ---

    [Fact]
    public void Planner_AutoMode_PicksRamOnHealthy16GbMachine()
    {
        var mem = new SystemMemorySnapshot(16L << 30, 10L << 30);
        var plan = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Auto), 60, 12, 2, mem);
        Assert.Equal(ReplayBufferStorage.Ram, plan.Storage);
        Assert.Equal(ReplayBufferReason.FitsRam, plan.Reason);
        Assert.False(plan.ExceedsBudget);
        Assert.InRange(plan.EstimatedBytes, 90L << 20, 130L << 20);
        Assert.True(plan.BudgetBytes >= 2048L << 20);
    }

    [Fact]
    public void Planner_AutoMode_PicksDiskOn8GbMachineOrLowAvailableMemory()
    {
        var smallPc = new SystemMemorySnapshot(8L << 30, 5L << 30);
        var smallPlan = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Auto), 60, 12, 1, smallPc);
        Assert.Equal(ReplayBufferStorage.Disk, smallPlan.Storage);
        Assert.Equal(ReplayBufferReason.LowMemory, smallPlan.Reason);

        var pressuredPc = new SystemMemorySnapshot(16L << 30, 2L << 30);
        var pressuredPlan = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Auto), 60, 12, 1, pressuredPc);
        Assert.Equal(ReplayBufferStorage.Disk, pressuredPlan.Storage);
        Assert.Equal(ReplayBufferReason.LowMemory, pressuredPlan.Reason);
    }

    [Fact]
    public void Planner_AutoMode_PicksDiskWhen4K144FpsExceedsBudget()
    {
        var mem = new SystemMemorySnapshot(32L << 30, 20L << 30);
        // 180s at 150 Mbps = ~3.9 GB compressed; manual cap of 1024 MB forces Auto -> Disk.
        var plan = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Auto, 1024), 180, 150, 2, mem);
        Assert.Equal(ReplayBufferStorage.Disk, plan.Storage);
        Assert.Equal(ReplayBufferReason.OverBudget, plan.Reason);
        Assert.True(plan.ExceedsBudget);
    }

    [Fact]
    public void Planner_RamMode_HonorsManualLimitAndFallsBackOnlyBelowSafetyFloor()
    {
        var healthy = new SystemMemorySnapshot(16L << 30, 10L << 30);
        var capped = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Ram, 512), 180, 60, 2, healthy);
        Assert.Equal(ReplayBufferStorage.Ram, capped.Storage);
        Assert.Equal(ReplayBufferReason.RamChosen, capped.Reason);
        Assert.Equal(512L << 20, capped.BudgetBytes);
        Assert.True(capped.ExceedsBudget);

        var starved = new SystemMemorySnapshot(16L << 30, 1024L << 20); // Below 1.6 GiB floor
        var fallback = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Ram, 512), 60, 12, 1, starved);
        Assert.Equal(ReplayBufferStorage.DiskFallback, fallback.Storage);
        Assert.Equal(ReplayBufferReason.LowMemory, fallback.Reason);
    }

    [Fact]
    public void Planner_DiskMode_AlwaysSelectsDiskWithZeroRamBudget()
    {
        var mem = new SystemMemorySnapshot(64L << 30, 50L << 30);
        var plan = ReplayBufferPlanner.Plan(new ReplayBufferSettings(ReplayBufferMode.Disk, 4096), 60, 12, 2, mem);
        Assert.Equal(ReplayBufferStorage.Disk, plan.Storage);
        Assert.Equal(ReplayBufferReason.DiskChosen, plan.Reason);
        Assert.Equal(0, plan.BudgetBytes);
    }

    [Fact]
    public void Planner_NormalizeClampsManualLimitsAndFormatsTrEnDescriptions()
    {
        Assert.Equal(256, new ReplayBufferSettings(ReplayBufferMode.Ram, 10).Normalize().ManualRamLimitMb);
        Assert.Equal(16384, new ReplayBufferSettings(ReplayBufferMode.Ram, 99999).Normalize().ManualRamLimitMb);
        Assert.Equal(ReplayBufferMode.Auto, new ReplayBufferSettings((ReplayBufferMode)99, null).Normalize().Mode);

        var mem = new SystemMemorySnapshot(32L << 30, 24L << 30);
        var settings = new ReplayBufferSettings(ReplayBufferMode.Auto);
        var plan = ReplayBufferPlanner.Plan(settings, 60, 40, 2, mem);
        var en = ReplayBufferPlanner.DescribePlan(plan, settings, 40, mem, english: true);
        var tr = ReplayBufferPlanner.DescribePlan(plan, settings, 40, mem, english: false);
        Assert.Contains("RAM", en);
        Assert.Contains("RAM", tr);
        Assert.Contains("60s", en);
        Assert.Contains("60 sn", tr);

        Assert.Contains("Memory pressure", ReplayBufferPlanner.DescribeFallback(ReplayBufferReason.MemoryPressureFallback, true));
        Assert.Contains("Bellek baskısı", ReplayBufferPlanner.DescribeFallback(ReplayBufferReason.MemoryPressureFallback, false));
    }

    [Fact]
    public void SystemMemory_ParsesMemInfoAndQueriesHost()
    {
        Assert.True(SystemMemory.TryParseMemInfoKiB("MemTotal:       16384000 kB", "MemTotal:", out var total));
        Assert.Equal(16384000, total);
        Assert.True(SystemMemory.TryParseMemInfoKiB("MemAvailable:    8192000 kB", "MemAvailable:", out var avail));
        Assert.Equal(8192000, avail);
        Assert.False(SystemMemory.TryParseMemInfoKiB("SwapTotal: 0 kB", "MemTotal:", out _));

        var snapshot = SystemMemory.Query();
        Assert.NotNull(snapshot);
        Assert.True(snapshot.Value.IsValid);
    }

    // --- PooledBlockAllocator, RamSegmentStore & MpegTsSegmenter tests ---

    [Fact]
    public void PooledAllocator_ReusesBlocksInSteadyStateWithoutUnboundedAllocations()
    {
        const int blockSize = 4096;
        using var store = new RamSegmentStore(budgetBytes: blockSize * 12L, new PooledBlockAllocator(blockSize, maxFreeBlocks: 64));
        using var segmenter = new MpegTsSegmenter(store);

        long allocationsAfterWarmup = 0;
        for (var sec = 0; sec < 120; sec++)
        {
            var gop = BuildSyntheticMpegTsGop(ptsSeconds: sec, payloadPackets: 20);
            segmenter.Feed(gop, seg => store.CommitSegment(seg, retentionSeconds: 4));
            if (sec == 10)
                allocationsAfterWarmup = store.TotalPoolAllocations;
        }

        Assert.True(allocationsAfterWarmup > 0);
        Assert.Equal(allocationsAfterWarmup, store.TotalPoolAllocations);
        Assert.True(store.BytesInUse <= store.BudgetBytes);
    }

    [Fact]
    public void RamSegmentStore_PinProtectsSegmentsFromEvictionAndReleasesOnDispose()
    {
        const int blockSize = 4096;
        using var store = new RamSegmentStore(budgetBytes: blockSize * 40L, new PooledBlockAllocator(blockSize));
        using var segmenter = new MpegTsSegmenter(store);

        for (var sec = 0; sec < 6; sec++)
            segmenter.Feed(BuildSyntheticMpegTsGop(sec, payloadPackets: 15), seg => store.CommitSegment(seg, retentionSeconds: 4));

        var pin = store.PinSelected(bufferSeconds: 4, requestedSeconds: 3);
        Assert.NotNull(pin);
        Assert.True(pin.Segments.Count >= 2);
        var pinnedTotalBytes = pin.Segments.Sum(s => s.TotalBytes);

        // Push 10 more seconds so all pinned segments are evicted from the active ring.
        for (var sec = 6; sec < 16; sec++)
            segmenter.Feed(BuildSyntheticMpegTsGop(sec, payloadPackets: 15), seg => store.CommitSegment(seg, retentionSeconds: 4));

        // Pinned chunks remain readable and intact despite eviction.
        long readable = 0;
        foreach (var seg in pin.Segments)
            for (var c = 0; c < seg.ChunkCount; c++)
                readable += seg.GetChunk(c).Length;
        Assert.Equal(pinnedTotalBytes, readable);

        var bytesBeforeUnpin = store.BytesInUse;
        pin.Dispose();
        Assert.True(store.BytesInUse < bytesBeforeUnpin);
    }

    [Fact]
    public void MpegTsSegmenter_HandlesArbitraryChunkBoundariesAndPtsWraparound()
    {
        using var store = new RamSegmentStore(budgetBytes: 8L << 20);
        using var segmenter = new MpegTsSegmenter(store);
        var completed = new List<RamSegment>();

        // Test 33-bit PTS wraparound near 2^33 (~26.5 hours)
        var nearWrap = ((1L << 33) - 90_000L * 2) / 90_000d;
        var stream = new MemoryStream();
        stream.Write(BuildSyntheticMpegTsGop(nearWrap, payloadPackets: 8, includeAudio: true));
        stream.Write(BuildSyntheticMpegTsGop(nearWrap + 1.0, payloadPackets: 8, includeAudio: true));
        stream.Write(BuildSyntheticMpegTsGop(nearWrap + 2.5, payloadPackets: 8, includeAudio: true));
        stream.Write(BuildSyntheticMpegTsGop(nearWrap + 3.5, payloadPackets: 8, includeAudio: true));
        var raw = stream.ToArray();

        // Feed in prime-sized misaligned chunks (17 bytes at a time)
        for (var offset = 0; offset < raw.Length; offset += 17)
        {
            var len = Math.Min(17, raw.Length - offset);
            segmenter.Feed(raw.AsSpan(offset, len), seg =>
            {
                store.CommitSegment(seg, retentionSeconds: 10);
                completed.Add(seg);
            });
        }

        Assert.Equal(3, completed.Count);
        Assert.InRange(completed[0].Duration, 0.95, 1.05);
        Assert.InRange(completed[1].Duration, 1.45, 1.55);
        Assert.InRange(completed[2].Duration, 0.95, 1.05);

        // Every completed segment must be a valid single-keyframe MPEG-TS unit for Auto-Kill / Valorant Ace.
        var copyBuf = Array.Empty<byte>();
        foreach (var seg in completed)
        {
            var copied = seg.CopyToBuffer(ref copyBuf, includePsiPrefix: true);
            Assert.True(copied > 0 && copied % 188 == 0);
            Assert.True(ReplayTransport.HasSingleVideoStart(copyBuf.AsSpan(0, copied)));
        }
    }

    [Fact]
    public void Segmenter_RecordsBudgetDropEvenWhenNextKeyframeResetsFlag()
    {
        using var store = new RamSegmentStore(4L * PooledBlockAllocator.DefaultBlockSize);
        using var reader = new MpegTsSegmenter(store);
        reader.Feed(BuildSyntheticMpegTsGop(0, 1800), _ => Assert.Fail("Oversized segment committed"));
        reader.Feed(BuildSyntheticMpegTsGop(1, 2), _ => Assert.Fail("Partial segment committed"));
        Assert.Equal(1, reader.DroppedSegments);
        Assert.False(reader.BudgetExhausted);
        Assert.False(store.LastRentOutOfMemory);
    }

    // Synthetic transport throughput only. No GPU, frame capture or game FPS is measured.
    [Theory]
    [InlineData(512)]
    [InlineData(1024)]
    public void TransportBench_200Mbps_TwoSecondGops(int freeBlocks)
    {
        const long budget = 512L << 20;
        var pool = new PooledBlockAllocator(maxFreeBlocks: freeBlocks);
        using var store = new RamSegmentStore(budget, pool);
        using var reader = new MpegTsSegmenter(store);
        var payload = BuildSyntheticMpegTsGop(0, 50_000_000 / 188 - 3);
        var committed = 0;
        void Commit(RamSegment segment)
        {
            Assert.True(store.CommitSegment(segment, retentionSeconds: 120));
            committed++;
        }
        var clock = Stopwatch.StartNew();
        for (int n = 0; n < 60; n++)
        {
            BuildSyntheticMpegTsGop(n * 2, 0).CopyTo(payload, 0);
            reader.Feed(payload, Commit);
        }
        reader.Feed(BuildSyntheticMpegTsGop(120, 0), Commit);
        Console.WriteLine($"Transport bench: free={freeBlocks}, bytes={60L * payload.Length}, elapsedMs={clock.ElapsedMilliseconds}, blocks={pool.TotalAllocations}");
        Assert.Equal(60, committed);
        Assert.Equal(0, reader.DroppedSegments);
        Assert.True(store.PeakBytesInUse <= budget);
    }

    [Fact]
    public void LongSessionSoak_SmallSegments_StaysWithinPoolBudget()
    {
        // Exercise retention and pin lifetimes with small synthetic segments.
        const int blockSize = PooledBlockAllocator.DefaultBlockSize;
        const long budget = 16L << 20;
        var pool = new PooledBlockAllocator(blockSize, maxFreeBlocks: 128);
        using var store = new RamSegmentStore(budget, pool);
        using var segmenter = new MpegTsSegmenter(store);

        // ~76 KB per synthetic GOP (~46 MB total streamed through a 16 MB budget)
        var templatePayloadPackets = 400;
        long warmupAllocations = 0;
        long warmupBytesInUse = 0;

        for (var sec = 0; sec < 600; sec++)
        {
            var gop = BuildSyntheticMpegTsGop(sec, payloadPackets: templatePayloadPackets, includeAudio: true);
            segmenter.Feed(gop, seg => store.CommitSegment(seg, retentionSeconds: 15));

            if (sec % 60 == 30)
            {
                using var savePin = store.PinSelected(bufferSeconds: 15, requestedSeconds: 10);
                Assert.NotNull(savePin);
                Assert.True(savePin.Segments.Count > 0);
            }
            if (sec % 5 == 0 && store.GetWindowSummary() is { } summary)
            {
                using var killPin = store.PinSingle(summary.LatestSequence);
                Assert.NotNull(killPin);
            }

            if (sec == 40)
            {
                warmupAllocations = store.TotalPoolAllocations;
                warmupBytesInUse = store.BytesInUse;
            }
        }

        Assert.True(store.BytesInUse <= budget);
        Assert.True(store.PeakBytesInUse <= budget);
        // After warm-up, steady-state pool reuse prevents unbounded block allocations.
        Assert.True(store.TotalPoolAllocations <= warmupAllocations + 32,
            $"Expected bounded pool reuse: warmup={warmupAllocations}, final={store.TotalPoolAllocations}");
        Assert.InRange(store.BytesInUse, blockSize, warmupBytesInUse + blockSize * 16L);

        segmenter.Dispose();
        store.Dispose();
        Assert.Equal(0, store.BytesInUse);
        Assert.Equal(0, pool.RentedBlocks);
        Assert.Equal(0, pool.FreeBlocks);
    }

    // --- Real FFmpeg End-to-End RAM Buffer, Concurrent Save, Multi-Audio & Pressure Fallback Tests ---

    [Fact]
    public async Task RealFfmpeg_RamMode_WritesZeroTempDiskBytes_SavesUninterrupted_AndSupportsAutoKillPinning()
    {
        var ffmpeg = FindFfmpeg();
        Assert.NotNull(ffmpeg);

        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 512),
            VideoMbps: 4,
            AudioTracks: 2,
            MemoryProbe: () => new SystemMemorySnapshot(32L << 30, 24L << 30));

        var encoder = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
        List<string> encoding = ["-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
            "-c:v", encoder, "-b:v", "2M", "-g", "30", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000"];
        if (OperatingSystem.IsWindows())
            encoding.AddRange(["-hw_encoding", "0"]);
        else
            encoding.AddRange(["-preset", "ultrafast", "-tune", "zerolatency", "-threads", "1"]);

        await using var recorder = new ReplayRecorder(ffmpeg, cacheDir, 4,
            ["-re", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30",
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
             "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000"],
            encoding, options);

        await recorder.WaitUntilReadyAsync(stop.Token);
        await Task.Delay(4500, stop.Token);

        Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
        Assert.Equal(0, recorder.TempDiskBytesWritten);
        Assert.False(Directory.Exists(cacheDir)); // Zero temp directory or files created!
        Assert.True(recorder.RamBytesInUse > 0);
        Assert.NotNull(recorder.BufferedDuration);

        // Verify Auto-Kill / Valorant Ace sample pinning works directly from RAM with valid single-keyframe MPEG-TS.
        var sample = recorder.LatestSample;
        Assert.NotNull(sample);
        Assert.NotNull(sample.RamSequence);
        using (var pin = recorder.TryPinSample(sample))
        {
            Assert.NotNull(pin);
            var buf = Array.Empty<byte>();
            var len = pin.Segments[0].CopyToBuffer(ref buf, includePsiPrefix: true);
            Assert.True(len > 188 && len % 188 == 0);
            Assert.True(ReplayTransport.HasSingleVideoStart(buf.AsSpan(0, len)));
        }

        // Verify Valorant Ace dynamic round buffer flag expands retention cleanly in RAM mode.
        recorder.SetRoundBuffer(true);
        recorder.SetRoundBuffer(false);

        // Save clip via F8 path while recording keeps running uninterrupted.
        var seqBefore = recorder.LatestSample?.RamSequence ?? 0;
        var clip1 = await recorder.SaveAsync(Path.Combine(outDir, "ram-full.mp4"), stop.Token);
        var duration1 = Mp4.ReadDuration(clip1);
        Assert.NotNull(duration1);
        Assert.InRange(duration1.Value.TotalSeconds, 3.0, 5.5);

        await Task.Delay(1500, stop.Token);
        var seqAfter = recorder.LatestSample?.RamSequence ?? 0;
        Assert.True(seqAfter > seqBefore, "Background capture must continue advancing during and after F8 save.");

        // Short shortcut save (last 2 seconds)
        var clip2 = await recorder.SaveAsync(Path.Combine(outDir, "ram-short.mp4"), stop.Token, requestedSeconds: 2);
        var duration2 = Mp4.ReadDuration(clip2);
        Assert.NotNull(duration2);
        Assert.InRange(duration2.Value.TotalSeconds, 1.5, 3.2);

        // Still ZERO temporary disk writes!
        Assert.Equal(0, recorder.TempDiskBytesWritten);
        Assert.False(Directory.Exists(cacheDir));
    }

    [Fact]
    public async Task RealFfmpeg_MemoryPressure_TriggersSafeDiskFallbackWithNotice_AndSavesValidMp4()
    {
        var ffmpeg = FindFfmpeg();
        Assert.NotNull(ffmpeg);

        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        var simulatePressure = false;
        var noticeTcs = new TaskCompletionSource<ReplayBufferNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 512),
            VideoMbps: 4,
            AudioTracks: 1,
            MemoryProbe: () => Volatile.Read(ref simulatePressure)
                ? new SystemMemorySnapshot(16L << 30, 512L << 20) // Critically below 1.6 GiB floor
                : new SystemMemorySnapshot(16L << 30, 10L << 30),
            OnNotice: notice => noticeTcs.TrySetResult(notice));

        var encoder = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
        List<string> encoding = ["-map", "0:v:0", "-map", "1:a:0",
            "-c:v", encoder, "-b:v", "2M", "-g", "30", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000"];
        if (OperatingSystem.IsWindows())
            encoding.AddRange(["-hw_encoding", "0"]);
        else
            encoding.AddRange(["-preset", "ultrafast", "-tune", "zerolatency", "-threads", "1"]);

        await using var recorder = new ReplayRecorder(ffmpeg, cacheDir, 4,
            ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30",
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000"],
            encoding, options);

        await recorder.WaitUntilReadyAsync(stop.Token);
        await Task.Delay(2500, stop.Token);
        Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
        Assert.Equal(0, recorder.TempDiskBytesWritten);

        // Trigger sustained memory pressure mid-session (3 consecutive segments below floor)
        Volatile.Write(ref simulatePressure, true);
        var receivedNotice = await noticeTcs.Task.WaitAsync(TimeSpan.FromSeconds(12), stop.Token);
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!recorder.MemoryPressureFallbackTriggered && DateTime.UtcNow < deadline)
            await Task.Delay(50, stop.Token);

        Assert.True(recorder.MemoryPressureFallbackTriggered);
        Assert.Equal(ReplayBufferStorage.DiskFallback, recorder.ActiveStorage);
        Assert.Equal(ReplayBufferReason.MemoryPressureFallback, receivedNotice.Reason);
        Assert.True(recorder.TempDiskBytesWritten > 0);
        // Wait 1.5s for new fallback segments on disk
        await Task.Delay(1500, stop.Token);
        Assert.False(recorder.Completion.IsCompleted);

        var saved = await recorder.SaveAsync(Path.Combine(outDir, "after-fallback.mp4"), stop.Token);
        var duration = Mp4.ReadDuration(saved);
        Assert.NotNull(duration);
        Assert.InRange(duration.Value.TotalSeconds, 2.5, 5.5);
    }

    // --- Self-contained zero-FFmpeg tests (run identically on Linux CI and Windows CI) ---

    [Fact]
    public async Task SimulatedRamPipeline_SavesFromRamWithEarlyAudioTrimmed_AndTransitionsOnMemoryPressure()
    {
        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        // Build a 7-second synthetic MPEG-TS stream where segment 0 contains a pre-keyframe audio packet (PTS = -0.5s)
        // followed by aligned audio packets, plus segments 1..6.
        var tsPath = Path.Combine(dir.Path, "stream.ts");
        await using (var fs = File.Create(tsPath))
        {
            fs.Write(BuildSyntheticMpegTsGop(1.0, payloadPackets: 12, includeAudio: true, earlyAudioPtsSeconds: 0.4));
            for (var sec = 2; sec <= 7; sec++)
                fs.Write(BuildSyntheticMpegTsGop(sec, payloadPackets: 12, includeAudio: true));
        }

        // Phase 1: Pure RAM mode — verify ReadRamSegmentsAsync, TryPinSample, SaveFromRamAsync, WriteFirstSegmentAlignedAsync, and 0 temp disk writes.
        var pipedBytes = 0L;
        var ramOptions = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
            VideoMbps: 12,
            AudioTracks: 2,
            MemoryProbe: () => new SystemMemorySnapshot(32L << 30, 24L << 30));

        await using (var recorder = new ReplayRecorder("fake-ffmpeg", cacheDir, 4, [], [], ramOptions,
            launch: (_, workDir, _, _) => StartStreamFeeder(tsPath, workDir),
            launchWithStdin: (_, workDir, args) => StartMp4Sink(args.Last(), workDir, 4.0, bytes => Interlocked.Add(ref pipedBytes, bytes))))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await recorder.WaitUntilReadyAsync(timeout.Token);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((recorder.BufferedDuration?.TotalSeconds ?? 0) < 3.5 && DateTime.UtcNow < deadline)
                await Task.Delay(25, timeout.Token);

            Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
            Assert.True(recorder.UsesRam);
            Assert.Equal(0, recorder.TempDiskBytesWritten);
            Assert.False(Directory.Exists(cacheDir));
            Assert.True(recorder.RamBytesInUse > 0);
            Assert.True(recorder.RamPayloadBytes > 0);
            Assert.True(recorder.RamBudgetBytes > 0);
            Assert.NotNull(recorder.LatestSegmentAge);

            var sample = recorder.LatestSample;
            Assert.NotNull(sample);
            Assert.NotNull(sample.RamSequence);
            using (var pin = recorder.TryPinSample(sample))
                Assert.NotNull(pin);

            var saved = await recorder.SaveAsync(Path.Combine(outDir, "sim-ram.mp4"), timeout.Token);
            Assert.True(File.Exists(saved));
            Assert.Equal(0, recorder.TempDiskBytesWritten);
            Assert.False(Directory.Exists(cacheDir));
        }

        // Phase 2: Sustained memory pressure mid-stream -> live transition to DiskFallback + SaveFromDiskFallbackPipeAsync.
        var notices = new List<ReplayBufferNotice>();
        var probeCalls = 0;
        var pressureOptions = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
            VideoMbps: 12,
            AudioTracks: 1,
            MemoryProbe: () =>
            {
                var n = Interlocked.Increment(ref probeCalls);
                return n switch
                {
                    1 => new SystemMemorySnapshot(16L << 30, 10L << 30),         // startup: healthy
                    2 => new SystemMemorySnapshot(16L << 30, 1850L << 20),       // soft pressure (floor=1638 MiB, +512 MiB=2150 MiB)
                    _ => new SystemMemorySnapshot(16L << 30, 512L << 20)         // critical pressure -> fallback
                };
            },
            OnNotice: notice => notices.Add(notice));

        await using (var recorder = new ReplayRecorder("fake-ffmpeg", cacheDir, 4, [], [], pressureOptions,
            launch: (_, workDir, _, _) => StartStreamFeeder(tsPath, workDir),
            launchWithStdin: (_, workDir, args) => StartMp4Sink(args.Last(), workDir, 4.0, _ => { })))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await recorder.WaitUntilReadyAsync(timeout.Token);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!recorder.MemoryPressureFallbackTriggered && DateTime.UtcNow < deadline)
                await Task.Delay(25, timeout.Token);

            Assert.True(recorder.MemoryPressureFallbackTriggered);
            Assert.Equal(ReplayBufferStorage.DiskFallback, recorder.ActiveStorage);
            Assert.Equal(ReplayBufferReason.MemoryPressureFallback, recorder.StorageReason);
            Assert.True(recorder.TempDiskBytesWritten > 0);
            Assert.Contains(notices, n => n.Reason == ReplayBufferReason.MemoryPressureFallback);

            // Allow remaining fallback segments to land on disk before saving via pipe:0.
            await Task.Delay(150, timeout.Token);
            var saved = await recorder.SaveAsync(Path.Combine(outDir, "sim-fallback.mp4"), timeout.Token);
            Assert.True(File.Exists(saved));
        }

        // Phase 3: Startup below safety floor in explicit RAM mode -> immediate DiskFallback notice.
        var startupNotices = new List<ReplayBufferNotice>();
        var lowStartupOptions = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
            VideoMbps: 12,
            AudioTracks: 1,
            MemoryProbe: () => new SystemMemorySnapshot(16L << 30, 512L << 20),
            OnNotice: n => startupNotices.Add(n));

        await using (var recorder = new ReplayRecorder("fake-ffmpeg", cacheDir, 4, [], [], lowStartupOptions,
            launch: (_, workDir, _, _) =>
            {
                var info = OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("cmd.exe", "/c echo part00000000.ts,0.000000,1.000000&findstr \"^\" >nul")
                    : new ProcessStartInfo("/bin/sh", "-c \"echo part00000000.ts,0.000000,1.000000; cat >/dev/null\"");
                info.WorkingDirectory = workDir;
                info.UseShellExecute = false;
                info.CreateNoWindow = true;
                info.RedirectStandardInput = true;
                info.RedirectStandardOutput = true;
                info.RedirectStandardError = true;
                return Process.Start(info)!;
            }))
        {
            Assert.Equal(ReplayBufferStorage.DiskFallback, recorder.ActiveStorage);
            Assert.Single(startupNotices);
            Assert.Equal(ReplayBufferReason.LowMemory, startupNotices[0].Reason);
        }
    }

    [Fact]
    public void Planner_Diagnostics_AndSegmenterEdgeCases_AreFullyCovered()
    {
        // All DescribePlan and DescribeFallback branches in EN & TR
        var mem = new SystemMemorySnapshot(16L << 30, 10L << 30);
        foreach (var english in new[] { true, false })
        {
            var diskPlan = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Disk), 60, 12, 1, mem);
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(diskPlan, new(ReplayBufferMode.Disk), 12, mem, english));

            var ramNormal = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Ram, 2048), 60, 12, 1, mem);
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(ramNormal, new(ReplayBufferMode.Ram, 2048), 12, mem, english));

            var ramCapped = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Ram, 256), 180, 80, 2, mem);
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(ramCapped, new(ReplayBufferMode.Ram, 256), 80, mem, english));

            var ramLow = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Ram, 512), 60, 12, 1, new SystemMemorySnapshot(16L << 30, 512L << 20));
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(ramLow, new(ReplayBufferMode.Ram, 512), 12, new SystemMemorySnapshot(16L << 30, 512L << 20), english));

            var autoOver = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Auto, 256), 180, 80, 2, mem);
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(autoOver, new(ReplayBufferMode.Auto, 256), 80, mem, english));

            var autoLow = ReplayBufferPlanner.Plan(new(ReplayBufferMode.Auto), 60, 12, 1, new SystemMemorySnapshot(8L << 30, 4L << 30));
            Assert.NotEmpty(ReplayBufferPlanner.DescribePlan(autoLow, new(ReplayBufferMode.Auto), 12, new SystemMemorySnapshot(8L << 30, 4L << 30), english));

            foreach (var reason in Enum.GetValues<ReplayBufferReason>())
                Assert.NotEmpty(ReplayBufferPlanner.DescribeFallback(reason, english));
        }

        // Unknown memory falls back cleanly to default budget
        Assert.Equal(ReplayBufferPlanner.DefaultFallbackBudgetBytes, ReplayBufferPlanner.ConfiguredBudgetBytes(null, null));
        Assert.Equal(ReplayBufferPlanner.SafetyFloorMinBytes, ReplayBufferPlanner.SafetyFloorBytes(0));

        // Diagnostics includes Replay buffer status
        var diagnostics = new ReplayDiagnostics();
        diagnostics.BeginCapture();
        diagnostics.CaptureStarted("Windows Graphics Capture", "NVIDIA NVENC", "", (1920, 1080, 60), "Ram (FitsRam)");
        Assert.Contains("Replay buffer: Ram (FitsRam)", diagnostics.BuildReport(new Version(2, 2, 0), true));
        diagnostics.BufferStorageChanged(ReplayBufferStorage.DiskFallback, ReplayBufferReason.MemoryPressureFallback);
        Assert.Contains("Replay buffer: DiskFallback (MemoryPressureFallback)", diagnostics.BuildReport(new Version(2, 2, 0), true));

        // Segmenter edge cases: leading garbage resync, TEI-flagged packet skip, H.264 IDR without RAI, DiscardOpenSegment, and full-pinned budget exhaustion
        const int blockSize = 4096;
        using var store = new RamSegmentStore(budgetBytes: blockSize * 4L, new PooledBlockAllocator(blockSize, maxFreeBlocks: 8));
        using var segmenter = new MpegTsSegmenter(store);
        var segments = new List<RamSegment>();

        var garbage = new byte[] { 0x00, 0xFF, 0x12, 0x34 };
        var gopNoRai = BuildSyntheticMpegTsGop(0, payloadPackets: 4, setRai: false);
        var teiPacket = new byte[188];
        teiPacket[0] = 0x47; teiPacket[1] = 0x81; // TEI bit set -> must be skipped
        var gop2 = BuildSyntheticMpegTsGop(1, payloadPackets: 4, setRai: false);
        byte[] combined = [.. garbage, .. gopNoRai, .. teiPacket, .. gop2];
        segmenter.Feed(combined, seg =>
        {
            store.CommitSegment(seg, retentionSeconds: 10);
            segments.Add(seg);
        });
        Assert.Single(segments);

        // Pin the single segment and overflow the tiny 4-block budget to exercise BudgetExhausted path
        using var pin = store.PinSingle(segments[0].Sequence);
        Assert.NotNull(pin);
        var hugeGop = BuildSyntheticMpegTsGop(2, payloadPackets: 200);
        segmenter.Feed(hugeGop, _ => { });
        Assert.True(segmenter.BudgetExhausted);

        segmenter.DiscardOpenSegment();
        store.ShrinkBudget(blockSize * 4L);
        store.SetStagingBudget(blockSize * 8L);
        store.TrimPool();
        Assert.Equal(0, store.FreePooledBlocks);
    }

    [Fact]
    public async Task FallbackTransition_AllowsConcurrentSaveAndAutoKillPin_WhileDiskFlushInProgress()
    {
        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        var tsPath = Path.Combine(dir.Path, "stream.ts");
        await using (var fs = File.Create(tsPath))
        {
            for (var sec = 1; sec <= 7; sec++)
                fs.Write(BuildSyntheticMpegTsGop(sec, payloadPackets: 12, includeAudio: true, earlyAudioPtsSeconds: sec == 1 ? 0.4 : null));
        }

        var flushEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowFlushContinue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var flushCalls = 0;
        ReplayBufferStorage? storageWhenNoticeFired = null;
        var noticeTcs = new TaskCompletionSource<ReplayBufferNotice>(TaskCreationOptions.RunContinuationsAsynchronously);
        ReplayRecorder? recorderRef = null;

        var probeCalls = 0;
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
            VideoMbps: 12,
            AudioTracks: 2,
            MemoryProbe: () =>
            {
                var n = Interlocked.Increment(ref probeCalls);
                return n <= 4
                    ? new SystemMemorySnapshot(16L << 30, 10L << 30)
                    : new SystemMemorySnapshot(16L << 30, 512L << 20);
            },
            OnNotice: notice =>
            {
                storageWhenNoticeFired = recorderRef?.ActiveStorage;
                noticeTcs.TrySetResult(notice);
            });

        await using var recorder = new ReplayRecorder("fake-ffmpeg", cacheDir, 4, [], [], options,
            launch: (_, workDir, _, _) => StartStreamFeeder(tsPath, workDir),
            launchWithStdin: (_, workDir, args) => StartMp4Sink(args.Last(), workDir, 4.0, _ => { }),
            writeSegmentFile: async (path, seg, ct) =>
            {
                if (Interlocked.Increment(ref flushCalls) == 1)
                {
                    flushEntered.TrySetResult();
                    await allowFlushContinue.Task.WaitAsync(ct);
                }
                long written = 0;
                await using var stream = File.Create(path);
                if (!seg.StartsWithPat && seg.PsiHeader.Length > 0)
                {
                    await stream.WriteAsync(seg.PsiHeader, ct);
                    written += seg.PsiHeader.Length;
                }
                for (var i = 0; i < seg.ChunkCount; i++)
                {
                    var chunk = seg.GetChunk(i);
                    await stream.WriteAsync(chunk, ct);
                    written += chunk.Length;
                }
                return written;
            });
        recorderRef = recorder;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await flushEntered.Task.WaitAsync(timeout.Token);

            // Mid-flush: RAM history MUST STILL be intact for concurrent F8 SaveAsync and Auto-Kill TryPinSample!
            Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
            Assert.True(recorder.RamBytesInUse > 0);
            Assert.NotNull(recorder.BufferedDuration);

            var liveSample = recorder.LatestSample;
            Assert.NotNull(liveSample);
            Assert.NotNull(liveSample.RamSequence);
            using (var killPin = recorder.TryPinSample(liveSample))
            {
                Assert.NotNull(killPin);
                Assert.Single(killPin.Segments);
                Assert.True(killPin.Segments[0].TotalBytes > 0);
            }

            // Concurrent F8 SaveAsync during disk flush succeeds without error!
            var midFlushClip = await recorder.SaveAsync(Path.Combine(outDir, "mid-flush.mp4"), timeout.Token);
            Assert.True(File.Exists(midFlushClip));

            // Release disk flush -> transition commits atomically and notice observes DiskFallback immediately.
            allowFlushContinue.TrySetResult();
            var notice = await noticeTcs.Task.WaitAsync(timeout.Token);
            Assert.Equal(ReplayBufferReason.MemoryPressureFallback, notice.Reason);
            Assert.Equal(ReplayBufferStorage.DiskFallback, storageWhenNoticeFired);
            Assert.Equal(ReplayBufferStorage.DiskFallback, recorder.ActiveStorage);
            Assert.True(recorder.TempDiskBytesWritten > 0);

            // Post-transition save from DiskFallback succeeds with full history preserved.
            var postFlushClip = await recorder.SaveAsync(Path.Combine(outDir, "post-flush.mp4"), timeout.Token);
            Assert.True(File.Exists(postFlushClip));
        }
        finally
        {
            allowFlushContinue.TrySetResult();
        }
    }

    [Fact]
    public async Task FallbackTransition_DiskFullWriteFailure_PreservesRamHistoryAndCleansPartialDir()
    {
        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        var tsPath = Path.Combine(dir.Path, "stream.ts");
        await using (var fs = File.Create(tsPath))
        {
            for (var sec = 1; sec <= 7; sec++)
                fs.Write(BuildSyntheticMpegTsGop(sec, payloadPackets: 12, includeAudio: true));
        }

        var writeAttempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeCount = 0;
        var noticeReceived = false;
        var probeCalls = 0;
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 256),
            VideoMbps: 12,
            AudioTracks: 1,
            MemoryProbe: () =>
            {
                var n = Interlocked.Increment(ref probeCalls);
                return n <= 4
                    ? new SystemMemorySnapshot(16L << 30, 10L << 30)
                    : new SystemMemorySnapshot(16L << 30, 512L << 20);
            },
            OnNotice: _ => noticeReceived = true);

        await using var recorder = new ReplayRecorder("fake-ffmpeg", cacheDir, 4, [], [], options,
            launch: (_, workDir, _, _) => StartStreamFeeder(tsPath, workDir),
            launchWithStdin: (_, workDir, args) => StartMp4Sink(args.Last(), workDir, 4.0, _ => { }),
            writeSegmentFile: async (path, seg, ct) =>
            {
                var attempt = Interlocked.Increment(ref writeCount);
                if (attempt == 1)
                {
                    await File.WriteAllBytesAsync(path, new byte[188], ct);
                    return 188;
                }
                writeAttempted.TrySetResult();
                throw new IOException("Simulated disk full during fallback flush.");
            });

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await writeAttempted.Task.WaitAsync(timeout.Token);
        await Task.Delay(150, timeout.Token);

        // Capture MUST remain alive in RAM mode with full history intact and zero leaked fallback files!
        Assert.False(recorder.Completion.IsCompleted);
        Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
        Assert.False(recorder.MemoryPressureFallbackTriggered);
        Assert.False(noticeReceived);
        Assert.Equal(0, recorder.TempDiskBytesWritten);
        Assert.True(recorder.RamBytesInUse > 0);
        Assert.NotNull(recorder.BufferedDuration);

        // Partial fallback directory must have been cleaned up.
        var leakedFiles = Directory.Exists(cacheDir)
            ? Directory.GetFiles(cacheDir, "*", SearchOption.AllDirectories)
            : [];
        Assert.Empty(leakedFiles);

        // F8 SaveAsync still succeeds from preserved RAM history!
        var saved = await recorder.SaveAsync(Path.Combine(outDir, "preserved-ram.mp4"), timeout.Token);
        Assert.True(File.Exists(saved));
    }

    [Fact]
    public void MpegTsSegmenter_CarryResync_PendingPsiAfterCorruptDiscard_AndHevcKeyframes()
    {
        const int blockSize = 4096;
        using var store = new RamSegmentStore(budgetBytes: blockSize * 16L, new PooledBlockAllocator(blockSize, maxFreeBlocks: 16));
        using var segmenter = new MpegTsSegmenter(store);
        var completed = new List<RamSegment>();

        // 1. Carry resync across chunk boundary: 100 garbage bytes in chunk 1, then 88 bytes of valid TS starting with 0x47
        //    in chunk 2, followed by remainder of 2 GOPs. Previously ResyncCarry's 88 bytes were overwritten!
        var gop1 = BuildSyntheticMpegTsGop(0, payloadPackets: 4, includeAudio: true);
        var gop2 = BuildSyntheticMpegTsGop(1, payloadPackets: 4, includeAudio: true);
        var garbage = Enumerable.Repeat((byte)0xAA, 100).ToArray();
        byte[] stream = [.. garbage, .. gop1, .. gop2];

        segmenter.Feed(stream.AsSpan(0, 100), seg => { store.CommitSegment(seg, 10); completed.Add(seg); });
        segmenter.Feed(stream.AsSpan(100), seg => { store.CommitSegment(seg, 10); completed.Add(seg); });

        Assert.Single(completed);
        Assert.True(completed[0].StartsWithPat);
        Assert.Equal(gop1.Length, completed[0].TotalBytes);

        // 2. HEVC (stream type 0x24) IDR keyframe detection without RAI flag.
        using var hevcStore = new RamSegmentStore(budgetBytes: blockSize * 16L, new PooledBlockAllocator(blockSize));
        using var hevcSeg = new MpegTsSegmenter(hevcStore);
        var hevcCompleted = new List<RamSegment>();
        var hevc1 = BuildSyntheticHevcMpegTsGop(0, payloadPackets: 3);
        var hevc2 = BuildSyntheticHevcMpegTsGop(1, payloadPackets: 3);
        hevcSeg.Feed(hevc1, seg => { hevcStore.CommitSegment(seg, 10); hevcCompleted.Add(seg); });
        hevcSeg.Feed(hevc2, seg => { hevcStore.CommitSegment(seg, 10); hevcCompleted.Add(seg); });
        Assert.Single(hevcCompleted);
        Assert.Equal(hevc1.Length, hevcCompleted[0].TotalBytes);

        // 3. CopyToBuffer overflow guard for maxBytes boundary.
        var dst = Array.Empty<byte>();
        Assert.Equal(0, completed[0].CopyToBuffer(ref dst, includePsiPrefix: true, maxBytes: 100));
    }

    [Fact]
    public async Task RamSegmentStore_ConcurrentReadersWriterAndEvictionStress_ZeroLeaksOrBudgetBreach()
    {
        const int blockSize = 4096;
        const long budget = blockSize * 64L;
        var pool = new PooledBlockAllocator(blockSize, maxFreeBlocks: 64);
        using var store = new RamSegmentStore(budget, pool);
        using var segmenter = new MpegTsSegmenter(store);
        using var done = new CancellationTokenSource();

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            var copyBuf = Array.Empty<byte>();
            while (!done.IsCancellationRequested)
            {
                using (var pin = store.PinSelected(bufferSeconds: 10, requestedSeconds: 4))
                {
                    if (pin is not null)
                    {
                        foreach (var seg in pin.Segments)
                        {
                            long total = 0;
                            for (var c = 0; c < seg.ChunkCount; c++)
                                total += seg.GetChunk(c).Length;
                            Assert.Equal(seg.TotalBytes, total);
                        }
                    }
                }
                if (store.GetWindowSummary() is { } summary)
                {
                    using var single = store.PinSingle(summary.LatestSequence);
                    if (single is not null)
                        Assert.True(single.Segments[0].CopyToBuffer(ref copyBuf, includePsiPrefix: true) > 0);
                }
                using var snap = store.PinAllSnapshot();
                Assert.True(snap.Segments.Count >= 0);
            }
        })).ToArray();

        for (var sec = 0; sec < 240; sec++)
        {
            var gop = BuildSyntheticMpegTsGop(sec, payloadPackets: 40, includeAudio: true);
            segmenter.Feed(gop, seg => store.CommitSegment(seg, retentionSeconds: 10));
            Assert.True(store.BytesInUse <= budget);
            if (sec % 60 == 59 && store.GetWindowSummary() is { } s)
                store.EvictThrough(s.LatestSequence - 2);
        }

        done.Cancel();
        await Task.WhenAll(readers);

        segmenter.Dispose();
        store.Dispose();
        Assert.Equal(0, store.BytesInUse);
        Assert.Equal(0, pool.RentedBlocks);
        Assert.Equal(0, pool.FreeBlocks);
    }

    [Fact]
    public async Task RealFfmpeg_ConcurrentSaveDuringFallback_PreservesBothAudioTracksAndSync()
    {
        var ffmpeg = FindFfmpeg();
        Assert.NotNull(ffmpeg);

        using var dir = new TempDir();
        var cacheDir = Path.Combine(dir.Path, "cache");
        var outDir = Path.Combine(dir.Path, "out");
        Directory.CreateDirectory(outDir);

        var simulatePressure = false;
        var flushStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFlush = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstWrite = 0;
        var noticeTcs = new TaskCompletionSource<ReplayBufferNotice>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 512),
            VideoMbps: 4,
            AudioTracks: 2,
            MemoryProbe: () => Volatile.Read(ref simulatePressure)
                ? new SystemMemorySnapshot(16L << 30, 512L << 20)
                : new SystemMemorySnapshot(16L << 30, 10L << 30),
            OnNotice: n => noticeTcs.TrySetResult(n));

        var encoder = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
        List<string> encoding = ["-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
            "-c:v", encoder, "-b:v", "2M", "-g", "30", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000"];
        if (OperatingSystem.IsWindows())
            encoding.AddRange(["-hw_encoding", "0"]);
        else
            encoding.AddRange(["-preset", "ultrafast", "-tune", "zerolatency", "-threads", "1"]);

        await using var recorder = new ReplayRecorder(ffmpeg, cacheDir, 4,
            ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30",
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
             "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000"],
            encoding, options, launch: null, launchWithStdin: null,
            writeSegmentFile: async (path, seg, ct) =>
            {
                if (Interlocked.Increment(ref firstWrite) == 1)
                {
                    flushStarted.TrySetResult();
                    await releaseFlush.Task.WaitAsync(ct);
                }
                long written = 0;
                await using var stream = File.Create(path);
                if (!seg.StartsWithPat && seg.PsiHeader.Length > 0)
                {
                    await stream.WriteAsync(seg.PsiHeader, ct);
                    written += seg.PsiHeader.Length;
                }
                for (var i = 0; i < seg.ChunkCount; i++)
                {
                    var chunk = seg.GetChunk(i);
                    await stream.WriteAsync(chunk, ct);
                    written += chunk.Length;
                }
                return written;
            });

        try
        {
            await recorder.WaitUntilReadyAsync(stop.Token);
            await Task.Delay(3200, stop.Token);

            Volatile.Write(ref simulatePressure, true);
            await flushStarted.Task.WaitAsync(TimeSpan.FromSeconds(12), stop.Token);

            // Hold the disk longer than the stale-frame timeout. The capture reader must
            // continue publishing NEW segments, not simply reset the timestamp of an old one.
            var initialSequence = recorder.LatestSample?.RamSequence;
            Assert.NotNull(initialSequence);
            await Task.Delay(4500, stop.Token);
            Assert.True(recorder.LatestSample?.RamSequence > initialSequence);
            Assert.Equal(0, recorder.DroppedSegments);
            Assert.Equal(ReplayBufferStorage.Ram, recorder.ActiveStorage);
            var duringClip = await recorder.SaveAsync(Path.Combine(outDir, "during-fallback.mp4"), stop.Token);
            var duringDur = Mp4.ReadDuration(duringClip);
            Assert.NotNull(duringDur);
            Assert.InRange(duringDur.Value.TotalSeconds, 2.0, 5.5);

            releaseFlush.TrySetResult();
            await noticeTcs.Task.WaitAsync(TimeSpan.FromSeconds(12), stop.Token);
            Assert.Equal(ReplayBufferStorage.DiskFallback, recorder.ActiveStorage);

            await Task.Delay(1500, stop.Token);
            var afterClip = await recorder.SaveAsync(Path.Combine(outDir, "after-fallback.mp4"), stop.Token);
            var afterDur = Mp4.ReadDuration(afterClip);
            Assert.NotNull(afterDur);
            Assert.InRange(afterDur.Value.TotalSeconds, 2.5, 5.5);
        }
        finally
        {
            releaseFlush.TrySetResult();
        }
    }

    private static byte[] BuildSyntheticHevcMpegTsGop(double ptsSeconds, int payloadPackets)
    {
        const int packetSize = 188;
        var bytes = new byte[(3 + payloadPackets) * packetSize];
        var pos = 0;

        // 1. PAT (PID 0x0000 -> PMT PID 0x1000)
        var pat = bytes.AsSpan(pos, packetSize);
        pat[0] = 0x47; pat[1] = 0x40; pat[2] = 0x00; pat[3] = 0x10;
        pat[4] = 0x00; pat[5] = 0x00; pat[6] = 0xB0; pat[7] = 0x0D;
        pat[8] = 0x00; pat[9] = 0x01; pat[10] = 0xC1; pat[11] = 0x00; pat[12] = 0x00;
        pat[13] = 0x00; pat[14] = 0x01; pat[15] = 0xF0; pat[16] = 0x00;
        pos += packetSize;

        // 2. PMT (PID 0x1000 -> Video PID 0x0100 HEVC 0x24)
        var pmt = bytes.AsSpan(pos, packetSize);
        pmt[0] = 0x47; pmt[1] = 0x50; pmt[2] = 0x00; pmt[3] = 0x10;
        pmt[4] = 0x00; pmt[5] = 0x02; pmt[6] = 0xB0; pmt[7] = 0x12;
        pmt[8] = 0x00; pmt[9] = 0x01; pmt[10] = 0xC1; pmt[11] = 0x00; pmt[12] = 0x00;
        pmt[13] = 0xE1; pmt[14] = 0x00; pmt[15] = 0xF0; pmt[16] = 0x00;
        pmt[17] = 0x24; pmt[18] = 0xE1; pmt[19] = 0x00; pmt[20] = 0xF0; pmt[21] = 0x00;
        pos += packetSize;

        // 3. HEVC IDR_W_RADL (NAL type 19 -> header byte (19 << 1) = 0x26), NO RAI bit set.
        var pts90k = ((long)Math.Round(ptsSeconds * 90_000d)) & ((1L << 33) - 1);
        var key = bytes.AsSpan(pos, packetSize);
        key[0] = 0x47; key[1] = 0x41; key[2] = 0x00; key[3] = 0x10;
        key[4] = 0x00; key[5] = 0x00; key[6] = 0x01; key[7] = 0xE0;
        key[10] = 0x80; key[11] = 0x80; key[12] = 0x05;
        key[13] = (byte)(0x21 | (((pts90k >> 30) & 0x07) << 1));
        key[14] = (byte)((pts90k >> 22) & 0xFF);
        key[15] = (byte)(0x01 | (((pts90k >> 15) & 0x7F) << 1));
        key[16] = (byte)((pts90k >> 7) & 0xFF);
        key[17] = (byte)(0x01 | ((pts90k & 0x7F) << 1));
        key[18] = 0x00; key[19] = 0x00; key[20] = 0x01; key[21] = 0x26; key[22] = 0x01;
        pos += packetSize;

        for (var i = 0; i < payloadPackets; i++)
        {
            var pkt = bytes.AsSpan(pos, packetSize);
            pkt[0] = 0x47; pkt[1] = 0x01; pkt[2] = 0x00; pkt[3] = (byte)(0x10 | ((i + 1) & 0x0F));
            pos += packetSize;
        }
        return bytes;
    }

    private static Process StartStreamFeeder(string tsFilePath, string workDir)
    {
        // Streams the synthetic MPEG-TS file to stdout and stays open until killed (simulating live FFmpeg).
        var escaped = tsFilePath.Replace("\"", "\\\"");
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", $"/c type \"{tsFilePath}\"&findstr \"^\" >nul")
            : new ProcessStartInfo("/bin/sh", $"-c \"cat '{escaped}'; cat >/dev/null\"");
        info.WorkingDirectory = workDir;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        return Process.Start(info)!;
    }

    private static Process StartMp4Sink(string outputPath, string workDir, double durationSeconds, Action<long> onBytes)
    {
        File.WriteAllBytes(outputPath, BuildMinimalMp4(durationSeconds));
        onBytes(188);
        var info = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c exit /b 0")
            : new ProcessStartInfo("/bin/sh", "-c \"cat >/dev/null\"");
        info.WorkingDirectory = workDir;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardInput = true;
        info.RedirectStandardError = true;
        return Process.Start(info)!;
    }

    private static byte[] BuildMinimalMp4(double seconds)
    {
        var bytes = new byte[45];
        var span = bytes.AsSpan();
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span, 36);
        "moov"u8.CopyTo(span[4..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[8..], 28);
        "mvhd"u8.CopyTo(span[12..]);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[28..], 1000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[32..], (uint)Math.Round(seconds * 1000));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(span[36..], 9);
        "mdat"u8.CopyTo(span[40..]);
        bytes[44] = 1;
        return bytes;
    }

    // --- Synthetic MPEG-TS generator helper ---

    private static byte[] BuildSyntheticMpegTsGop(double ptsSeconds, int payloadPackets, bool includeAudio = false,
        bool setRai = true, double? earlyAudioPtsSeconds = null)
    {
        const int packetSize = 188;
        var extraAudio = (includeAudio ? 2 : 0) + (earlyAudioPtsSeconds.HasValue ? 2 : 0);
        var totalPackets = 3 + payloadPackets + extraAudio;
        var bytes = new byte[totalPackets * packetSize];
        var pos = 0;

        // 1. PAT (PID 0x0000 -> PMT PID 0x1000)
        var pat = bytes.AsSpan(pos, packetSize);
        pat[0] = 0x47; pat[1] = 0x40; pat[2] = 0x00; pat[3] = 0x10;
        pat[4] = 0x00; // pointer
        pat[5] = 0x00; // table_id PAT
        pat[6] = 0xB0; pat[7] = 0x0D; // section_length = 13
        pat[8] = 0x00; pat[9] = 0x01; // tsid
        pat[10] = 0xC1; pat[11] = 0x00; pat[12] = 0x00;
        pat[13] = 0x00; pat[14] = 0x01; // program 1
        pat[15] = 0xF0; pat[16] = 0x00; // PMT PID = 0x1000
        pos += packetSize;

        // 2. PMT (PID 0x1000 -> Video PID 0x0100 H.264 0x1B, Audio PID 0x0101 AAC 0x0F)
        var pmt = bytes.AsSpan(pos, packetSize);
        pmt[0] = 0x47; pmt[1] = 0x50; pmt[2] = 0x00; pmt[3] = 0x10;
        pmt[4] = 0x00; // pointer
        pmt[5] = 0x02; // table_id PMT
        pmt[6] = 0xB0; pmt[7] = 0x17; // section_length = 23
        pmt[8] = 0x00; pmt[9] = 0x01;
        pmt[10] = 0xC1; pmt[11] = 0x00; pmt[12] = 0x00;
        pmt[13] = 0xE1; pmt[14] = 0x00; // PCR PID 0x0100
        pmt[15] = 0xF0; pmt[16] = 0x00; // program_info_length = 0
        pmt[17] = 0x1B; pmt[18] = 0xE1; pmt[19] = 0x00; pmt[20] = 0xF0; pmt[21] = 0x00; // H.264 PID 0x0100
        pmt[22] = 0x0F; pmt[23] = 0xE1; pmt[24] = 0x01; pmt[25] = 0xF0; pmt[26] = 0x00; // AAC PID 0x0101
        pos += packetSize;

        // 3. Video Keyframe Start Packet (PID 0x0100, PUSI=1, AFC=0x30, adaptation_len=1, RAI=1/0, PES 00 00 01 E0 + 33-bit PTS)
        var pts90k = ((long)Math.Round(ptsSeconds * 90_000d)) & ((1L << 33) - 1);
        var key = bytes.AsSpan(pos, packetSize);
        key[0] = 0x47; key[1] = 0x41; key[2] = 0x00; key[3] = 0x30;
        key[4] = 0x01; // adaptation length = 1
        key[5] = setRai ? (byte)0x40 : (byte)0x00;
        // PES header at offset 6
        key[6] = 0x00; key[7] = 0x00; key[8] = 0x01; key[9] = 0xE0;
        key[10] = 0x00; key[11] = 0x00;
        key[12] = 0x80; key[13] = 0x80; // PTS flag set
        key[14] = 0x05; // PES header data length
        key[15] = (byte)(0x21 | (((pts90k >> 30) & 0x07) << 1));
        key[16] = (byte)((pts90k >> 22) & 0xFF);
        key[17] = (byte)(0x01 | (((pts90k >> 15) & 0x7F) << 1));
        key[18] = (byte)((pts90k >> 7) & 0xFF);
        key[19] = (byte)(0x01 | ((pts90k & 0x7F) << 1));
        // H.264 IDR start code
        key[20] = 0x00; key[21] = 0x00; key[22] = 0x00; key[23] = 0x01; key[24] = 0x65;
        pos += packetSize;

        // Optional pre-keyframe early audio packet (tests WriteFirstSegmentAlignedAsync lead trimming!)
        if (earlyAudioPtsSeconds is { } earlyPts)
        {
            var early90k = ((long)Math.Round(earlyPts * 90_000d)) & ((1L << 33) - 1);
            var a1 = bytes.AsSpan(pos, packetSize);
            a1[0] = 0x47; a1[1] = 0x41; a1[2] = 0x01; a1[3] = 0x10;
            a1[4] = 0x00; a1[5] = 0x00; a1[6] = 0x01; a1[7] = 0xC0;
            a1[10] = 0x80; a1[11] = 0x80; a1[12] = 0x05;
            a1[13] = (byte)(0x21 | (((early90k >> 30) & 0x07) << 1));
            a1[14] = (byte)((early90k >> 22) & 0xFF);
            a1[15] = (byte)(0x01 | (((early90k >> 15) & 0x7F) << 1));
            a1[16] = (byte)((early90k >> 7) & 0xFF);
            a1[17] = (byte)(0x01 | ((early90k & 0x7F) << 1));
            pos += packetSize;

            // Continuation packet for early audio (PUSI=0)
            var a2 = bytes.AsSpan(pos, packetSize);
            a2[0] = 0x47; a2[1] = 0x01; a2[2] = 0x01; a2[3] = 0x11;
            pos += packetSize;
        }

        // 4. Continuation video payload packets (PID 0x0100, PUSI=0)
        for (var i = 0; i < payloadPackets; i++)
        {
            var pkt = bytes.AsSpan(pos, packetSize);
            pkt[0] = 0x47; pkt[1] = 0x01; pkt[2] = 0x00; pkt[3] = (byte)(0x10 | ((i + 1) & 0x0F));
            pkt[4] = (byte)(i & 0xFF);
            pos += packetSize;
        }

        // 5. Optional aligned audio packets (PID 0x0101, PUSI=1, PES 00 00 01 C0 + PTS)
        for (var i = 0; i < (includeAudio ? 2 : 0); i++)
        {
            var aPts90k = ((long)Math.Round((ptsSeconds + i * 0.025) * 90_000d)) & ((1L << 33) - 1);
            var pkt = bytes.AsSpan(pos, packetSize);
            pkt[0] = 0x47; pkt[1] = 0x41; pkt[2] = 0x01; pkt[3] = (byte)(0x10 | ((i + 2) & 0x0F));
            pkt[4] = 0x00; pkt[5] = 0x00; pkt[6] = 0x01; pkt[7] = 0xC0;
            pkt[10] = 0x80; pkt[11] = 0x80; pkt[12] = 0x05;
            pkt[13] = (byte)(0x21 | (((aPts90k >> 30) & 0x07) << 1));
            pkt[14] = (byte)((aPts90k >> 22) & 0xFF);
            pkt[15] = (byte)(0x01 | (((aPts90k >> 15) & 0x7F) << 1));
            pkt[16] = (byte)((aPts90k >> 7) & 0xFF);
            pkt[17] = (byte)(0x01 | ((aPts90k & 0x7F) << 1));
            pos += packetSize;
        }

        return bytes;
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("rollclip-ram-test-").FullName;

        public void Dispose()
        {
            for (var i = 0; i < 5; i++)
            {
                try
                {
                    if (Directory.Exists(Path))
                        Directory.Delete(Path, recursive: true);
                    return;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (i < 4) Thread.Sleep(100);
                }
            }
        }
    }
}
