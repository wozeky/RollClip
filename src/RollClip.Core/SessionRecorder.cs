using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace RollClip.Core;

public enum SessionFinalizeStage
{
    StoppingEncoder,
    Remuxing,
    Verifying
}

public readonly record struct SessionFinalizeProgress(SessionFinalizeStage Stage, double Fraction)
{
    public double OverallFraction
    {
        get
        {
            if (BloodEngine.IsActive)
                return BloodNative.rcb_session_finalize_fraction((int)Stage, Fraction);
            var clamped = double.IsFinite(Fraction) ? Math.Clamp(Fraction, 0, 1) : 0;
            return Stage switch
            {
                SessionFinalizeStage.StoppingEncoder => clamped * 0.10,
                SessionFinalizeStage.Remuxing => 0.10 + clamped * 0.85,
                SessionFinalizeStage.Verifying => 0.95 + clamped * 0.05,
                _ => clamped
            };
        }
    }
}

public sealed record SessionMetadata(
    Guid Id,
    string Name,
    string? Game,
    bool SeparateMicrophone,
    DateTimeOffset StartedAtUtc,
    double[]? Bookmarks = null);

public sealed record RecoverableSession(
    string PartialPath,
    string DestinationPath,
    long Bytes,
    DateTime LastWriteUtc,
    SessionMetadata? Metadata);

public sealed record SessionRecordingResult(string FilePath, TimeSpan Duration, long Bytes);

public sealed class SessionFinalizeException(
    string message,
    string? recoverablePartialPath = null,
    Exception? innerException = null) : CaptureException(message, innerException)
{
    public string? RecoverablePartialPath { get; } = recoverablePartialPath;
}

/// <summary>
/// Continuous crash-safe full-session MP4 recorder.
/// Streams directly to a fragmented MP4 (+frag_keyframe+empty_moov+default_base_moof)
/// so even an unexpected power loss, cancellation, remux failure, or game crash preserves
/// playable footage up to the last flushed keyframe for automatic recovery.
/// </summary>
public sealed class SessionRecorder : IAsyncDisposable
{
    public const string PartialExtension = ".session.partial";
    private const int MaxScannedBoxes = 65_536;
    private static readonly TimeSpan DefaultGracefulStopTimeout = TimeSpan.FromSeconds(30);

    private readonly string _ffmpeg;
    private readonly string _outputPath;
    private readonly string _partialPath;
    private readonly Process _process;
    private readonly Task _readProgress;
    private readonly Task<string> _readErrors;
    private readonly Func<string, string, string, double, IProgress<double>?, CancellationToken, Task> _remuxAsync;
    private readonly TimeSpan _gracefulStopTimeout;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long _recordedMicroseconds;
    private int _stopping;
    private int _disposed;

    public long StartedAtTimestamp { get; } = Stopwatch.GetTimestamp();
    public Task Completion => _completion.Task;
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(StartedAtTimestamp);
    public TimeSpan RecordedDuration => TimeSpan.FromMicroseconds(Volatile.Read(ref _recordedMicroseconds));
    public bool IsStopping => Volatile.Read(ref _stopping) != 0;
    public string PartialPath => _partialPath;

    public SessionRecorder(
        string ffmpeg,
        string destinationPath,
        IReadOnlyList<string> inputs,
        IReadOnlyList<string> encodingArguments,
        SessionMetadata? metadata = null)
        : this(ffmpeg, destinationPath, inputs, encodingArguments, LaunchInteractive, metadata, remuxAsync: null, gracefulStopTimeout: null) { }

