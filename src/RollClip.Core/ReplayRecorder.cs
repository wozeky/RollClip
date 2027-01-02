using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RollClip.Core;

public class CaptureException(string message, Exception? innerException = null) : Exception(message, innerException);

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
    private static readonly long FallbackRetryCooldownTicks = Stopwatch.Frequency * 15;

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
    private int _seconds;
    private int _capacitySeconds;
    private volatile bool _roundBuffer;
    public void SetRoundBuffer(bool enabled) => _roundBuffer = enabled;
    public int TargetSeconds => Volatile.Read(ref _seconds);
    public int CapacitySeconds => Volatile.Read(ref _capacitySeconds);
    public bool IsHistoryFilled =>
        BufferedDuration is { } duration && duration.TotalSeconds >= Math.Max(1, TargetSeconds) - 1.5;
    private int Retention => _roundBuffer ? Math.Max(TargetSeconds, AceTracker.RoundSeconds) : TargetSeconds;

    /// <summary>
    /// Updates replay target duration live without restarting the encoder.
    /// Shrinking or staying within existing capacity applies immediately.
    /// Growing beyond capacity applies immediately on Disk or on RAM if budget headroom allows;
    /// returns false when a RAM cap would prevent full requested history (caller may keep pending or fallback to disk).
    /// </summary>
    public bool TryUpdateDuration(int newSeconds, long? newRamBudgetBytes = null)
    {
        if (newSeconds <= 0 || Volatile.Read(ref _disposed) != 0)
            return false;
        var currentCap = Volatile.Read(ref _capacitySeconds);
        if (newSeconds <= currentCap || _ramStore is null || _diskFallbackActive)
        {
            Volatile.Write(ref _seconds, newSeconds);
            if (newSeconds > currentCap)
                Volatile.Write(ref _capacitySeconds, newSeconds);
            return true;
        }
        if (newRamBudgetBytes is { } budget && _ramStore.TryGrowBudget(budget))
        {
            Volatile.Write(ref _seconds, newSeconds);
            Volatile.Write(ref _capacitySeconds, newSeconds);
            return true;
        }
        return false;
    }
    private readonly Func<string, string, IEnumerable<string>, bool, Process> _launch;
    private readonly Func<string, string, IEnumerable<string>, Process> _launchWithStdin;
    private readonly Func<string, RamSegment, CancellationToken, Task<long>> _writeSegmentFile;
    private readonly RamSegmentStore? _ramStore;
    private readonly Func<SystemMemorySnapshot?>? _memoryProbe;
    private readonly Action<ReplayBufferNotice>? _onNotice;
    private readonly ReplayBufferPlan _plan;
    private volatile ReplayBufferStorage _activeStorage;
    private volatile ReplayBufferReason _storageReason;
    private volatile bool _diskFallbackActive;
    private int _pressureStreak;
    private Task _migration = Task.CompletedTask;
    private long _droppedSegments;
    public long DroppedSegments => Interlocked.Read(ref _droppedSegments);
    private long _fallbackRetryNotBefore;
    private long _tempDiskBytesWritten;
    private int _activeSaves;
    private readonly TaskCompletionSource _savesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BufferSnapshot? _buffer;
    private readonly CancellationTokenSource _disposeCts = new();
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
        (Stopwatch.GetElapsedTime(buffer.UpdatedAt) <= TimeSpan.FromSeconds(4) ||
         (buffer.RamSequence.HasValue && !Volatile.Read(ref _migration).IsCompleted))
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
        Func<string, string, IEnumerable<string>, Process>? launchWithStdin = null,
        Func<string, RamSegment, CancellationToken, Task<long>>? writeSegmentFile = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        _ffmpeg = ffmpeg;
        _cacheRoot = cache;
        _seconds = seconds;
        _capacitySeconds = seconds;
        _launch = launch ?? Launch;
        _launchWithStdin = launchWithStdin ?? LaunchWithStdin;
        _writeSegmentFile = writeSegmentFile ?? WriteSegmentFileAsync;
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
                _disposeCts.Dispose();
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
                _disposeCts.Dispose();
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

                // Reserve headroom for this read. Only backpressure the pipe when the
                // migration pins would otherwise make the writer discard an entire GOP.
                if (!_migration.IsCompleted && store.BytesInUse + read + store.BlockSize > store.BudgetBytes)
                    await _migration;
                if (!_diskFallbackActive && store.WriterBlockedByPins())
                {
                    StartMigration(store, store.BudgetBytes);
                    await _migration;
                }
                if (_migration.IsFaulted)
                    await _migration;
                while (_diskFallbackActive && Volatile.Read(ref _activeSaves) > 0 &&
                       store.BytesInUse + read + store.BlockSize > store.BudgetBytes)
                    await Task.Delay(10, _disposeCts.Token);
                completed.Clear();
                var droppedBefore = segmenter.DroppedSegments;
                segmenter.Feed(readBuffer.AsSpan(0, read), completed.Add);

                var index = 0;
                try
                {
                    var dropped = segmenter.DroppedSegments - droppedBefore;
                    if (dropped > 0)
                    {
                        Interlocked.Add(ref _droppedSegments, dropped);
                        Trace.WriteLine($"Replay dropped {dropped} segment(s) because the writer could not rent a block.");
                        StartMigration(store, ReplayBufferPlanner.MinimumUsableRamBudgetBytes);
                    }

                    while (index < completed.Count)
                    {
                        if (Volatile.Read(ref _disposed) != 0)
                            break;

                        var segment = completed[index++];
                        await _gate.WaitAsync();
                        try
                        {
                            if (!_diskFallbackActive)
                            {
                                if (!store.CommitSegment(segment, Retention))
                                    continue;
                                if (store.GetWindowSummary() is { } summary)
                                    Volatile.Write(ref _buffer, new BufferSnapshot(
                                        segment.ClosedTimestamp, TimeSpan.FromSeconds(summary.BufferedSeconds),
                                        $"ram:{segment.Sequence}", segment.Duration, segment.Sequence));
                                _ready.TrySetResult();
                                EvaluateMemoryPressure(store);
                                continue;
                            }
                        }
                        finally { _gate.Release(); }
                        await WriteFallbackSegmentToDiskAsync(segment, store);
                    }
                }
                finally
                {
                    // Return writer blocks for any completed segment not yet transferred to store/disk.
                    for (var i = index; i < completed.Count; i++)
                    {
                        var orphan = completed[i];
                        if (orphan.Blocks.Count > 0 && !orphan.Released)
                            store.ReturnUnusedWriterBlocks(orphan.Blocks);
                    }
                    completed.Clear();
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
        finally
        {
            await _migration;
        }
    }

    private void StartMigration(RamSegmentStore store, long targetBudget)
    {
        if (_diskFallbackActive || !_migration.IsCompleted || Volatile.Read(ref _disposed) != 0 ||
            Stopwatch.GetTimestamp() < _fallbackRetryNotBefore)
            return;
        Volatile.Write(ref _migration, Task.Run(async () =>
        {
            if (!await TransitionToDiskFallbackAsync(ReplayBufferReason.MemoryPressureFallback))
            {
                var safeBudget = Math.Max(targetBudget, ReplayBufferPlanner.MinimumUsableRamBudgetBytes);
                if (safeBudget < store.BudgetBytes)
                    store.ShrinkBudget(safeBudget);
            }
        }));
    }

    private void EvaluateMemoryPressure(RamSegmentStore store)
    {
        if (!_migration.IsCompleted || _diskFallbackActive || _memoryProbe is null || Volatile.Read(ref _disposed) != 0)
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
                StartMigration(store, targetBudget);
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

    private async Task<bool> TransitionToDiskFallbackAsync(ReplayBufferReason reason)
    {
        if (_diskFallbackActive || _ramStore is not { } store || Volatile.Read(ref _disposed) != 0)
            return false;

        var now = Stopwatch.GetTimestamp();
        if (now < _fallbackRetryNotBefore)
            return false;

        string dir;
        try
        {
            dir = Directory.CreateDirectory(Path.Combine(_cacheRoot, Guid.NewGuid().ToString("N"))).FullName;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _fallbackRetryNotBefore = now + FallbackRetryCooldownTicks;
            Trace.WriteLine(error.Message);
            return false;
        }

        // Only this worker writes the snapshot. The reader keeps committing to RAM
        // while slow I/O is in flight. Publish only the current, fully copied window.
        var copied = new Dictionary<long, Segment>();
        long totalFlushedBytes = 0;
        var committed = false;
        try
        {
            while (Volatile.Read(ref _disposed) == 0)
            {
                using var batch = store.PinAllSnapshot();
                var live = batch.Segments.Select(s => s.Sequence).ToHashSet();
                foreach (var stale in copied.Keys.Where(id => !live.Contains(id)).ToArray())
                {
                    TryDeleteFile(Path.Combine(dir, copied[stale].File));
                    copied.Remove(stale);
                }
                foreach (var part in batch.Segments)
                {
                    if (copied.ContainsKey(part.Sequence))
                        continue;
                    _disposeCts.Token.ThrowIfCancellationRequested();
                    var file = FormattableString.Invariant($"part{part.Sequence:D8}.ts");
                    totalFlushedBytes += await _writeSegmentFile(Path.Combine(dir, file), part, _disposeCts.Token);
                    copied.Add(part.Sequence, new Segment(file, part.StartSeconds, part.EndSeconds,
                        part.StartPts90k, part.VideoPid, part.PmtPid));
                }

                await _gate.WaitAsync(_disposeCts.Token);
                try
                {
                    if (Volatile.Read(ref _disposed) != 0)
                        return false;
                    using var latest = store.PinAllSnapshot();
                    if (latest.Segments.Count != copied.Count ||
                        latest.Segments.Any(s => !copied.ContainsKey(s.Sequence)))
                        continue;

                    foreach (var part in latest.Segments)
                        _segments.Enqueue(copied[part.Sequence]);
                    _directory = dir;
                    _diskFallbackActive = true;
                    _storageReason = reason;
                    _activeStorage = ReplayBufferStorage.DiskFallback;
                    if (latest.Segments.Count > 0)
                    {
                        var last = latest.Segments[^1];
                        Volatile.Write(ref _buffer, new BufferSnapshot(last.ClosedTimestamp,
                            TimeSpan.FromSeconds(Math.Max(0, last.EndSeconds - _segments.Peek().Start)),
                            Path.Combine(dir, copied[last.Sequence].File), last.Duration));
                        store.EvictThrough(last.Sequence);
                    }
                    // Existing F8 pins still count against the budget until released.
                    store.SetStagingBudget(64L << 20);
                    Interlocked.Add(ref _tempDiskBytesWritten, totalFlushedBytes);
                    committed = true;
                    break;
                }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _fallbackRetryNotBefore = Stopwatch.GetTimestamp() + FallbackRetryCooldownTicks;
            Trace.WriteLine("Disk fallback failed. Retaining RAM history: " + error.Message);
            return false;
        }
        finally
        {
            if (!committed)
                TryDeleteDirectory(dir);
        }

        if (!committed)
            return false;
        store.TrimPool();
        EmitNotice(ReplayBufferStorage.DiskFallback, reason);
        return true;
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
            written = await _writeSegmentFile(fullPath, ramSegment, _disposeCts.Token);
        }
        catch (OperationCanceledException) when (Volatile.Read(ref _disposed) != 0)
        {
            TryDeleteFile(fullPath);
            return;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            TryDeleteFile(fullPath);
            throw new CaptureException("Could not write fallback replay segment to disk. " + error.Message);
        }
        finally
        {
            store.ReturnUnusedWriterBlocks(ramSegment.Blocks);
            store.TrimPool();
        }
        Interlocked.Add(ref _tempDiskBytesWritten, written);

        var diskSegment = new Segment(
            fileName,
            ramSegment.StartSeconds,
            ramSegment.EndSeconds,
            ramSegment.StartPts90k,
            ramSegment.VideoPid,
            ramSegment.PmtPid);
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

    private static async Task<long> WriteSegmentFileAsync(string path, RamSegment segment, CancellationToken cancellationToken)
    {
        long written = 0;
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read,
            PooledBlockAllocator.DefaultBlockSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (!segment.StartsWithPat && segment.PsiHeader.Length > 0)
        {
            await stream.WriteAsync(segment.PsiHeader, cancellationToken);
            written += segment.PsiHeader.Length;
        }
        for (var i = 0; i < segment.ChunkCount; i++)
        {
            var chunk = segment.GetChunk(i);
            await stream.WriteAsync(chunk, cancellationToken);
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
        var useFallbackPipe = false;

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
                ramPin = _ramStore.PinSelected(Retention, requestedSeconds ?? TargetSeconds);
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
                selectedDisk = SelectSegments(_segments, Retention, requestedSeconds ?? TargetSeconds).ToList();
                if (selectedDisk.Count == 0)
                    throw new CaptureException("Wait for the first replay segment to finish.");
                foreach (var part in selectedDisk)
                    _pinnedSegments[part.File] = _pinnedSegments.GetValueOrDefault(part.File) + 1;
                _activeSaves++;
                diskDir = _directory!;
                useFallbackPipe = _diskFallbackActive;
                if (!useFallbackPipe)
                    manifestPath = Path.Combine(diskDir, $"clip-{Guid.NewGuid():N}.ffconcat");
            }
        }
        finally { _gate.Release(); }

        if (ramPin is not null)
            return await SaveFromRamAsync(ramPin, destination, outputPath, cancellationToken);

        if (useFallbackPipe)
            return await SaveFromDiskFallbackPipeAsync(selectedDisk!, diskDir!, destination, outputPath, cancellationToken);

        return await SaveFromDiskAsync(selectedDisk!, diskDir!, manifestPath!, destination, outputPath, cancellationToken);
    }

    public async Task<string> CaptureScreenshotAsync(string destinationPng, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var outputPath = Path.GetFullPath(destinationPng);
        if (Path.GetDirectoryName(outputPath) is { Length: > 0 } outputDir)
            Directory.CreateDirectory(outputDir);

        Segment? selectedDisk = null;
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
                ramPin = _ramStore.PinSelected(Retention, 1);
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
                selectedDisk = _segments.Last();
                _pinnedSegments[selectedDisk.File] = _pinnedSegments.GetValueOrDefault(selectedDisk.File) + 1;
                _activeSaves++;
                diskDir = _directory!;
            }
        }
        finally { _gate.Release(); }

        var temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".partial";
        var temporaryClaimed = false;
        try
        {
            using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            temporaryClaimed = true;

            if (ramPin is not null)
            {
                var latestOnly = new[] { ramPin.Segments[^1] };
                var workDir = Path.GetDirectoryName(outputPath) ?? Environment.CurrentDirectory;
                using var extract = _launchWithStdin(_ffmpeg, workDir,
                    ["-hide_banner", "-loglevel", "error", "-y", "-protocol_whitelist", "pipe,file",
                    "-f", "mpegts", "-i", "pipe:0",
                    "-map", "0:v:0", "-frames:v", "1", "-f", "image2", "-vcodec", "png", temporary]);
                var errors = ReadErrorsAsync(extract);
                var writeTask = WritePinnedSegmentsToPipeAsync(latestOnly, extract.StandardInput.BaseStream, cancellationToken);
                try { await Task.WhenAll(writeTask, extract.WaitForExitAsync(cancellationToken)); }
                catch (OperationCanceledException)
                {
                    await TerminateAsync(extract);
                    try { await writeTask; } catch (Exception error) when (error is IOException or OperationCanceledException or ObjectDisposedException) { }
                    await errors;
                    throw;
                }
                var errorText = await errors;
                cancellationToken.ThrowIfCancellationRequested();
                if (extract.ExitCode != 0)
                    throw new CaptureException("Could not capture screenshot. " + errorText);
            }
            else
            {
                var segmentPath = Path.Combine(diskDir!, selectedDisk!.File);
                using var extract = _launch(_ffmpeg, diskDir!,
                    ["-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-protocol_whitelist", "file",
                    "-i", segmentPath,
                    "-map", "0:v:0", "-frames:v", "1", "-f", "image2", "-vcodec", "png", temporary], false);
                var errors = ReadErrorsAsync(extract);
                try { await extract.WaitForExitAsync(cancellationToken); }
                catch (OperationCanceledException)
                {
                    await TerminateAsync(extract);
                    await errors;
                    throw;
                }
                var errorText = await errors;
                cancellationToken.ThrowIfCancellationRequested();
                if (extract.ExitCode != 0)
                    throw new CaptureException("Could not capture screenshot. " + errorText);
            }

            if (!IsValidPng(temporary))
                throw new CaptureException("Screenshot PNG was incomplete or unreadable.");

            File.Move(temporary, outputPath, overwrite: true);
            temporaryClaimed = false;
            return destinationPng;
        }
        finally
        {
            if (temporaryClaimed)
                TryDeleteFile(temporary);
            if (ramPin is not null)
            {
                ramPin.Dispose();
                await DecrementActiveSavesAsync();
            }
            else if (selectedDisk is not null && diskDir is not null)
            {
                await UnpinSegmentsAsync([selectedDisk], diskDir);
            }
        }
    }

    internal static bool IsValidPng(string path)
    {
        try
        {
            var header = new byte[8];
            using var stream = File.OpenRead(path);
            if (stream.Length < 24 || stream.Read(header, 0, 8) < 8)
                return false;
            ReadOnlySpan<byte> pngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
            return header.AsSpan().SequenceEqual(pngSignature);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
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
                ["-hide_banner", "-loglevel", "error", "-y", "-xerror", "-protocol_whitelist", "pipe,file",
                "-f", "mpegts", "-i", "pipe:0",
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
        var buffer = ArrayPool<byte>.Shared.Rent(PooledBlockAllocator.DefaultBlockSize);
        try
        {
            for (var index = 0; index < selected.Count; index++)
            {
                var part = selected[index];
                await using var file = new FileStream(Path.Combine(diskDir, part.File), FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete, PooledBlockAllocator.DefaultBlockSize,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

                if (index == 0 && part.StartPts90k >= 0 && part.VideoPid >= 0)
                {
                    await WriteStreamAlignedAsync(file, part.StartPts90k, part.VideoPid, part.PmtPid, stdin, cancellationToken);
                    continue;
                }

                int read;
                while ((read = await file.ReadAsync(buffer.AsMemory(0, PooledBlockAllocator.DefaultBlockSize), cancellationToken)) > 0)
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
            ArrayPool<byte>.Shared.Return(buffer);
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
                ["-hide_banner", "-loglevel", "error", "-y", "-xerror", "-protocol_whitelist", "pipe,file",
                "-f", "mpegts", "-i", "pipe:0",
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

        using var aligner = new FirstSegmentAudioAligner(first.StartPts90k, first.VideoPid, first.PmtPid);
        for (var c = 0; c < first.ChunkCount; c++)
            await aligner.WriteChunkAsync(first.GetChunk(c), stdin, cancellationToken);
        await aligner.FlushAsync(stdin, cancellationToken);
    }

    private static async Task WriteStreamAlignedAsync(Stream source, long startPts90k, int videoPid, int pmtPid,
        Stream stdin, CancellationToken cancellationToken)
    {
        var readBuf = ArrayPool<byte>.Shared.Rent(PooledBlockAllocator.DefaultBlockSize);
        try
        {
            using var aligner = new FirstSegmentAudioAligner(startPts90k, videoPid, pmtPid);
            int read;
            while ((read = await source.ReadAsync(readBuf.AsMemory(0, PooledBlockAllocator.DefaultBlockSize), cancellationToken)) > 0)
                await aligner.WriteChunkAsync(readBuf.AsMemory(0, read), stdin, cancellationToken);
            await aligner.FlushAsync(stdin, cancellationToken);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuf);
        }
    }

    private sealed class FirstSegmentAudioAligner(long startPts90k, int videoPid, int pmtPid) : IDisposable
    {
        private const int PacketSize = MpegTsSegmenter.PacketSize;
        private const long LeadTolerance90k = 2_000; // ~22 ms (one 48 kHz AAC frame)
        private readonly byte[] _outBuf = ArrayPool<byte>.Shared.Rent(PooledBlockAllocator.DefaultBlockSize);
        private readonly byte[] _carry = new byte[PacketSize];
        private readonly HashSet<int> _alignedPid = [];
        private int _outUsed;
        private int _carryLen;
        private bool _returned;

        public async ValueTask WriteChunkAsync(ReadOnlyMemory<byte> chunk, Stream stdin, CancellationToken cancellationToken)
        {
            var offset = 0;
            if (_carryLen > 0)
            {
                var need = PacketSize - _carryLen;
                if (chunk.Length < need)
                {
                    chunk.Span.CopyTo(_carry.AsSpan(_carryLen));
                    _carryLen += chunk.Length;
                    return;
                }
                chunk.Span[..need].CopyTo(_carry.AsSpan(_carryLen));
                offset = need;
                _carryLen = 0;
                if (ShouldKeepPacket(_carry))
                {
                    if (_outUsed + PacketSize > PooledBlockAllocator.DefaultBlockSize)
                        await FlushAsync(stdin, cancellationToken);
                    _carry.CopyTo(_outBuf, _outUsed);
                    _outUsed += PacketSize;
                }
            }

            while (offset + PacketSize <= chunk.Length)
            {
                if (ShouldKeepPacket(chunk.Span.Slice(offset, PacketSize)))
                {
                    if (_outUsed + PacketSize > PooledBlockAllocator.DefaultBlockSize)
                        await FlushAsync(stdin, cancellationToken);
                    chunk.Span.Slice(offset, PacketSize).CopyTo(_outBuf.AsSpan(_outUsed, PacketSize));
                    _outUsed += PacketSize;
                }
                offset += PacketSize;
            }

            var rem = chunk.Length - offset;
            if (rem > 0)
            {
                chunk.Span[offset..].CopyTo(_carry);
                _carryLen = rem;
            }
        }

        public async ValueTask FlushAsync(Stream stdin, CancellationToken cancellationToken)
        {
            if (_outUsed > 0)
            {
                await stdin.WriteAsync(_outBuf.AsMemory(0, _outUsed), cancellationToken);
                _outUsed = 0;
            }
        }

        private bool ShouldKeepPacket(ReadOnlySpan<byte> pkt)
        {
            if (pkt[0] != 0x47)
                return true;
            var pid = ((pkt[1] & 0x1F) << 8) | pkt[2];
            if (pid == 0 || pid == pmtPid || pid == videoPid || pid == 0x11 || pid == 0x1FFF)
                return true;
            if (_alignedPid.Contains(pid))
                return true;

            // Drop orphan continuation packets (!pusi) before the first aligned PES start for this PID.
            var pusi = (pkt[1] & 0x40) != 0;
            if (!pusi)
                return false;

            if (MpegTsSegmenter.TryReadPacketPts90k(pkt, out var audioPts) &&
                MpegTsSegmenter.PtsDelta90k(audioPts, startPts90k) < -LeadTolerance90k)
            {
                return false;
            }

            _alignedPid.Add(pid);
            return true;
        }

        public void Dispose()
        {
            if (!_returned)
            {
                _returned = true;
                ArrayPool<byte>.Shared.Return(_outBuf);
            }
        }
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
        _disposeCts.Cancel();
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
        _disposeCts.Dispose();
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

    internal sealed record Segment(string File, double Start, double End, long StartPts90k = -1, int VideoPid = -1, int PmtPid = -1)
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
