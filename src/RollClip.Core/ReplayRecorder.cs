using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RollClip.Core;

public sealed class CaptureException(string message) : Exception(message);

public sealed record ReplayBufferOptions(
    ReplayBufferSettings Settings,
    int VideoMbps,
    int AudioTracks,
    Func<SystemMemorySnapshot?>? MemoryProbe = null,
    Action<ReplayBufferNotice>? OnNotice = null,
    int BlockSize = PooledBlockAllocator.DefaultBlockSize);

public sealed class ReplayRecorder : IAsyncDisposable
{
    private const int PressureFallbackThreshold = 3;

    private readonly string _ffmpeg;
    private readonly string _cacheRoot;
    private string? _directory;
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<Segment> _segments = new();
    private readonly Dictionary<string, int> _pinnedSegments = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deferredDeletes = new(StringComparer.Ordinal);
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _readSegments;
    private readonly Task<string> _errors;
    private readonly int _seconds;
    private volatile bool _roundBuffer;
    public void SetRoundBuffer(bool enabled) => _roundBuffer = enabled;
    private int Retention => _roundBuffer ? Math.Max(_seconds, AceTracker.RoundSeconds) : _seconds;
    private readonly Func<string, string, IEnumerable<string>, bool, Process> _launch;
    private readonly Func<string, string, IEnumerable<string>, Process> _launchWithStdin;
    private readonly RamSegmentStore? _ramStore;
    private readonly Func<SystemMemorySnapshot?>? _memoryProbe;
    private readonly Action<ReplayBufferNotice>? _onNotice;
    private readonly ReplayBufferPlan _plan;
    private volatile ReplayBufferStorage _activeStorage;
    private volatile ReplayBufferReason _storageReason;
    private volatile bool _diskFallbackActive;
    private int _pressureStreak;
    private long _tempDiskBytesWritten;
    private int _activeSaves;
    private readonly TaskCompletionSource _savesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BufferSnapshot? _buffer;
    private int _disposed;

    private sealed record BufferSnapshot(long UpdatedAt, TimeSpan Duration, string Path, double Length, long? RamSequence = null);

    // Only the newest finalized, validated segment is eligible. A slow
    // consumer skips older entries instead of accumulating capture work.
    public sealed record ReplaySample(string Path, long StartMs, long? RamSequence = null);

    public ReplaySample? LatestSample
    {
        get
        {
            var frame = Volatile.Read(ref _buffer);
            if (frame is null || Volatile.Read(ref _disposed) != 0) return null;
            var age = Stopwatch.GetElapsedTime(frame.UpdatedAt).TotalMilliseconds;
            if (age > 1500 || frame.Length is <= 0 or > 2) return null;
            return new(frame.Path, Environment.TickCount64 - (long)(age + frame.Length * 1000), frame.RamSequence);
        }
    }

    public TimeSpan? LatestSegmentAge => Volatile.Read(ref _buffer) is { } snapshot
        ? Stopwatch.GetElapsedTime(snapshot.UpdatedAt) : null;

    public TimeSpan? BufferedDuration =>
        Volatile.Read(ref _buffer) is { } buffer &&
        Stopwatch.GetElapsedTime(buffer.UpdatedAt) <= TimeSpan.FromSeconds(4)
            ? buffer.Duration : null;

    public ReplayBufferStorage ActiveStorage => _activeStorage;
    public ReplayBufferReason StorageReason => _storageReason;
    public ReplayBufferPlan Plan => _plan;
    public bool UsesRam => _activeStorage == ReplayBufferStorage.Ram;
    public bool MemoryPressureFallbackTriggered => _activeStorage == ReplayBufferStorage.DiskFallback;
    public long RamBytesInUse => _ramStore?.BytesInUse ?? 0;
    public long PeakRamBytesInUse => _ramStore?.PeakBytesInUse ?? 0;
    public long RamPayloadBytes => _ramStore?.PayloadBytes ?? 0;
    public long RamBudgetBytes => _ramStore?.BudgetBytes ?? 0;
    public long PooledBlockAllocations => _ramStore?.TotalPoolAllocations ?? 0;
    public long TempDiskBytesWritten => Interlocked.Read(ref _tempDiskBytesWritten);