    internal SessionRecorder(
        string ffmpeg,
        string destinationPath,
        IReadOnlyList<string> inputs,
        IReadOnlyList<string> encodingArguments,
        Func<string, string, IEnumerable<string>, Process> launch,
        SessionMetadata? metadata = null,
        Func<string, string, string, double, IProgress<double>?, CancellationToken, Task>? remuxAsync = null,
        TimeSpan? gracefulStopTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        _ffmpeg = ffmpeg;
        _outputPath = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(_outputPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(dir);
        _partialPath = AllocatePartialPath(_outputPath);
        _remuxAsync = remuxAsync ?? RemuxFaststartAsync;
        _gracefulStopTimeout = gracefulStopTimeout ?? DefaultGracefulStopTimeout;

        if (metadata is not null)
            TryWriteMetadata(_partialPath, metadata);

        var args = BuildArguments(inputs, encodingArguments, _partialPath);
        try
        {
            _process = launch(ffmpeg, dir, args);
        }
        catch
        {
            TryDeleteFile(MetadataPathFor(_partialPath));
            throw;
        }

        if (OperatingSystem.IsWindows())
        {
            try { _process.PriorityClass = ProcessPriorityClass.BelowNormal; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
        }
        _readErrors = ReplayRecorder.ReadErrorsAsync(_process);
        _readProgress = WatchProgressAsync();
    }

    public static string MetadataPathFor(string partialPath) => partialPath + ".meta.json";

    public void SaveMetadata(SessionMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        TryWriteMetadata(_partialPath, metadata);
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
            "-flush_packets", "1",
            "-movflags", "+frag_keyframe+empty_moov+default_base_moof",
            "-f", "mp4", partialOutputPath
        ]);
        return args;
    }

    public Task WaitUntilReadyAsync(CancellationToken cancellationToken) =>
        _ready.Task.WaitAsync(cancellationToken);

