using System.Diagnostics;
using RollClip.Core;

namespace RollClip.Tests;

public sealed class RamReplayBufferTests
{
    private static string? FindFfmpeg()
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
                using var process = Process.Start(new ProcessStartInfo(candidate, "-version")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                });
                if (process is not null)
                {
                    process.WaitForExit(3000);
                    if (process.ExitCode == 0)
                        return candidate;
                }
            }
            catch { }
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
    public void LongSessionSoak_HighBitrate4K144FpsSimulation_HasZeroMemoryLeakAndZeroPinLeaks()
    {
        // Simulate 1,200 one-second high-bitrate segments (~20 minutes of 4K/144fps-scale chunks)
        // with periodic concurrent F8 saves and Auto-Kill segment pins.
        const int blockSize = PooledBlockAllocator.DefaultBlockSize;
        const long budget = 64L << 20;
        var pool = new PooledBlockAllocator(blockSize, maxFreeBlocks: 256);
        using var store = new RamSegmentStore(budget, pool);
        using var segmenter = new MpegTsSegmenter(store);

        // ~200 KB per synthetic GOP (~240 MB total streamed through a 64 MB budget)
        var templatePayloadPackets = 1050;
        long warmupAllocations = 0;
        long warmupBytesInUse = 0;

        for (var sec = 0; sec < 1200; sec++)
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
        if (ffmpeg is null)
            return;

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
        if (ffmpeg is null)
            return;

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

    // --- Synthetic MPEG-TS generator helper ---

    private static byte[] BuildSyntheticMpegTsGop(double ptsSeconds, int payloadPackets, bool includeAudio = false)
    {
        const int packetSize = 188;
        var extraAudio = includeAudio ? 2 : 0;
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

        // 3. Video Keyframe Start Packet (PID 0x0100, PUSI=1, AFC=0x30, adaptation_len=1, RAI=1, PES 00 00 01 E0 + 33-bit PTS)
        var pts90k = ((long)Math.Round(ptsSeconds * 90_000d)) & ((1L << 33) - 1);
        var key = bytes.AsSpan(pos, packetSize);
        key[0] = 0x47; key[1] = 0x41; key[2] = 0x00; key[3] = 0x30;
        key[4] = 0x01; // adaptation length = 1
        key[5] = 0x40; // RAI = 1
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

        // 4. Continuation video payload packets (PID 0x0100, PUSI=0)
        for (var i = 0; i < payloadPackets; i++)
        {
            var pkt = bytes.AsSpan(pos, packetSize);
            pkt[0] = 0x47; pkt[1] = 0x01; pkt[2] = 0x00; pkt[3] = (byte)(0x10 | ((i + 1) & 0x0F));
            pkt[4] = (byte)(i & 0xFF);
            pos += packetSize;
        }

        // 5. Optional audio packets (PID 0x0101, PUSI=1, PES 00 00 01 C0)
        for (var i = 0; i < extraAudio; i++)
        {
            var pkt = bytes.AsSpan(pos, packetSize);
            pkt[0] = 0x47; pkt[1] = 0x41; pkt[2] = 0x01; pkt[3] = (byte)(0x10 | (i & 0x0F));
            pkt[4] = 0x00; pkt[5] = 0x00; pkt[6] = 0x01; pkt[7] = 0xC0;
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
