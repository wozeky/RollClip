using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using RollClip.Core;

internal static class BufferBenchmark
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static async Task<int> RunAsync(string ffmpeg, string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);

        var diskResult = await MeasureModeAsync(ffmpeg, Path.Combine(directory, "disk"), ReplayBufferMode.Disk);
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        var ramResult = await MeasureModeAsync(ffmpeg, Path.Combine(directory, "ram"), ReplayBufferMode.Ram);

        var report = new
        {
            environment = new
            {
                os = RuntimeInformation.OSDescription,
                framework = RuntimeInformation.FrameworkDescription,
                logicalProcessors = Environment.ProcessorCount,
                memory = SystemMemory.Query()
            },
            scope = "Synthetic 1080p30 8 Mbps H.264 + 2 AAC audio tracks (software encoder; no physical GPU capture). Compares Disk vs RAM replay buffer across temp disk bytes written, host & FFmpeg CPU usage, RAM working set, GC collections, pool reuse, and concurrent F8 save latency.",
            disk = diskResult,
            ram = ramResult,
            comparison = new
            {
                tempDiskWriteReductionBytes = diskResult.TempDiskBytesWritten - ramResult.TempDiskBytesWritten,
                ramZeroTempDiskWrites = ramResult.TempDiskBytesWritten == 0 && !ramResult.CacheDirectoryCreated,
                saveLatencyDeltaMs = Math.Round(ramResult.AverageSaveMs - diskResult.AverageSaveMs, 2)
            }
        };

        var json = JsonSerializer.Serialize(report, Json);
        await File.WriteAllTextAsync(Path.Combine(directory, "buffer-benchmark.json"), json);
        Console.WriteLine(json);

        if (ramResult.TempDiskBytesWritten != 0 || ramResult.CacheDirectoryCreated)
            throw new InvalidDataException("RAM mode must not write temporary video segments to disk.");
        if (diskResult.TempDiskBytesWritten <= 0)
            throw new InvalidDataException("Disk mode baseline recorded zero temp disk bytes.");
        if (!ramResult.BackgroundContinuedDuringSave || !diskResult.BackgroundContinuedDuringSave)
            throw new InvalidDataException("Background recording did not continue advancing during clip save.");
        return 0;
    }

    public static async Task<int> RunSmokeAsync(string ffmpeg, string directory)
    {
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        var cacheDir = Path.Combine(directory, "ram-cache-should-not-exist");
        var outDir = Path.Combine(directory, "ram-out");
        Directory.CreateDirectory(outDir);

        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(ReplayBufferMode.Ram, 512),
            VideoMbps: 4,
            AudioTracks: 2,
            MemoryProbe: () => new SystemMemorySnapshot(32L << 30, 24L << 30));

        var smokeEncoding = new List<string>
        {
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
            "-c:v", OperatingSystem.IsWindows() ? "mpeg2video" : "libx264", "-c:a", "aac",
            "-g", "30", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)"
        };
        if (!OperatingSystem.IsWindows())
            smokeEncoding.AddRange(["-preset", "ultrafast", "-tune", "zerolatency"]);

        await using var recorder = new ReplayRecorder(ffmpeg, cacheDir, 3,
            ["-re", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30",
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
             "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000"],
            smokeEncoding,
            options);

        await recorder.WaitUntilReadyAsync(stop.Token);
        await Task.Delay(4500, stop.Token);

        if (recorder.ActiveStorage != ReplayBufferStorage.Ram || recorder.TempDiskBytesWritten != 0 || Directory.Exists(cacheDir))
            throw new InvalidDataException("RAM replay smoke wrote temporary files to disk or did not run in RAM mode.");
        if (recorder.BufferedDuration is not { TotalSeconds: >= 2.5 and <= 4.5 })
            throw new InvalidDataException($"Unexpected RAM buffered duration: {recorder.BufferedDuration?.TotalSeconds:F2}s");

        var beforeSeq = recorder.LatestSample?.RamSequence ?? 0;
        var clip = await recorder.SaveAsync(Path.Combine(outDir, "ram-smoke.mp4"), stop.Token);
        if (Mp4.ReadDuration(clip) is not { TotalSeconds: >= 2.5 and <= 4.5 } duration)
            throw new InvalidDataException("RAM smoke clip duration out of range.");
        await Task.Delay(1300, stop.Token);
        var afterSeq = recorder.LatestSample?.RamSequence ?? 0;
        if (afterSeq <= beforeSeq)
            throw new InvalidDataException("RAM background capture did not continue after F8 save.");

        var shortClip = await recorder.SaveAsync(Path.Combine(outDir, "ram-smoke-short.mp4"), stop.Token, requestedSeconds: 1);
        if (Mp4.ReadDuration(shortClip) is not { TotalSeconds: >= 0.8 and <= 1.6 })
            throw new InvalidDataException("RAM short clip duration out of range.");
        if (recorder.TempDiskBytesWritten != 0 || Directory.Exists(cacheDir))
            throw new InvalidDataException("RAM replay smoke created temporary disk files during save.");

        Console.WriteLine($"RAM smoke OK · {duration.TotalSeconds:F2}s · RAM={recorder.RamBytesInUse / 1048576d:F2} MiB · tempDisk=0 B · poolAllocs={recorder.PooledBlockAllocations}");
        return 0;
    }

    private static async Task<ModeResult> MeasureModeAsync(string ffmpeg, string root, ReplayBufferMode mode)
    {
        var cacheDir = Path.Combine(root, "cache");
        var outDir = Path.Combine(root, "out");
        Directory.CreateDirectory(outDir);

        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var encoder = OperatingSystem.IsWindows() ? "h264_mf" : "libx264";
        var encoding = new List<string>
        {
            "-map", "0:v:0", "-map", "1:a:0", "-map", "2:a:0",
            "-c:v", encoder, "-b:v", "8M", "-maxrate", "8M", "-bufsize", "8M",
            "-g", "30", "-bf", "0", "-force_key_frames", "expr:gte(t,n_forced)",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000"
        };
        if (OperatingSystem.IsWindows())
            encoding.AddRange(["-hw_encoding", "0"]);
        else
            encoding.AddRange(["-preset", "ultrafast", "-tune", "zerolatency"]);

        var options = new ReplayBufferOptions(
            new ReplayBufferSettings(mode, mode == ReplayBufferMode.Ram ? 512 : null),
            VideoMbps: 8,
            AudioTracks: 2,
            MemoryProbe: () => new SystemMemorySnapshot(32L << 30, 24L << 30));

        var self = Process.GetCurrentProcess();
        var gen0Before = GC.CollectionCount(0);
        var gen1Before = GC.CollectionCount(1);
        var gen2Before = GC.CollectionCount(2);
        var heapBefore = GC.GetTotalMemory(forceFullCollection: false);
        var hostCpuBefore = self.TotalProcessorTime;
        var startupStamp = Stopwatch.GetTimestamp();

        await using var recorder = new ReplayRecorder(ffmpeg, cacheDir, 5,
            ["-re", "-f", "lavfi", "-i", "testsrc2=size=1920x1080:rate=30",
             "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000",
             "-f", "lavfi", "-i", "sine=frequency=880:sample_rate=48000"],
            encoding, options);

        await recorder.WaitUntilReadyAsync(stop.Token);
        var startupMs = Stopwatch.GetElapsedTime(startupStamp).TotalMilliseconds;

        var firstProc = recorder.SampleProcessUsage();
        var sampleStart = Stopwatch.GetTimestamp();
        var peakFfmpegWs = firstProc.WorkingSetBytes;
        var peakHostWs = self.WorkingSet64;

        for (var i = 0; i < 32; i++)
        {
            await Task.Delay(250, stop.Token);
            if (recorder.Completion.IsFaulted)
                await recorder.Completion;
            peakFfmpegWs = Math.Max(peakFfmpegWs, recorder.SampleProcessUsage().WorkingSetBytes);
            self.Refresh();
            peakHostWs = Math.Max(peakHostWs, self.WorkingSet64);
        }

        var lastProc = recorder.SampleProcessUsage();
        var wallSec = Stopwatch.GetElapsedTime(sampleStart).TotalSeconds;
        var ffmpegCpuPct = (lastProc.CpuTime - firstProc.CpuTime).TotalSeconds / wallSec * 100d;

        var saveTimes = new List<double>();
        var continued = true;
        for (var i = 0; i < 3; i++)
        {
            var beforePath = recorder.LatestSample?.Path;
            var saveStart = Stopwatch.GetTimestamp();
            var dest = Path.Combine(outDir, $"{mode.ToString().ToLowerInvariant()}-clip-{i}.mp4");
            await recorder.SaveAsync(dest, stop.Token);
            saveTimes.Add(Stopwatch.GetElapsedTime(saveStart).TotalMilliseconds);
            var savedDur = Mp4.ReadDuration(dest)?.TotalSeconds;
            if (savedDur is null or < 3.5 or > 6.5)
                throw new InvalidDataException($"{mode} clip {i} duration out of range: {savedDur}");
            await Task.Delay(1300, stop.Token);
            var afterPath = recorder.LatestSample?.Path;
            if (beforePath == afterPath)
                continued = false;
        }

        self.Refresh();
        var hostCpuMs = (self.TotalProcessorTime - hostCpuBefore).TotalMilliseconds;
        var heapAfter = GC.GetTotalMemory(forceFullCollection: false);
        var cacheCreated = Directory.Exists(cacheDir) && Directory.EnumerateFileSystemEntries(cacheDir, "*", SearchOption.AllDirectories).Any();

        return new ModeResult(
            Mode: mode.ToString(),
            ActiveStorage: recorder.ActiveStorage.ToString(),
            StartupMs: Math.Round(startupMs, 1),
            FfmpegCpuOneCorePercent: Math.Round(ffmpegCpuPct, 2),
            HostProcessCpuMs: Math.Round(hostCpuMs, 1),
            PeakFfmpegWorkingSetMiB: Math.Round(peakFfmpegWs / 1048576d, 2),
            PeakHostWorkingSetMiB: Math.Round(peakHostWs / 1048576d, 2),
            RamRingInUseMiB: Math.Round(recorder.RamBytesInUse / 1048576d, 2),
            PeakRamRingMiB: Math.Round(recorder.PeakRamBytesInUse / 1048576d, 2),
            ManagedHeapDeltaMiB: Math.Round((heapAfter - heapBefore) / 1048576d, 2),
            PooledBlockAllocations: recorder.PooledBlockAllocations,
            GcGen0: GC.CollectionCount(0) - gen0Before,
            GcGen1: GC.CollectionCount(1) - gen1Before,
            GcGen2: GC.CollectionCount(2) - gen2Before,
            TempDiskBytesWritten: recorder.TempDiskBytesWritten,
            CacheDirectoryCreated: cacheCreated,
            AverageSaveMs: Math.Round(saveTimes.Average(), 1),
            SaveLatenciesMs: saveTimes.Select(t => Math.Round(t, 1)).ToArray(),
            BackgroundContinuedDuringSave: continued);
    }

    private sealed record ModeResult(
        string Mode,
        string ActiveStorage,
        double StartupMs,
        double FfmpegCpuOneCorePercent,
        double HostProcessCpuMs,
        double PeakFfmpegWorkingSetMiB,
        double PeakHostWorkingSetMiB,
        double RamRingInUseMiB,
        double PeakRamRingMiB,
        double ManagedHeapDeltaMiB,
        long PooledBlockAllocations,
        int GcGen0,
        int GcGen1,
        int GcGen2,
        long TempDiskBytesWritten,
        bool CacheDirectoryCreated,
        double AverageSaveMs,
        double[] SaveLatenciesMs,
        bool BackgroundContinuedDuringSave);
}