    public async Task<SessionRecordingResult> StopAsync(
        CancellationToken cancellationToken = default,
        IProgress<SessionFinalizeProgress>? progress = null)
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0)
            throw new InvalidOperationException("Session recording is already stopping.");

        var remuxPath = _outputPath + "." + Guid.NewGuid().ToString("N") + ".faststart.mp4";
        try
        {
            progress?.Report(new SessionFinalizeProgress(SessionFinalizeStage.StoppingEncoder, 0));

            try
            {
                if (!_process.HasExited)
                {
                    await _process.StandardInput.WriteLineAsync("q".AsMemory(), cancellationToken);
                    await _process.StandardInput.FlushAsync(cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                await TerminateProcessAsync();
                await AwaitWatchersSafeAsync();
                throw;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ObjectDisposedException) { }

            try
            {
                using var graceful = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                graceful.CancelAfter(_gracefulStopTimeout);
                await _process.WaitForExitAsync(graceful.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // Encoder took too long to flush; terminate so we still preserve all previously flushed fragments.
                await TerminateProcessAsync();
            }
            catch (OperationCanceledException)
            {
                await TerminateProcessAsync();
                await AwaitWatchersSafeAsync();
                throw;
            }

            var stderr = await AwaitWatchersSafeAsync();
            progress?.Report(new SessionFinalizeProgress(SessionFinalizeStage.StoppingEncoder, 1));

            if (!IsRecoverableFragmentedMp4(_partialPath))
            {
                throw new CaptureException("Full-session recording file was not created. " + stderr);
            }

            // Remux the crash-safe fragmented MP4 into a standard +faststart MP4 with full mvhd/stss seek tables.
            // Never delete _partialPath until the remuxed MP4 is verified and moved to _outputPath.
            var recorded = RecordedDuration.TotalSeconds;
            var expectedSeconds = recorded > 0.25 ? recorded : EstimateFragmentedDurationSeconds(_partialPath);
            if (expectedSeconds <= 0)
                expectedSeconds = Math.Max(0, Elapsed.TotalSeconds);

            progress?.Report(new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, 0));
            var remuxProgress = progress is null
                ? null
                : new Progress<double>(fraction =>
                    progress.Report(new SessionFinalizeProgress(SessionFinalizeStage.Remuxing, Math.Clamp(fraction, 0, 1))));

            try
            {
                await _remuxAsync(_ffmpeg, _partialPath, remuxPath, expectedSeconds, remuxProgress, cancellationToken);
                progress?.Report(new SessionFinalizeProgress(SessionFinalizeStage.Verifying, 0.5));

                var duration = VerifyRemux(_partialPath, remuxPath, recorded);

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(remuxPath, _outputPath, overwrite: false);
                TryDeletePartialAndMetadata(_partialPath);
                progress?.Report(new SessionFinalizeProgress(SessionFinalizeStage.Verifying, 1));
                var bytes = new FileInfo(_outputPath).Length;
                return new SessionRecordingResult(_outputPath, duration, bytes);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SessionFinalizeException)
            {
                throw;
            }
            catch (Exception error) when (error is CaptureException or IOException or UnauthorizedAccessException or Win32Exception)
            {
                var preserved = IsRecoverableFragmentedMp4(_partialPath) ? _partialPath : null;
                throw new SessionFinalizeException(
                    preserved is not null
                        ? "Could not finalize full-session MP4; the recoverable raw recording was preserved. " + error.Message
                        : error.Message,
                    preserved,
                    error);
            }
        }
        finally
        {
            TryDeleteFile(remuxPath);
        }
    }

    public static bool IsRecoverableFragmentedMp4(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) || ClipStore.HasSymbolicLinkAncestor(full))
                return false;

            if (BloodEngine.IsActive)
            {
                var pathBytes = System.Text.Encoding.UTF8.GetBytes(full);
                return BloodNative.rcb_mp4_is_recoverable_fmp4(ref pathBytes[0], (nuint)pathBytes.Length) == 1;
            }

            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length < 256)
                return false;

            var hasFtyp = false;
            var hasMoov = false;
            var hasMdat = false;
            long position = 0;
            var boxes = 0;
            Span<byte> header = stackalloc byte[8];
            Span<byte> ext = stackalloc byte[8];

            while (position + 8 <= stream.Length && boxes++ < MaxScannedBoxes)
            {
                stream.Position = position;
                if (stream.Read(header) < 8)
                    break;

                ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
                long headerSize = 8;
                if (size == 1)
                {
                    if (position + 16 > stream.Length || stream.Read(ext) < 8)
                        break;
                    size = BinaryPrimitives.ReadUInt64BigEndian(ext);
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    size = (ulong)(stream.Length - position);
                }

                if (size < (ulong)headerSize)
                    break;

                var type = header[4..8];
                if (type.SequenceEqual("ftyp"u8))
                {
                    if (position + (long)size > stream.Length)
                        break;
                    hasFtyp = true;
                }
                else if (type.SequenceEqual("moov"u8))
                {
                    if (position + (long)size > stream.Length)
                        break;
                    hasMoov = true;
                }
                else if (type.SequenceEqual("mdat"u8))
                {
                    // Even a partially-written trailing mdat may contain complete NALs; require at least one prior or non-empty mdat.
                    var availablePayload = Math.Min(stream.Length - position, (long)Math.Min(size, (ulong)long.MaxValue)) - headerSize;
                    if (availablePayload > 0)
                        hasMdat = true;
                }

                if (hasFtyp && hasMoov && hasMdat)
                    return true;

                if (size > (ulong)(stream.Length - position))
                    break;
                position += (long)size;
            }

            return hasFtyp && hasMoov && hasMdat;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    public static IReadOnlyList<RecoverableSession> FindRecoverableSessions(string directory, DateTime? olderThanUtc = null)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory) || ClipStore.HasSymbolicLinkAncestor(directory))
            return [];

        var results = new List<RecoverableSession>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            };

            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("*.partial", options))
            {
                if (!IsSessionPartialFileName(file.Name))
                    continue;
                if (olderThanUtc is { } cutoff && file.LastWriteTimeUtc > cutoff)
                    continue;
                if (!IsRecoverableFragmentedMp4(file.FullName))
                    continue;

                var destination = ResolveRecoveredDestinationPath(file.FullName);
                var metadata = TryReadMetadata(file.FullName);
                results.Add(new RecoverableSession(file.FullName, destination, file.Length, file.LastWriteTimeUtc, metadata));
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("FindRecoverableSessions failed: " + error.Message);
        }

        results.Sort((a, b) => a.LastWriteUtc.CompareTo(b.LastWriteUtc));
        return results;
    }

    public static async Task<SessionRecordingResult> RecoverSessionAsync(
        string ffmpeg,
        string partialPath,
        string? destinationPath = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ffmpeg);
        ArgumentException.ThrowIfNullOrWhiteSpace(partialPath);

        var fullPartial = Path.GetFullPath(partialPath);
        if (!IsRecoverableFragmentedMp4(fullPartial))
            throw new CaptureException("The partial session recording is missing or unreadable.");

        var resolvedDestination = string.IsNullOrWhiteSpace(destinationPath)
            ? ResolveRecoveredDestinationPath(fullPartial)
            : Path.GetFullPath(destinationPath);
        if (Path.GetDirectoryName(resolvedDestination) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        if (File.Exists(resolvedDestination))
            resolvedDestination = MakeUniqueDestinationPath(resolvedDestination);

        var remuxPath = resolvedDestination + "." + Guid.NewGuid().ToString("N") + ".faststart.mp4";
        try
        {
            var expectedSeconds = EstimateFragmentedDurationSeconds(fullPartial);
            if (expectedSeconds <= 0 && Mp4.ReadDuration(fullPartial) is { } readDur)
                expectedSeconds = readDur.TotalSeconds;

            await RemuxFaststartAsync(ffmpeg, fullPartial, remuxPath, expectedSeconds, progress, cancellationToken);
            var duration = VerifyRemux(fullPartial, remuxPath, expectedSeconds);

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(remuxPath, resolvedDestination, overwrite: false);
            TryDeletePartialAndMetadata(fullPartial);
            progress?.Report(1);
            var bytes = new FileInfo(resolvedDestination).Length;
            return new SessionRecordingResult(resolvedDestination, duration, bytes);
        }
        finally
        {
            // Never delete fullPartial on failure/cancellation; only delete the incomplete remux output.
            TryDeleteFile(remuxPath);
        }
    }

    internal static bool IsSessionPartialFileName(string fileName)
    {
        if (fileName.EndsWith(PartialExtension, StringComparison.OrdinalIgnoreCase))
            return true;

        // Also match legacy PR #67 session partials (<name>.mp4.<32-hex>.partial) while excluding plain <name>.mp4.partial
        // created by ReplayRecorder.SaveAsync (which is a regular non-fragmented faststart temp file).
        if (!fileName.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
            return false;
        var withoutPartial = fileName[..^".partial".Length];
        var dot = withoutPartial.LastIndexOf('.');
        if (dot <= 4)
            return false;
        var token = withoutPartial[(dot + 1)..];
        var baseName = withoutPartial[..dot];
        return token.Length == 32 &&
            token.All(char.IsAsciiHexDigit) &&
            baseName.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase);
    }

    internal static string ResolveRecoveredDestinationPath(string partialPath)
    {
        var full = Path.GetFullPath(partialPath);
        string candidate;
        if (full.EndsWith(PartialExtension, StringComparison.OrdinalIgnoreCase))
        {
            candidate = full[..^PartialExtension.Length];
        }
        else if (full.EndsWith(".partial", StringComparison.OrdinalIgnoreCase))
        {
            var withoutPartial = full[..^".partial".Length];
            var dot = withoutPartial.LastIndexOf('.');
            candidate = dot > 0 && withoutPartial[..dot].EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                ? withoutPartial[..dot]
                : withoutPartial;
        }
        else
        {
            candidate = full;
        }

        if (!candidate.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
            candidate += ".mp4";

        return File.Exists(candidate) ? MakeUniqueDestinationPath(candidate) : candidate;
    }

    // A successful stream copy can still stop at the first damaged fragment.
    internal static TimeSpan VerifyRemux(string source, string output, double reportedSeconds)
    {
        var fragments = ScanFragments(source, requireComplete: true);
        var expected = Math.Max(fragments, reportedSeconds);
        var video = Mp4.ReadVideoInfo(output);
        var videoTime = Mp4.ReadVideoTrackDuration(output);
        if (fragments <= 0 || video is null || video.Duration.TotalSeconds < 0.25 ||
            videoTime is null || videoTime.Value.TotalSeconds + 0.25 < fragments ||
            !double.IsFinite(expected) || video.Duration.TotalSeconds + 0.25 < expected)
            throw new CaptureException("Incomplete session or shortened video. The raw recording was preserved.");

        var requiredAudio = Math.Max(Mp4.CountAudioTracks(source),
            TryReadMetadata(source)?.SeparateMicrophone == true ? 2 : 0);
        if (Mp4.CountAudioTracks(output) < requiredAudio)
            throw new CaptureException("Missing session audio track. The raw recording was preserved.");
        return video.Duration;
    }

    internal static double EstimateFragmentedDurationSeconds(string path) =>
        ScanFragments(path, requireComplete: false);

    private static double ScanFragments(string path, bool requireComplete)
    {
        try
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full) || ClipStore.HasSymbolicLinkAncestor(full))
                return 0;

            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            uint primaryTrackId = 0;
            uint primaryTimescale = 0;
            uint defaultSampleDuration = 0;
            ulong totalTicks = 0;

            var awaitingPayload = false;
            long position = 0;
            var boxes = 0;
            Span<byte> header = stackalloc byte[8];
            Span<byte> ext = stackalloc byte[8];

            while (position + 8 <= stream.Length && boxes++ < MaxScannedBoxes)
            {
                stream.Position = position;
                if (stream.Read(header) < 8)
                    break;
                ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
                long headerSize = 8;
                if (size == 1)
                {
                    if (position + 16 > stream.Length || stream.Read(ext) < 8)
                        break;
                    size = BinaryPrimitives.ReadUInt64BigEndian(ext);
                    headerSize = 16;
                }
                else if (size == 0)
                {
                    if (requireComplete)
                        return 0;
                    size = (ulong)(stream.Length - position);
                }

                if (size < (ulong)headerSize || size > (ulong)(stream.Length - position))
                    break;

                var boxStart = position + headerSize;
                var boxEnd = position + (long)size;
                var type = header[4..8];

                if (requireComplete)
                {
                    if (awaitingPayload)
                    {
                        if (!type.SequenceEqual("mdat"u8) || boxEnd <= boxStart)
                            return 0;
                        awaitingPayload = false;
                    }
                    else if (type.SequenceEqual("moof"u8))
                        awaitingPayload = true;
                    else if (!type.SequenceEqual("ftyp"u8) && !type.SequenceEqual("moov"u8) &&
                             !type.SequenceEqual("mfra"u8) && !type.SequenceEqual("free"u8) &&
                             !type.SequenceEqual("sidx"u8))
                        return 0;
                }
                if (type.SequenceEqual("moov"u8) && primaryTimescale == 0)
                {
                    ReadPrimaryVideoTrackDefaults(stream, boxStart, boxEnd, ref primaryTrackId, ref primaryTimescale, ref defaultSampleDuration);
                }
                else if (type.SequenceEqual("moof"u8) && primaryTrackId != 0 && primaryTimescale != 0)
                {
                    totalTicks += ReadFragmentTrackDurationTicks(stream, boxStart, boxEnd, primaryTrackId, defaultSampleDuration);
                }

                position = boxEnd;
            }

            if (requireComplete && (position != stream.Length || awaitingPayload))
                return 0;
            if (primaryTimescale == 0 || totalTicks == 0)
                return 0;
            var seconds = (double)totalTicks / primaryTimescale;
            return double.IsFinite(seconds) && seconds > 0 ? seconds : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return 0;
        }
    }

    private static void ReadPrimaryVideoTrackDefaults(
        Stream stream, long start, long end, ref uint trackId, ref uint timescale, ref uint defaultSampleDuration)
    {
        var pos = start;
        Span<byte> header = stackalloc byte[8];
        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) < 8)
                break;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || pos + size > end)
                break;
            var type = header[4..8];
            var boxStart = pos + 8;
            var boxEnd = pos + size;

            if (type.SequenceEqual("trak"u8) && trackId == 0)
            {
                if (TryReadVideoTrackInfo(stream, boxStart, boxEnd, out var foundTrackId, out var foundScale))
                {
                    trackId = foundTrackId;
                    timescale = foundScale;
                }
            }
            else if (type.SequenceEqual("mvex"u8))
            {
                ReadTrexDefaults(stream, boxStart, boxEnd, trackId, ref defaultSampleDuration);
            }
            pos = boxEnd;
        }
    }

    private static bool TryReadVideoTrackInfo(Stream stream, long start, long end, out uint trackId, out uint timescale)
    {
        trackId = 0;
        timescale = 0;
        var isVideo = false;
        var pos = start;
        Span<byte> header = stackalloc byte[8];
        Span<byte> word4 = stackalloc byte[4];
        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) < 8)
                break;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || pos + size > end)
                break;
            var type = header[4..8];
            var boxStart = pos + 8;
            var boxEnd = pos + size;

            if (type.SequenceEqual("tkhd"u8) && boxEnd - boxStart >= 24)
            {
                stream.Position = boxStart;
                var version = stream.ReadByte();
                var idOffset = version == 1 ? 20 : 12;
                if (boxEnd - boxStart >= idOffset + 4)
                {
                    stream.Position = boxStart + idOffset;
                    if (stream.Read(word4) == 4)
                        trackId = BinaryPrimitives.ReadUInt32BigEndian(word4);
                }
            }
            else if (type.SequenceEqual("mdia"u8))
            {
                var mPos = boxStart;
                while (mPos + 8 <= boxEnd)
                {
                    stream.Position = mPos;
                    if (stream.Read(header) < 8)
                        break;
                    var mSize = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
                    if (mSize < 8 || mPos + mSize > boxEnd)
                        break;
                    var mType = header[4..8];
                    var mStart = mPos + 8;
                    var mEnd = mPos + mSize;
                    if (mType.SequenceEqual("mdhd"u8) && mEnd - mStart >= 16)
                    {
                        stream.Position = mStart;
                        var version = stream.ReadByte();
                        var scaleOffset = version == 1 ? 20 : 12;
                        if (mEnd - mStart >= scaleOffset + 4)
                        {
                            stream.Position = mStart + scaleOffset;
                            if (stream.Read(word4) == 4)
                                timescale = BinaryPrimitives.ReadUInt32BigEndian(word4);
                        }
                    }
                    else if (mType.SequenceEqual("hdlr"u8) && mEnd - mStart >= 12)
                    {
                        stream.Position = mStart + 8;
                        if (stream.Read(word4) == 4 && word4.SequenceEqual("vide"u8))
                            isVideo = true;
                    }
                    mPos = mEnd;
                }
            }

            pos = boxEnd;
        }
        return isVideo && trackId != 0 && timescale != 0;
    }

    private static void ReadTrexDefaults(Stream stream, long start, long end, uint targetTrackId, ref uint defaultSampleDuration)
    {
        var pos = start;
        Span<byte> header = stackalloc byte[8];
        Span<byte> payload = stackalloc byte[20];
        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) < 8)
                break;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || pos + size > end)
                break;
            if (header[4..8].SequenceEqual("trex"u8) && size >= 28)
            {
                stream.Position = pos + 8;
                if (stream.Read(payload) == 20)
                {
                    var tid = BinaryPrimitives.ReadUInt32BigEndian(payload[4..8]);
                    if (targetTrackId == 0 || tid == targetTrackId)
                    {
                        defaultSampleDuration = BinaryPrimitives.ReadUInt32BigEndian(payload[12..16]);
                        return;
                    }
                }
            }
            pos += size;
        }
    }

    private static ulong ReadFragmentTrackDurationTicks(Stream stream, long start, long end, uint targetTrackId, uint trexDefaultDuration)
    {
        ulong sum = 0;
        var pos = start;
        Span<byte> header = stackalloc byte[8];
        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) < 8)
                break;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || pos + size > end)
                break;
            if (header[4..8].SequenceEqual("traf"u8))
                sum += ReadTrafDurationTicks(stream, pos + 8, pos + size, targetTrackId, trexDefaultDuration);
            pos += size;
        }
        return sum;
    }

    private static ulong ReadTrafDurationTicks(Stream stream, long start, long end, uint targetTrackId, uint trexDefaultDuration)
    {
        uint trafTrackId = 0;
        var sampleDuration = trexDefaultDuration;
        ulong ticks = 0;
        var pos = start;
        Span<byte> header = stackalloc byte[8];
        Span<byte> word = stackalloc byte[4];

        while (pos + 8 <= end)
        {
            stream.Position = pos;
            if (stream.Read(header) < 8)
                break;
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size < 8 || pos + size > end)
                break;
            var type = header[4..8];
            var boxStart = pos + 8;
            var boxEnd = pos + size;

            if (type.SequenceEqual("tfhd"u8) && boxEnd - boxStart >= 8)
            {
                stream.Position = boxStart;
                if (stream.Read(word) == 4)
                {
                    var flags = BinaryPrimitives.ReadUInt32BigEndian(word) & 0x00FF_FFFF;
                    if (stream.Read(word) == 4)
                    {
                        trafTrackId = BinaryPrimitives.ReadUInt32BigEndian(word);
                        var cursor = boxStart + 8;
                        if ((flags & 0x000001) != 0) cursor += 8; // base-data-offset
                        if ((flags & 0x000002) != 0) cursor += 4; // sample-description-index
                        if ((flags & 0x000008) != 0 && cursor + 4 <= boxEnd)
                        {
                            stream.Position = cursor;
                            if (stream.Read(word) == 4)
                                sampleDuration = BinaryPrimitives.ReadUInt32BigEndian(word);
                        }
                    }
                }
            }
            else if (type.SequenceEqual("trun"u8) && trafTrackId == targetTrackId && boxEnd - boxStart >= 8)
            {
                stream.Position = boxStart;
                if (stream.Read(word) == 4)
                {
                    var flags = BinaryPrimitives.ReadUInt32BigEndian(word) & 0x00FF_FFFF;
                    if (stream.Read(word) == 4)
                    {
                        var sampleCount = BinaryPrimitives.ReadUInt32BigEndian(word);
                        var cursor = boxStart + 8;
                        if ((flags & 0x000001) != 0) cursor += 4; // data-offset
                        if ((flags & 0x000004) != 0) cursor += 4; // first-sample-flags

                        var hasDuration = (flags & 0x000100) != 0;
                        var entryBytes =
                            (hasDuration ? 4 : 0) +
                            ((flags & 0x000200) != 0 ? 4 : 0) +
                            ((flags & 0x000400) != 0 ? 4 : 0) +
                            ((flags & 0x000800) != 0 ? 4 : 0);

                        if (!hasDuration)
                        {
                            ticks += (ulong)sampleCount * sampleDuration;
                        }
                        else if (entryBytes > 0 && sampleCount <= 60_000 && cursor + (long)sampleCount * entryBytes <= boxEnd)
                        {
                            for (uint i = 0; i < sampleCount; i++)
                            {
                                stream.Position = cursor + (long)i * entryBytes;
                                if (stream.Read(word) != 4)
                                    break;
                                ticks += BinaryPrimitives.ReadUInt32BigEndian(word);
                            }
                        }
                    }
                }
            }

            pos = boxEnd;
        }

        return ticks;
    }

    internal static async Task RemuxFaststartAsync(
        string ffmpeg,
        string fragmentedSource,
        string destination,
        double expectedSeconds,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-progress", "pipe:1",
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
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
        });

        var errTask = mux.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            string? line;
            while ((line = await mux.StandardOutput.ReadLineAsync(cancellationToken)) is not null)
            {
                if (TryReadProgressMicroseconds(line, out var us) && progress is not null)
                {
                    var fraction = expectedSeconds > 0.1
                        ? Math.Clamp(us / (expectedSeconds * 1_000_000.0), 0, 0.99)
                        : Math.Clamp((1.0 - 1.0 / (1.0 + us / 30_000_000.0)) * 0.95, 0, 0.95);
                    progress.Report(fraction);
                }
            }

            await mux.WaitForExitAsync(cancellationToken);
            var err = await errTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (mux.ExitCode != 0)
                throw new CaptureException("Could not finalize full-session MP4. " + err.Trim());
        }
        catch (OperationCanceledException)
        {
            try { if (!mux.HasExited) mux.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception or ObjectDisposedException) { }
            try
            {
                using var exitWait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await mux.WaitForExitAsync(exitWait.Token);
            }
            catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or ObjectDisposedException) { }
            try { await errTask; }
            catch (Exception error) when (error is not OutOfMemoryException) { }
            throw;
        }
    }

    private static bool TryReadProgressMicroseconds(string line, out long microseconds)
    {
        if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
            long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) &&
            us >= 0)
        {
            microseconds = us;
            return true;
        }
        if (line.StartsWith("out_time_ms=", StringComparison.Ordinal) &&
            long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var msUs) &&
            msUs >= 0)
        {
            microseconds = msUs;
            return true;
        }
        microseconds = 0;
        return false;
    }

    private static string AllocatePartialPath(string outputPath)
    {
        var preferred = outputPath + PartialExtension;
        return !File.Exists(preferred)
            ? preferred
            : outputPath + "." + Guid.NewGuid().ToString("N") + PartialExtension;
    }

    private static string MakeUniqueDestinationPath(string candidate)
    {
        var dir = Path.GetDirectoryName(candidate) ?? Environment.CurrentDirectory;
        var stem = Path.GetFileNameWithoutExtension(candidate);
        var ext = Path.GetExtension(candidate);
        for (var i = 1; i <= 999; i++)
        {
            var next = Path.Combine(dir, i == 1 ? $"{stem}-recovered{ext}" : $"{stem}-recovered-{i}{ext}");
            if (!File.Exists(next))
                return next;
        }
        return Path.Combine(dir, $"{stem}-{Guid.NewGuid():N}{ext}");
    }

    private static void TryWriteMetadata(string partialPath, SessionMetadata metadata)
    {
        try { AtomicJson.Write(MetadataPathFor(partialPath), metadata); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.WriteLine("Could not write session metadata sidecar: " + error.Message);
        }
    }

    private static SessionMetadata? TryReadMetadata(string partialPath)
    {
        var metaPath = MetadataPathFor(partialPath);
        if (!File.Exists(metaPath) || ClipStore.HasSymbolicLinkAncestor(metaPath))
            return null;
        try { return AtomicJson.Read<SessionMetadata>(metaPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Trace.WriteLine("Could not read session metadata sidecar: " + error.Message);
            return null;
        }
    }

    private static void TryDeletePartialAndMetadata(string partialPath)
    {
        TryDeleteFile(partialPath);
        TryDeleteFile(MetadataPathFor(partialPath));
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

    private async Task<string> AwaitWatchersSafeAsync()
    {
        try { await _readProgress; }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try { return await _readErrors; }
        catch (Exception error) when (error is not OutOfMemoryException) { return ""; }
    }

    private async Task WatchProgressAsync()
    {
        try
        {
            string? line;
            while ((line = await _process.StandardOutput.ReadLineAsync()) is not null)
            {
                if (TryReadProgressMicroseconds(line, out var us))
                {
                    Volatile.Write(ref _recordedMicroseconds, us);
                    if (us > 0)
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
        await AwaitWatchersSafeAsync();
        _process.Dispose();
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
