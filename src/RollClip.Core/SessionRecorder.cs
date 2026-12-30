using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public sealed record SessionRecordingResult(string FilePath, TimeSpan Duration, long Bytes);

/// <summary>
/// Continuous crash-safe full-session MP4 recorder.
/// Streams directly to a fragmented MP4 (+frag_keyframe+empty_moov+default_base_moof)
/// so even an unexpected power loss or game crash preserves playable footage up to the last keyframe.
/// </summary>
public sealed class SessionRecorder : IAsyncDisposable
{
    private readonly string _ffmpeg;
    private readonly string _outputPath;
    private readonly string _partialPath;
    private readonly Process _process;
    private readonly Task _readProgress;
    private readonly Task<string> _readErrors;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _recordedMicroseconds;
    private int _stopping;
    private int _disposed;
    private bool _finalized;

    public long StartedAtTimestamp { get; } = Stopwatch.GetTimestamp();
    public Task Completion => _completion.Task;
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(StartedAtTimestamp);
    public TimeSpan RecordedDuration => TimeSpan.FromMicroseconds(Volatile.Read(ref _recordedMicroseconds));
    public bool IsStopping => Volatile.Read(ref _stopping) != 0;

    public SessionRecorder(string ffmpeg, string destinationPath, IReadOnlyList<string> inputs, IReadOnlyList<string> encodingArguments)
        : this(ffmpeg, destinationPath, inputs, encodingArguments, LaunchInteractive) { }

    internal SessionRecorder(
        string ffmpeg,
        string destinationPath,
        IReadOnlyList<string> inputs,
        IReadOnlyList<string> encodingArguments,
        Func<string, string, IEnumerable<string>, Process> launch)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        _ffmpeg = ffmpeg;
        _outputPath = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(_outputPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(dir);
        _partialPath = _outputPath + "." + Guid.NewGuid().ToString("N") + ".partial";

        var args = BuildArguments(inputs, encodingArguments, _partialPath);
        _process = launch(ffmpeg, dir, args);
        if (OperatingSystem.IsWindows())
        {
            try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        }
        _readErrors = ReplayRecorder.ReadErrorsAsync(_process);
        _readProgress = WatchProgressAsync();
    }

    internal static IReadOnlyList<string> BuildArguments(
        IReadOnlyList<string> inputs,
        IReadOnlyList<string> encodingArguments,
        string partialOutputPath)
    {
        var args = new List<string>(inputs.Count + encodingArguments.Count + 16)
        {
            "-hide_banner", "-loglevel", "error", "-y", "-progress", "pipe:1"
        };
        args.AddRange(inputs);
        args.AddRange(encodingArguments);
        args.AddRange([
            "-movflags", "+frag_keyframe+empty_moov+default_base_moof",
            "-f", "mp4", partialOutputPath
        ]);
        return args;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        _ready.Task.WaitAsync(cancellationToken);

    public async Task<SessionRecordingResult> StopAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0)
            throw new InvalidOperationException("Session recording is already stopping.");

        var remuxPath = _outputPath + "." + Guid.NewGuid().ToString("N") + ".faststart.mp4";
        try
        {
            try
            {
                if (!_process.HasExited)
                {
                    await _process.StandardInput.WriteLineAsync("q".AsMemory(), cancellationToken);
                    await _process.StandardInput.FlushAsync(cancellationToken);
                }
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException) { }

            try
            {
                using var graceful = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                graceful.CancelAfter(TimeSpan.FromSeconds(10));
                await _process.WaitForExitAsync(graceful.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await TerminateProcessAsync();
            }

            try { await _readProgress; }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            var stderr = await _readErrors;

            if (!File.Exists(_partialPath) || new FileInfo(_partialPath).Length < 256)
                throw new CaptureException("Full-session recording file was not created. " + stderr);

            // Remux the crash-safe fragmented MP4 into a standard +faststart MP4 with full mvhd/stss seek tables.
            await RemuxFaststartAsync(_ffmpeg, _partialPath, remuxPath, cancellationToken);

            var duration = Mp4.ReadDuration(remuxPath);
            if (duration is null || duration.Value.TotalSeconds < 0.25)
                throw new CaptureException("Full-session recording was incomplete or unreadable. " + stderr);

            File.Move(remuxPath, _outputPath, overwrite: true);
            _finalized = true;
            TryDeleteFile(_partialPath);
            var bytes = new FileInfo(_outputPath).Length;
            return new SessionRecordingResult(_outputPath, duration.Value, bytes);
        }
        finally
        {
            TryDeleteFile(remuxPath);
            if (!_finalized)
                TryDeletePartial();
        }
    }