    public ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding)
        : this(ffmpeg, cache, seconds, inputs, encoding, bufferOptions: null, launch: null, launchWithStdin: null)
    {
    }

    public ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding, ReplayBufferOptions bufferOptions)
        : this(ffmpeg, cache, seconds, inputs, encoding, bufferOptions, launch: null, launchWithStdin: null)
    {
    }

    internal ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding, Func<string, string, IEnumerable<string>, bool, Process>? launch)
        : this(ffmpeg, cache, seconds, inputs, encoding, bufferOptions: null, launch: launch, launchWithStdin: null)
    {
    }

    internal ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding, ReplayBufferOptions? bufferOptions,
        Func<string, string, IEnumerable<string>, bool, Process>? launch,
        Func<string, string, IEnumerable<string>, Process>? launchWithStdin = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        _ffmpeg = ffmpeg;
        _cacheRoot = cache;
        _seconds = seconds;
        _launch = launch ?? Launch;
        _launchWithStdin = launchWithStdin ?? LaunchWithStdin;
        _memoryProbe = bufferOptions?.MemoryProbe ?? (bufferOptions is not null ? SystemMemory.Query : null);
        _onNotice = bufferOptions?.OnNotice;

        if (bufferOptions is null)
        {
            _plan = new ReplayBufferPlan(ReplayBufferStorage.Disk, ReplayBufferReason.DiskChosen, 0, 0, seconds, false);
        }
        else
        {
            var snapshot = _memoryProbe?.Invoke();
            _plan = ReplayBufferPlanner.Plan(
                bufferOptions.Settings,
                seconds,
                bufferOptions.VideoMbps,
                bufferOptions.AudioTracks,
                snapshot,
                bufferOptions.BlockSize);
        }

        _activeStorage = _plan.Storage;
        _storageReason = _plan.Reason;

        if (_plan.UsesRam)
        {
            var pool = new PooledBlockAllocator(bufferOptions?.BlockSize ?? PooledBlockAllocator.DefaultBlockSize);
            _ramStore = new RamSegmentStore(_plan.BudgetBytes, pool);
            var workingDir = Directory.Exists(cache)
                ? Path.GetFullPath(cache)
                : Path.GetDirectoryName(Path.GetFullPath(ffmpeg)) ?? Environment.CurrentDirectory;
            try
            {
                _process = _launch(ffmpeg, workingDir,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", ..inputs, ..encoding,
                    "-f", "mpegts", "-mpegts_flags", "+resend_headers", "pipe:1"],
                    true);
            }
            catch
            {
                _ramStore.Dispose();
                _gate.Dispose();
                throw;
            }
            _errors = Task.Run(() => ReadErrorsAsync(_process));
            _readSegments = Task.Run(ReadRamSegmentsAsync);
        }
        else
        {
            _directory = Directory.CreateDirectory(Path.Combine(cache, Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                _process = _launch(ffmpeg, _directory,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", ..inputs, ..encoding,
                    "-f", "segment", "-segment_format", "mpegts", "-segment_time", "1", "-segment_time_delta", "0.009",
                    "-reset_timestamps", "1", "-segment_list", "pipe:1", "-segment_list_type", "csv", "part%08d.ts"],
                    true);
            }
            catch
            {
                TryDeleteDirectory(_directory);
                _gate.Dispose();
                throw;
            }
            _errors = Task.Run(() => ReadErrorsAsync(_process));
            _readSegments = Task.Run(IndexSegmentsAsync);
            if (_plan.Storage == ReplayBufferStorage.DiskFallback)
                EmitNotice(ReplayBufferStorage.DiskFallback, _plan.Reason);
        }
    }

    public Task Completion => _readSegments;

    public RamSegmentPin? TryPinSample(ReplaySample sample) =>
        sample.RamSequence is { } sequence ? _ramStore?.PinSingle(sequence) : null;

    public (TimeSpan CpuTime, long WorkingSetBytes) SampleProcessUsage()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return (TimeSpan.Zero, 0);
        try
        {
            _process.Refresh();
            if (_process.HasExited)
                return (TimeSpan.Zero, 0);
            return (_process.TotalProcessorTime, _process.WorkingSet64);
        }
        catch (Exception error) when (error is InvalidOperationException or ObjectDisposedException or Win32Exception)
        {
            return (TimeSpan.Zero, 0);
        }
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) => _ready.Task.WaitAsync(cancellationToken);

    private async Task ReadRamSegmentsAsync()
    {
        var store = _ramStore!;
        using var segmenter = new MpegTsSegmenter(store);
        var readBuffer = GC.AllocateUninitializedArray<byte>(PooledBlockAllocator.DefaultBlockSize);
        var completed = new List<RamSegment>(4);
        try
        {
            var stdout = _process.StandardOutput.BaseStream;
            while (Volatile.Read(ref _disposed) == 0)
            {
                var read = await stdout.ReadAsync(readBuffer.AsMemory());
                if (read == 0)
                    break;

                completed.Clear();
                segmenter.Feed(readBuffer.AsSpan(0, read), completed.Add);

                if (segmenter.BudgetExhausted && !_diskFallbackActive && store.LastRentOutOfMemory)
                    await TransitionToDiskFallbackAsync(ReplayBufferReason.MemoryPressureFallback);

                foreach (var segment in completed)
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        break;

                    if (_diskFallbackActive)
                    {
                        await WriteFallbackSegmentToDiskAsync(segment, store);
                    }
                    else
                    {
                        if (!store.CommitSegment(segment, Retention))
                            continue;
                        if (store.GetWindowSummary() is { } summary)
                        {
                            Volatile.Write(ref _buffer, new BufferSnapshot(
                                Stopwatch.GetTimestamp(),
                                TimeSpan.FromSeconds(summary.BufferedSeconds),
                                $"ram:{segment.Sequence}",
                                segment.Duration,
                                segment.Sequence));
                        }
                        _ready.TrySetResult();
                        await EvaluateMemoryPressureAsync(store);
                    }
                }
            }
            await _process.WaitForExitAsync();
            throw new CaptureException(await _errors is { Length: > 0 } error ? error : "Windows video stream stopped.");
        }
        catch (Exception error)
        {
            await TerminateAsync(_process);
            _ready.TrySetException(error);
            throw;
        }
    }

    private async Task EvaluateMemoryPressureAsync(RamSegmentStore store)
    {
        if (_diskFallbackActive || _memoryProbe is null || Volatile.Read(ref _disposed) != 0)
            return;

        SystemMemorySnapshot? memory;
        try { memory = _memoryProbe(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception) { return; }
        if (memory is not { IsValid: true } snap)
            return;

        var floor = ReplayBufferPlanner.SafetyFloorBytes(snap.TotalPhysicalBytes);
        var currentInUse = store.BytesInUse;
        var softThreshold = floor + ReplayBufferPlanner.SoftPressureMarginBytes;

        if (snap.AvailablePhysicalBytes < floor)
        {
            _pressureStreak++;
            var targetBudget = Math.Max(store.BlockSize * 4L, currentInUse - (floor - snap.AvailablePhysicalBytes));

            if (_pressureStreak >= PressureFallbackThreshold ||
                targetBudget < ReplayBufferPlanner.MinimumUsableRamBudgetBytes ||
                store.LastRentOutOfMemory)
            {
                // Drain and flush existing RAM segments to disk BEFORE releasing RAM so replay history is preserved.
                await TransitionToDiskFallbackAsync(ReplayBufferReason.MemoryPressureFallback);
                return;
            }

            store.ShrinkBudget(targetBudget);
            return;
        }

        _pressureStreak = 0;
        if (snap.AvailablePhysicalBytes < softThreshold)
        {
            var safeBudget = Math.Max(
                ReplayBufferPlanner.MinimumUsableRamBudgetBytes,
                Math.Min(store.BudgetBytes, currentInUse + (snap.AvailablePhysicalBytes - floor)));
            if (safeBudget < store.BudgetBytes)
                store.ShrinkBudget(safeBudget);
        }
    }

    private async Task TransitionToDiskFallbackAsync(ReplayBufferReason reason)
    {
        if (_diskFallbackActive || _ramStore is not { } store)
            return;

        string dir;
        try
        {
            dir = Directory.CreateDirectory(Path.Combine(_cacheRoot, Guid.NewGuid().ToString("N"))).FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
            return;
        }

        using var drained = store.DrainAllForFallback();
        var flushed = new List<Segment>(drained.Segments.Count);
        foreach (var ramSegment in drained.Segments)
        {
            var fileName = FormattableString.Invariant($"part{ramSegment.Sequence:D8}.ts");
            var fullPath = Path.Combine(dir, fileName);
            var written = await WriteSegmentFileAsync(fullPath, ramSegment);
            Interlocked.Add(ref _tempDiskBytesWritten, written);
            flushed.Add(new Segment(fileName, ramSegment.StartSeconds, ramSegment.EndSeconds));
        }

        await _gate.WaitAsync();
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                TryDeleteDirectory(dir);
                return;
            }
            _directory = dir;
            _diskFallbackActive = true;
            _storageReason = reason;
            foreach (var seg in flushed)
                _segments.Enqueue(seg);
            if (_segments.Count > 0)
            {
                var latest = flushed[^1];
                Volatile.Write(ref _buffer, new BufferSnapshot(
                    Stopwatch.GetTimestamp(),
                    TimeSpan.FromSeconds(Math.Max(0, latest.End - _segments.Peek().Start)),
                    Path.Combine(dir, latest.File),
                    latest.End - latest.Start,
                    RamSequence: null));
            }
        }
        finally { _gate.Release(); }

        store.SetStagingBudget(64L << 20);
        store.TrimPool();
        EmitNotice(ReplayBufferStorage.DiskFallback, reason);
        _activeStorage = ReplayBufferStorage.DiskFallback;
    }

    private async Task WriteFallbackSegmentToDiskAsync(RamSegment ramSegment, RamSegmentStore store)
    {
        // Release the segment's RAM blocks immediately after flushing to disk so RAM stays near zero.
        var dir = _directory;
        if (dir is null)
        {
            store.ReturnUnusedWriterBlocks(ramSegment.Blocks);
            return;
        }

        var fileName = FormattableString.Invariant($"part{ramSegment.Sequence:D8}.ts");
        var fullPath = Path.Combine(dir, fileName);
        long written;
        try
        {
            written = await WriteSegmentFileAsync(fullPath, ramSegment);
        }
        finally
        {
            store.ReturnUnusedWriterBlocks(ramSegment.Blocks);
            store.TrimPool();
        }
        Interlocked.Add(ref _tempDiskBytesWritten, written);

        var diskSegment = new Segment(fileName, ramSegment.StartSeconds, ramSegment.EndSeconds);
        List<string>? toDelete = null;
        await _gate.WaitAsync();
        try
        {
            if (Volatile.Read(ref _disposed) != 0)
                return;
            _segments.Enqueue(diskSegment);
            while (_segments.Count > 1 && _segments.TryPeek(out var first) && first.End <= diskSegment.End - Retention + 0.05)
            {
                _segments.Dequeue();
                if (_pinnedSegments.ContainsKey(first.File))
                    _deferredDeletes.Add(first.File);
                else
                    (toDelete ??= []).Add(first.File);
            }
            Volatile.Write(ref _buffer, new BufferSnapshot(
                Stopwatch.GetTimestamp(),
                TimeSpan.FromSeconds(Math.Max(0, diskSegment.End - _segments.Peek().Start)),
                fullPath,
                diskSegment.End - diskSegment.Start,
                RamSequence: null));
        }
        finally { _gate.Release(); }

        if (toDelete is not null)
        {
            foreach (var file in toDelete)
                TryDeleteFile(Path.Combine(dir, file));
        }
        _ready.TrySetResult();
    }

    private static async Task<long> WriteSegmentFileAsync(string path, RamSegment segment)
    {
        long written = 0;
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read,
            PooledBlockAllocator.DefaultBlockSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!segment.StartsWithPat && segment.PsiHeader.Length > 0)
        {
            await stream.WriteAsync(segment.PsiHeader);
            written += segment.PsiHeader.Length;
        }
        for (var i = 0; i < segment.ChunkCount; i++)
        {
            var chunk = segment.GetChunk(i);
            await stream.WriteAsync(chunk);
            written += chunk.Length;
        }
        return written;
    }

    private void EmitNotice(ReplayBufferStorage storage, ReplayBufferReason reason)
    {
        try
        {
            _onNotice?.Invoke(new ReplayBufferNotice(storage, reason, RamBudgetBytes, RamBytesInUse));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Trace.WriteLine(error.Message);
        }
    }

    private async Task IndexSegmentsAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                var segment = Segment.Parse(line);
                var dir = _directory!;
                var fullPath = Path.Combine(dir, segment.File);
                try
                {
                    if (File.Exists(fullPath))
                        Interlocked.Add(ref _tempDiskBytesWritten, new FileInfo(fullPath).Length);
                }
                catch (Exception sizeError) when (sizeError is IOException or UnauthorizedAccessException) { }

                List<string>? toDelete = null;
                await _gate.WaitAsync();
                try
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        break;
                    _segments.Enqueue(segment);
                    while (_segments.Count > 1 && _segments.TryPeek(out var first) && first.End <= segment.End - Retention + 0.05)
                    {
                        _segments.Dequeue();
                        if (_pinnedSegments.ContainsKey(first.File))
                            _deferredDeletes.Add(first.File);
                        else
                            (toDelete ??= []).Add(first.File);
                    }
                    Volatile.Write(ref _buffer, new BufferSnapshot(Stopwatch.GetTimestamp(),
                        TimeSpan.FromSeconds(segment.End - _segments.Peek().Start),
                        fullPath, segment.End - segment.Start));
                }
                finally { _gate.Release(); }

                if (toDelete is not null)
                {
                    foreach (var file in toDelete)
                        TryDeleteFile(Path.Combine(dir, file));
                }
                _ready.TrySetResult();
            }
            await _process.WaitForExitAsync();
            throw new CaptureException(await _errors is { Length: > 0 } error ? error : "Windows video stream stopped.");
        }
        catch (Exception error)
        {
            await TerminateAsync(_process);
            _ready.TrySetException(error);
            throw;
        }
    }

    public async Task<string> SaveAsync(string destination, CancellationToken cancellationToken, int? requestedSeconds = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var outputPath = Path.GetFullPath(destination);
        if (Path.GetDirectoryName(outputPath) is { Length: > 0 } outputDir)
            Directory.CreateDirectory(outputDir);

        List<Segment>? selectedDisk = null;
        string? manifestPath = null;
        string? diskDir = null;
        RamSegmentPin? ramPin = null;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_ramStore is not null && !_diskFallbackActive)
            {
                if (_ramStore.SegmentCount == 0)
                    throw new CaptureException("Wait for the first replay segment to finish.");
                if (BufferedDuration is null)
                    throw new CaptureException("No new frames from the window. Restore the window.");
                ramPin = _ramStore.PinSelected(Retention, requestedSeconds ?? _seconds);
                if (ramPin is null || ramPin.Segments.Count == 0)
                {
                    ramPin?.Dispose();
                    throw new CaptureException("Wait for the first replay segment to finish.");
                }
                _activeSaves++;
            }
            else
            {
                if (_segments.Count == 0)
                    throw new CaptureException("Wait for the first replay segment to finish.");
                if (BufferedDuration is null)
                    throw new CaptureException("No new frames from the window. Restore the window.");
                selectedDisk = SelectSegments(_segments, Retention, requestedSeconds ?? _seconds).ToList();
                if (selectedDisk.Count == 0)
                    throw new CaptureException("Wait for the first replay segment to finish.");
                foreach (var part in selectedDisk)
                    _pinnedSegments[part.File] = _pinnedSegments.GetValueOrDefault(part.File) + 1;
                _activeSaves++;
                diskDir = _directory!;
                manifestPath = Path.Combine(diskDir, $"clip-{Guid.NewGuid():N}.ffconcat");
            }
        }
        finally { _gate.Release(); }

        if (ramPin is not null)
            return await SaveFromRamAsync(ramPin, destination, outputPath, cancellationToken);

        if (_diskFallbackActive)
            return await SaveFromDiskFallbackPipeAsync(selectedDisk!, diskDir!, destination, outputPath, cancellationToken);

        return await SaveFromDiskAsync(selectedDisk!, diskDir!, manifestPath!, destination, outputPath, cancellationToken);
    }

    private async Task<string> SaveFromDiskFallbackPipeAsync(List<Segment> selected, string diskDir,
        string destination, string outputPath, CancellationToken cancellationToken)
    {
        var temporary = outputPath + ".partial";
        var temporaryClaimed = false;
        try
        {
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            temporaryClaimed = true;

            using var mux = _launchWithStdin(_ffmpeg, diskDir,
                ["-hide_banner", "-loglevel", "error", "-y", "-xerror", "-f", "mpegts", "-i", "pipe:0",
                "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-avoid_negative_ts", "make_zero",
                "-movflags", "+faststart", "-f", "mp4", temporary]);
            if (OperatingSystem.IsWindows())
            {
                try { mux.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }

            var errors = ReadErrorsAsync(mux);
            var writeTask = StreamDiskFilesToPipeAsync(selected, diskDir, mux.StandardInput.BaseStream, cancellationToken);
            try
            {
                await Task.WhenAll(writeTask, mux.WaitForExitAsync(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                await TerminateAsync(mux);
                try { await writeTask; } catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
                await errors;
                throw;
            }
            var errorText = await errors;
            cancellationToken.ThrowIfCancellationRequested();
            if (mux.ExitCode != 0)
                throw new CaptureException("Could not save MP4. " + errorText);
            if (!IsComplete(selected, Mp4.ReadDuration(temporary)))
                throw new CaptureException("The replay was incomplete or unreadable and was not saved.");
            File.Move(temporary, outputPath);
            temporaryClaimed = false;
            return destination;
        }
        finally
        {
            if (temporaryClaimed)
                TryDeleteFile(temporary);
            await UnpinSegmentsAsync(selected, diskDir);
        }
    }

    private static async Task StreamDiskFilesToPipeAsync(List<Segment> selected, string diskDir, Stream stdin, CancellationToken cancellationToken)
    {
        var buffer = GC.AllocateUninitializedArray<byte>(PooledBlockAllocator.DefaultBlockSize);
        try
        {
            foreach (var part in selected)
            {
                await using var file = new FileStream(Path.Combine(diskDir, part.File), FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, PooledBlockAllocator.DefaultBlockSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                int read;
                while ((read = await file.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
                    await stdin.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            }
            await stdin.FlushAsync(cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or ObjectDisposedException)
        {
            // FFmpeg exited early and closed stdin; mux.ExitCode + stderr will report the root error.
        }
        finally
        {
            try { stdin.Close(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }
    }

    private async Task<string> SaveFromRamAsync(RamSegmentPin pin, string destination, string outputPath, CancellationToken cancellationToken)
    {
        var temporary = outputPath + ".partial";
        var temporaryClaimed = false;
        try
        {
            // Claim this path before entering cleanup so a collision cannot delete an earlier recording.
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            temporaryClaimed = true;

            var workDir = Path.GetDirectoryName(outputPath) ?? Environment.CurrentDirectory;
            using var mux = _launchWithStdin(_ffmpeg, workDir,
                ["-hide_banner", "-loglevel", "error", "-y", "-xerror", "-f", "mpegts", "-i", "pipe:0",
                "-map", "0:v:0", "-map", "0:a?", "-c", "copy", "-avoid_negative_ts", "make_zero",
                "-movflags", "+faststart", "-f", "mp4", temporary]);
            if (OperatingSystem.IsWindows())
            {
                try { mux.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }

            var errors = ReadErrorsAsync(mux);
            var writeTask = WritePinnedSegmentsToPipeAsync(pin.Segments, mux.StandardInput.BaseStream, cancellationToken);
            try
            {
                await Task.WhenAll(writeTask, mux.WaitForExitAsync(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                await TerminateAsync(mux);
                try { await writeTask; } catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
                await errors;
                throw;
            }
            var errorText = await errors;
            cancellationToken.ThrowIfCancellationRequested();
            if (mux.ExitCode != 0)
                throw new CaptureException("Could not save MP4. " + errorText);
            var expectedDuration = pin.Segments.Sum(segment => segment.Duration);
            if (!Mp4.MatchesDuration(Mp4.ReadDuration(temporary), expectedDuration))
                throw new CaptureException("The replay was incomplete or unreadable and was not saved.");
            File.Move(temporary, outputPath);
            temporaryClaimed = false;
            return destination;
        }
        finally
        {
            if (temporaryClaimed)
                TryDeleteFile(temporary);
            pin.Dispose();
            await DecrementActiveSavesAsync();
        }
    }

    private static async Task WritePinnedSegmentsToPipeAsync(IReadOnlyList<RamSegment> segments, Stream stdin, CancellationToken cancellationToken)
    {
        try
        {
            if (segments.Count > 0)
            {
                var first = segments[0];
                if (!first.StartsWithPat && first.PsiHeader.Length > 0)
                    await stdin.WriteAsync(first.PsiHeader, cancellationToken);
                await WriteFirstSegmentAlignedAsync(first, stdin, cancellationToken);
                for (var s = 1; s < segments.Count; s++)
                {
                    var segment = segments[s];
                    for (var c = 0; c < segment.ChunkCount; c++)
                        await stdin.WriteAsync(segment.GetChunk(c), cancellationToken);
                }
            }
            await stdin.FlushAsync(cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is IOException or ObjectDisposedException)
        {
            // FFmpeg exited early and closed stdin; mux.ExitCode + stderr will report the root error.
        }
        finally
        {
            try { stdin.Close(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }
    }

    private static async Task WriteFirstSegmentAlignedAsync(RamSegment first, Stream stdin, CancellationToken cancellationToken)
    {
        // Audio frames interleaved slightly earlier than the opening video keyframe would otherwise shift the MP4 start
        // earlier than video and distort A/V sync and clip duration. Filter only pre-keyframe audio packets in segment 0.
        if (first.StartPts90k < 0 || first.VideoPid < 0)
        {
            for (var c = 0; c < first.ChunkCount; c++)
                await stdin.WriteAsync(first.GetChunk(c), cancellationToken);
            return;
        }

        const int packetSize = MpegTsSegmenter.PacketSize;
        const long leadTolerance90k = 2_000; // ~22 ms (one 48 kHz AAC frame)
        var outBuf = GC.AllocateUninitializedArray<byte>(PooledBlockAllocator.DefaultBlockSize);
        var outUsed = 0;
        var carry = new byte[packetSize];
        var carryLen = 0;
        var droppingPid = new HashSet<int>();
        var alignedPid = new HashSet<int>();

        async ValueTask FlushOutAsync()
        {
            if (outUsed > 0)
            {
                await stdin.WriteAsync(outBuf.AsMemory(0, outUsed), cancellationToken);
                outUsed = 0;
            }
        }

        bool ShouldKeepPacket(ReadOnlySpan<byte> pkt)
        {
            if (pkt[0] != 0x47)
                return true;
            var pid = ((pkt[1] & 0x1F) << 8) | pkt[2];
            if (pid == 0 || pid == first.PmtPid || pid == first.VideoPid || pid == 0x11 || pid == 0x1FFF)
                return true;
            if (alignedPid.Contains(pid))
                return true;

            var pusi = (pkt[1] & 0x40) != 0;
            if (!pusi)
                return !droppingPid.Contains(pid);

            if (MpegTsSegmenter.TryReadPacketPts90k(pkt, out var audioPts) &&
                MpegTsSegmenter.PtsDelta90k(audioPts, first.StartPts90k) < -leadTolerance90k)
            {
                droppingPid.Add(pid);
                return false;
            }

            droppingPid.Remove(pid);
            alignedPid.Add(pid);
            return true;
        }

        for (var c = 0; c < first.ChunkCount; c++)
        {
            var chunk = first.GetChunk(c);
            var offset = 0;
            if (carryLen > 0)
            {
                var need = packetSize - carryLen;
                if (chunk.Length < need)
                {
                    chunk.Span.CopyTo(carry.AsSpan(carryLen));
                    carryLen += chunk.Length;
                    continue;
                }
                chunk.Span[..need].CopyTo(carry.AsSpan(carryLen));
                offset = need;
                carryLen = 0;
                if (ShouldKeepPacket(carry))
                {
                    if (outUsed + packetSize > outBuf.Length)
                        await FlushOutAsync();
                    carry.CopyTo(outBuf, outUsed);
                    outUsed += packetSize;
                }
            }

            while (offset + packetSize <= chunk.Length)
            {
                if (ShouldKeepPacket(chunk.Span.Slice(offset, packetSize)))
                {
                    if (outUsed + packetSize > outBuf.Length)
                        await FlushOutAsync();
                    chunk.Span.Slice(offset, packetSize).CopyTo(outBuf.AsSpan(outUsed, packetSize));
                    outUsed += packetSize;
                }
                offset += packetSize;
            }

            var rem = chunk.Length - offset;
            if (rem > 0)
            {
                chunk.Span[offset..].CopyTo(carry);
                carryLen = rem;
            }
        }

        await FlushOutAsync();
    }

    private async Task<string> SaveFromDiskAsync(List<Segment> selected, string diskDir, string manifestPath,
        string destination, string outputPath, CancellationToken cancellationToken)
    {
        var temporary = outputPath + ".partial";
        var temporaryClaimed = false;
        try
        {
            var manifest = new StringBuilder("ffconcat version 1.0\n");
            foreach (var part in selected)
            {
                manifest.Append("file ").Append(part.File).Append('\n');
                manifest.Append("duration ").Append((part.End - part.Start).ToString("F6", CultureInfo.InvariantCulture))
                    .Append('\n');
            }
            await File.WriteAllTextAsync(manifestPath, manifest.ToString(), cancellationToken);

            // Claim this path before entering cleanup so a collision cannot delete an earlier recording.
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            temporaryClaimed = true;

            using var mux = _launch(_ffmpeg, diskDir,
                ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-xerror", "-f", "concat", "-safe", "1",
                "-i", Path.GetFileName(manifestPath), "-map", "0:v:0", "-map", "0:a?", "-c", "copy",
                "-movflags", "+faststart", "-f", "mp4", temporary], false);
            if (OperatingSystem.IsWindows())
            {
                // Stream copy is short-lived, but it can compete with the game during MP4 finalization.
                try { mux.PriorityClass = ProcessPriorityClass.BelowNormal; }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }
            var errors = ReadErrorsAsync(mux);
            try { await mux.WaitForExitAsync(cancellationToken); }
            catch (OperationCanceledException)
            {
                await TerminateAsync(mux);
                await errors;
                throw;
            }
            var errorText = await errors;
            cancellationToken.ThrowIfCancellationRequested();
            if (mux.ExitCode != 0)
                throw new CaptureException("Could not save MP4. " + errorText);
            if (!IsComplete(selected, Mp4.ReadDuration(temporary)))
                throw new CaptureException("The replay was incomplete or unreadable and was not saved.");
            File.Move(temporary, outputPath);
            temporaryClaimed = false;
            return destination;
        }
        finally
        {
            if (temporaryClaimed)
                TryDeleteFile(temporary);
            TryDeleteFile(manifestPath);
            await UnpinSegmentsAsync(selected, diskDir);
        }
    }

    private async Task DecrementActiveSavesAsync()
    {
        try
        {
            await _gate.WaitAsync();
            try
            {
                if (--_activeSaves == 0 && Volatile.Read(ref _disposed) != 0)
                    _savesDrained.TrySetResult();
            }
            finally { _gate.Release(); }
        }
        catch (ObjectDisposedException) { }
    }

    private async Task UnpinSegmentsAsync(List<Segment> selected, string diskDir)
    {
        List<string>? toDelete = null;
        try
        {
            await _gate.WaitAsync();
            try
            {
                foreach (var part in selected)
                {
                    if (!_pinnedSegments.TryGetValue(part.File, out var count))
                        continue;
                    if (count <= 1)
                    {
                        _pinnedSegments.Remove(part.File);
                        if (_deferredDeletes.Remove(part.File))
                            (toDelete ??= []).Add(part.File);
                    }
                    else
                        _pinnedSegments[part.File] = count - 1;
                }
                if (--_activeSaves == 0 && Volatile.Read(ref _disposed) != 0)
                    _savesDrained.TrySetResult();
            }
            finally { _gate.Release(); }
        }
        catch (ObjectDisposedException) { }

        if (toDelete is not null)
        {
            foreach (var file in toDelete)
                TryDeleteFile(Path.Combine(diskDir, file));
        }
    }

    internal static bool IsComplete(IEnumerable<Segment> selected, TimeSpan? duration) =>
        Mp4.MatchesDuration(duration, selected.Sum(part => part.End - part.Start));

    internal static IEnumerable<Segment> SelectSegments(IEnumerable<Segment> segments, int bufferSeconds, int? requestedSeconds)
    {
        var list = segments as IReadOnlyList<Segment> ?? segments.ToList();
        if (list.Count == 0 || requestedSeconds is not { } seconds || seconds >= bufferSeconds)
            return list;
        var cutoff = list[^1].End - Math.Max(1, seconds) + 0.05;
        return list.Where(segment => segment.End > cutoff);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        await TerminateAsync(_process);
        try { await _readSegments; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { await _errors; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { await _ready.Task; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        _process.Dispose();
        bool waitForSaves;
        await _gate.WaitAsync();
        try { waitForSaves = _activeSaves > 0; }
        finally { _gate.Release(); }
        if (waitForSaves)
        {
            try { await _savesDrained.Task.WaitAsync(TimeSpan.FromSeconds(30)); }
            catch (TimeoutException) { }
        }
        await _gate.WaitAsync();
        try
        {
            _ramStore?.Dispose();
            if (_directory is { } dir)
                TryDeleteDirectory(dir);
        }
        finally { _gate.Release(); }
        _gate.Dispose();
    }

    private static Process Launch(string executable, string directory, IEnumerable<string> arguments, bool stdout)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = stdout, RedirectStandardError = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new CaptureException("Could not start FFmpeg.");
    }

    private static Process LaunchWithStdin(string executable, string directory, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = false, RedirectStandardError = true
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new CaptureException("Could not start FFmpeg.");
    }

    private static async Task TerminateAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
        }
    }

    public static async Task<string> ReadErrorsAsync(Process process)
    {
        var messages = new Queue<string>();
        while (await process.StandardError.ReadLineAsync() is { } line)
            if (!string.IsNullOrWhiteSpace(line))
            {
                messages.Enqueue(line.Length <= 400 ? line : line[..400]);
                if (messages.Count > 9)
                    messages.Dequeue();
            }
        return string.Join(Environment.NewLine, messages);
    }

    internal sealed record Segment(string File, double Start, double End)
    {
        public static Segment Parse(string line)
        {
            var fields = line.Split(',');
            if (fields is not [var file, var start, var end] || file.Length != 15 ||
                !file.StartsWith("part", StringComparison.Ordinal) || !file.EndsWith(".ts", StringComparison.Ordinal) ||
                !int.TryParse(file.AsSpan(4, 8), NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                !double.TryParse(start, CultureInfo.InvariantCulture, out var startTime) ||
                !double.TryParse(end, CultureInfo.InvariantCulture, out var endTime) ||
                !double.IsFinite(startTime) || !double.IsFinite(endTime) || endTime <= startTime)
                throw new CaptureException("Could not read replay segment timing.");
            return new Segment(file, startTime, endTime);
        }
    }
}
