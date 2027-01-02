namespace RollClip.Core;

public sealed record RecentClipItem(
    Guid ClipId,
    string FilePath,
    string GameLabel,
    TimeSpan Duration,
    long Sequence,
    DateTimeOffset CreatedAtUtc,
    bool IsSample = false);

/// <summary>
/// Session-only state for the compact "Last clip" strip on Home.
/// Uses stable clip IDs and monotonic sequence numbers so out-of-order completions cannot replace newer clips,
/// and never admits onboarding sample clips.
/// </summary>
public sealed class RecentClipStripState
{
    private long _nextSequence;
    private RecentClipItem? _current;
    private bool _interacting;

    public RecentClipItem? Current => _current;
    public bool IsInteracting => _interacting;
    public bool IsVisible => _current is not null;

    public long AllocateSequence() => Interlocked.Increment(ref _nextSequence);

    public bool RecordVerifiedClip(
        Guid clipId,
        string filePath,
        string gameLabel,
        TimeSpan duration,
        long sequence,
        DateTimeOffset createdAtUtc,
        bool isSample = false)
    {
        if (isSample || clipId == Guid.Empty || string.IsNullOrWhiteSpace(filePath))
            return false;
        if (_current is { } existing && sequence < existing.Sequence)
            return false;

        _current = new RecentClipItem(clipId, filePath, gameLabel, duration, sequence, createdAtUtc, IsSample: false);
        return true;
    }

    public bool ValidateFileExists(Func<string, bool> exists)
    {
        if (_current is not { } item)
            return false;
        if (exists(item.FilePath))
            return true;
        _current = null;
        return false;
    }

    public void ClearIfMatches(Guid clipId)
    {
        if (_current?.ClipId == clipId)
            _current = null;
    }

    public void Dismiss()
    {
        _current = null;
        _interacting = false;
    }

    public void SetInteracting(bool interacting) => _interacting = interacting;

    public bool ShouldAutoHide(DateTimeOffset nowUtc, TimeSpan timeout)
    {
        if (_current is not { } item || _interacting)
            return false;
        return nowUtc - item.CreatedAtUtc >= timeout;
    }
}