    private static async Task RemuxFaststartAsync(string ffmpeg, string fragmentedSource, string destination, CancellationToken cancellationToken)
    {
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y",
            "-protocol_whitelist", "file", "-i", fragmentedSource,
            "-map", "0:v:0", "-map", "0:a?", "-c", "copy",
            "-movflags", "+faststart", "-f", "mp4", destination
        })
        {
            psi.ArgumentList.Add(arg);
        }
        using var mux = Process.Start(psi) ?? throw new CaptureException("Could not finalize full-session MP4.");
        if (OperatingSystem.IsWindows())
        {
            try { mux.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        }
        using var kill = cancellationToken.Register(() =>
        {
            try { if (!mux.HasExited) mux.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
        });
        var errTask = mux.StandardError.ReadToEndAsync(CancellationToken.None);
        await mux.WaitForExitAsync(cancellationToken);
        var err = await errTask;
        cancellationToken.ThrowIfCancellationRequested();
        if (mux.ExitCode != 0)
            throw new CaptureException("Could not finalize full-session MP4. " + err.Trim());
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

    private async Task WatchProgressAsync()
    {
        try
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) is not null)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) &&
                    us >= 0)
                {
                    Volatile.Write(ref _recordedMicroseconds, us);
                    if (us > 0)
                        _ready.TrySetResult();
                }
                else if (line.StartsWith("out_time_ms=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var msUs) &&
                    msUs >= 0)
                {
                    Volatile.Write(ref _recordedMicroseconds, msUs);
                    if (msUs > 0)
                        _ready.TrySetResult();
                }
                else if (line.StartsWith("frame=", StringComparison.Ordinal) &&
                    int.TryParse(line.AsSpan(6).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var frames) &&
                    frames > 0)
                {
                    _ready.TrySetResult();
                }
                else if (line == "progress=continue")
                {
                    _ready.TrySetResult();
                }
            }

            await _process.WaitForExitAsync();
            var errorText = await _readErrors;

            if (Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _disposed) != 0)
            {
                _ready.TrySetException(new CaptureException("Session recording stopped before first frame."));
                _completion.TrySetResult();
                return;
            }

            var message = string.IsNullOrWhiteSpace(errorText)
                ? $"Session recording stopped unexpectedly (exit code {_process.ExitCode})."
                : errorText.Trim();
            var ex = new CaptureException(message);
            _ready.TrySetException(ex);
            _completion.TrySetException(ex);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            var ex = error as CaptureException ?? new CaptureException(error.Message);
            _ready.TrySetException(ex);
            if (Volatile.Read(ref _stopping) != 0 || Volatile.Read(ref _disposed) != 0)
                _completion.TrySetResult();
            else
                _completion.TrySetException(ex);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        Volatile.Write(ref _stopping, 1);
        await TerminateProcessAsync();
        try { await _readProgress; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { await _readErrors; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        _process.Dispose();
        if (!_finalized)
            TryDeletePartial();
    }

    private async Task TerminateProcessAsync()
    {
        try
        {
            if (!_process.HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _process.WaitForExitAsync(timeout.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
    }

    private void TryDeletePartial()
    {
        try
        {
            if (File.Exists(_partialPath))
                File.Delete(_partialPath);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine(error.Message);
        }
    }

    private static Process LaunchInteractive(string executable, string directory, IEnumerable<string> arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in arguments)
            info.ArgumentList.Add(arg);
        return Process.Start(info) ?? throw new CaptureException("Could not start FFmpeg for session recording.");
    }
}
