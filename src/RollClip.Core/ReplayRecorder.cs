using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace RollClip.Core;

public sealed class CaptureException(string message) : Exception(message);

public sealed class ReplayRecorder : IAsyncDisposable
{
    private readonly string _ffmpeg;
    private readonly string _directory;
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
    private int _activeSaves;
    private readonly TaskCompletionSource _savesDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BufferSnapshot? _buffer;
    private int _disposed;
    private sealed record BufferSnapshot(long UpdatedAt, TimeSpan Duration, string Path, double Length);

    // Only the newest finalized, validated segment is eligible. A slow
    // consumer skips older entries instead of accumulating capture work.
    public sealed record ReplaySample(string Path, long StartMs);
    public ReplaySample? LatestSample
    {
        get
        {
            var frame = Volatile.Read(ref _buffer);
            if (frame is null || Volatile.Read(ref _disposed) != 0) return null;
            var age = Stopwatch.GetElapsedTime(frame.UpdatedAt).TotalMilliseconds;
            if (age > 1500 || frame.Length is <= 0 or > 2) return null;
            return new(frame.Path, Environment.TickCount64 - (long)(age + frame.Length * 1000));
        }
    }

    public TimeSpan? LatestSegmentAge => Volatile.Read(ref _buffer) is { } snapshot
        ? Stopwatch.GetElapsedTime(snapshot.UpdatedAt) : null;

    public TimeSpan? BufferedDuration =>
        Volatile.Read(ref _buffer) is { } buffer &&
        Stopwatch.GetElapsedTime(buffer.UpdatedAt) <= TimeSpan.FromSeconds(4)
            ? buffer.Duration : null;

    public ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding)
        : this(ffmpeg, cache, seconds, inputs, encoding, launch: null)
    {
    }

    internal ReplayRecorder(string ffmpeg, string cache, int seconds, IEnumerable<string> inputs,
        IEnumerable<string> encoding, Func<string, string, IEnumerable<string>, bool, Process>? launch)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(seconds);
        _ffmpeg = ffmpeg;
        _seconds = seconds;
        _launch = launch ?? Launch;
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
    }

    public Task Completion => _readSegments;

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

    private async Task IndexSegmentsAsync()
    {
        try
        {
            while (await _process.StandardOutput.ReadLineAsync() is { } line)
            {
                var segment = Segment.Parse(line);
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
                        Path.Combine(_directory, segment.File), segment.End - segment.Start));
                }
                finally { _gate.Release(); }

                if (toDelete is not null)
                {
                    foreach (var file in toDelete)
                        TryDeleteFile(Path.Combine(_directory, file));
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

        List<Segment> selected;
        string manifestPath;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (_segments.Count == 0)
                throw new CaptureException("Wait for the first replay segment to finish.");
            if (BufferedDuration is null)
                throw new CaptureException("No new frames from the window. Restore the window.");
            selected = SelectSegments(_segments, Retention, requestedSeconds ?? _seconds).ToList();
            if (selected.Count == 0)
                throw new CaptureException("Wait for the first replay segment to finish.");
            foreach (var part in selected)
                _pinnedSegments[part.File] = _pinnedSegments.GetValueOrDefault(part.File) + 1;
            _activeSaves++;
            manifestPath = Path.Combine(_directory, $"clip-{Guid.NewGuid():N}.ffconcat");
        }
        finally { _gate.Release(); }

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

            using var mux = _launch(_ffmpeg, _directory,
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
            await UnpinSegmentsAsync(selected);
        }
    }

    private async Task UnpinSegmentsAsync(List<Segment> selected)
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
                TryDeleteFile(Path.Combine(_directory, file));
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
        try { TryDeleteDirectory(_directory); }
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

    internal static async Task<string> ReadErrorsAsync(Process process)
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
