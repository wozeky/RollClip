namespace RollClip.Core;

public sealed class UploadQueue : IDisposable
{
    private const int MaxAttempts = 3;
    private readonly ClipStore _store;
    private readonly Dictionary<Provider, IUploadProvider> _providers;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly Func<int> _speedLimit;
    private readonly object _activeGate = new();
    private Guid? _activeId;
    private CancellationTokenSource? _activeUpload;
    private int _disposed;
    private int _running;

    public UploadQueue(ClipStore store, IEnumerable<IUploadProvider> providers, Func<int> speedLimit)
    {
        _store = store;
        _providers = providers.ToDictionary(provider => provider.Id);
        _speedLimit = speedLimit;
    }

    public event Action<Clip>? Changed;
    public event Action<Guid, double>? Progress;

    public Clip? Enqueue(Guid id, Provider provider, Provider? fallback = null, bool renew = false)
    {
        if (!_providers.ContainsKey(provider))
            throw new ArgumentOutOfRangeException(nameof(provider));
        if (fallback is { } other && (other == provider || !_providers.ContainsKey(other)))
            throw new ArgumentOutOfRangeException(nameof(fallback));
        var clip = _store.Change(id, current =>
            current.LocalRemovedAt is null &&
            (current.State is UploadState.Local or UploadState.Failed or UploadState.Cancelled ||
             (renew && current.State == UploadState.Uploaded))
                ? current with
                {
                    State = UploadState.Queued,
                    Provider = provider,
                    Attempts = 0,
                    NextAttempt = null,
                    Error = null,
                    FallbackProvider = fallback,
                    ShareUrl = renew ? null : current.ShareUrl,
                    Timing = renew ? null : current.Timing,
                    LinkExpiresAt = renew ? null : current.LinkExpiresAt
                }
                : null);
        if (clip is not null)
        {
            Changed?.Invoke(clip);
            Signal();
        }
        return clip;
    }

    public bool IsActive(Guid id)
    {
        lock (_activeGate)
            return _activeId == id;
    }

    public bool Cancel(Guid id)
    {
        var clip = _store.Change(id, current => current.State is UploadState.Queued or UploadState.Uploading
            ? current with { State = UploadState.Cancelled, Error = null, NextAttempt = null, FallbackProvider = null } : null);
        if (clip is null)
            return false;
        CancellationTokenSource? toCancel = null;
        lock (_activeGate)
        {
            if (_activeId == id)
                toCancel = _activeUpload;
        }
        if (toCancel is not null)
        {
            try { toCancel.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        Changed?.Invoke(clip);
        Signal();
        return true;
    }

    public void Signal()
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        try { _wake.Release(); }
        catch (Exception error) when (error is SemaphoreFullException or ObjectDisposedException) { }
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            throw new InvalidOperationException("Upload queue worker is already running.");
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var now = DateTimeOffset.UtcNow;
                var queued = _store.Snapshot().Where(clip => clip.State == UploadState.Queued)
                    .OrderBy(clip => clip.NextAttempt ?? DateTimeOffset.MinValue).ThenBy(clip => clip.CreatedAt)
                    .FirstOrDefault();
                if (queued is not null && (queued.NextAttempt is null || queued.NextAttempt <= now))
                    await UploadAsync(queued.Id, cancellationToken);
                else
                {
                    var wait = queued?.NextAttempt - now ?? TimeSpan.FromMinutes(1);
                    if (wait < TimeSpan.Zero)
                        wait = TimeSpan.Zero;
                    await _wake.WaitAsync(wait > TimeSpan.FromMinutes(1) ? TimeSpan.FromMinutes(1) : wait,
                        cancellationToken);
                }
            }
        }
        finally { Volatile.Write(ref _running, 0); }
    }

    private async Task UploadAsync(Guid id, CancellationToken cancellationToken)
    {
        using var active = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        lock (_activeGate)
        {
            _activeId = id;
            _activeUpload = active;
        }
        try { await UploadCoreAsync(id, active.Token, cancellationToken); }
        finally
        {
            lock (_activeGate)
            {
                _activeUpload = null;
                _activeId = null;
            }
        }
    }

    private async Task UploadCoreAsync(Guid id, CancellationToken uploadToken, CancellationToken cancellationToken)
    {
        var clip = _store.Change(id, current => current.State == UploadState.Queued
            ? current with { State = UploadState.Uploading, Attempts = current.Attempts + 1, NextAttempt = null, Error = null }
            : null);
        if (clip is null)
            return;
        Changed?.Invoke(clip);
        try
        {
            if (!_providers.TryGetValue(clip.Provider, out var provider))
                throw new UploadException("Upload service not found.");
            var progress = new CallbackProgress(percent => Progress?.Invoke(id, percent));
            var uploaded = await provider.UploadAsync(clip.FilePath, _speedLimit(), progress, uploadToken);
            Update(id, current => current with
            {
                State = UploadState.Uploaded,
                ShareUrl = uploaded.ShareUrl.AbsoluteUri,
                FallbackProvider = null,
                Timing = uploaded.Timing,
                LinkExpiresAt = clip.Provider == Provider.Litterbox ? DateTimeOffset.UtcNow.AddHours(24) : null,
                Error = null,
                NextAttempt = null
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Update(id, current => current with
            {
                State = UploadState.Failed,
                NextAttempt = null,
                Error = "Upload interrupted while closing the app."
            });
            throw;
        }
        catch (OperationCanceledException) when (uploadToken.IsCancellationRequested) { }
        catch (UploadException error) when (error.RejectedForCapacity &&
            clip.FallbackProvider is { } fallback && fallback != clip.Provider && _providers.ContainsKey(fallback))
        {
            Update(id, current => current with
            {
                State = UploadState.Queued,
                Provider = fallback,
                FallbackProvider = null,
                Attempts = 0,
                NextAttempt = null,
                Error = error.Message + " Fallback service queued."
            });
        }
        catch (Exception error) when (error is UploadException or HttpRequestException or IOException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            var retry = error is HttpRequestException or OperationCanceledException
                || error is UploadException { Retryable: true };
            var canRetry = retry && clip.Attempts < MaxAttempts;
            DateTimeOffset? nextAttempt = null;
            if (canRetry)
            {
                var exponent = Math.Clamp(clip.Attempts - 1, 0, 10);
                var delay = TimeSpan.FromSeconds(5 * Math.Pow(2, exponent));
                if (error is UploadException { RetryAfter: { } requested } && requested > delay)
                    delay = requested > TimeSpan.FromDays(30) ? TimeSpan.FromDays(30) : requested;
                nextAttempt = DateTimeOffset.UtcNow + delay;
            }
            var message = error is UploadException ? error.Message : error switch
            {
                HttpRequestException => "Could not connect to the upload service.",
                OperationCanceledException => "Upload timed out.",
                _ => "Could not read the local video file."
            };
            Update(id, current => current with
            {
                State = canRetry ? UploadState.Queued : UploadState.Failed,
                Error = message,
                NextAttempt = nextAttempt
            });
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Update(id, current => current with
            {
                State = UploadState.Failed,
                NextAttempt = null,
                Error = "Upload attempt failed."
            });
        }
    }

    private void Update(Guid id, Func<Clip, Clip> update)
    {
        if (_store.Change(id, item => item.State == UploadState.Uploading ? update(item) : null) is { } clip)
            Changed?.Invoke(clip);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _wake.Dispose();
    }

    private sealed class CallbackProgress(Action<double> callback) : IProgress<double>
    {
        public void Report(double value) => callback(value);
    }
}
