using System.Diagnostics;

namespace RollClip.Core;

/// <summary>
/// Thread-safe ring of live in-game event markers dropped while recording (Steam Timeline style).
/// When a replay clip or full session is saved, markers inside the saved window are mapped
/// to exact relative seconds on the resulting MP4 timeline.
/// </summary>
public sealed class LiveMarkerTracker
{
    public const int MaxStoredMarkers = 256;
    public const double MinimumGapSeconds = 0.25;
    private readonly object _gate = new();
    private readonly List<long> _timestamps = [];

    public int Count
    {
        get { lock (_gate) return _timestamps.Count; }
    }

    public bool Mark(long? timestamp = null)
    {
        var now = timestamp ?? Stopwatch.GetTimestamp();
        lock (_gate)
        {
            if (_timestamps.Count > 0 && Stopwatch.GetElapsedTime(_timestamps[^1], now).TotalSeconds < MinimumGapSeconds)
                return false;
            _timestamps.Add(now);
            if (_timestamps.Count > MaxStoredMarkers)
                _timestamps.RemoveRange(0, _timestamps.Count - MaxStoredMarkers);
            return true;
        }
    }

    public double[] ExtractForClip(double clipDurationSeconds, long? saveTimestamp = null, double maxRetentionSeconds = 660)
    {
        if (!double.IsFinite(clipDurationSeconds) || clipDurationSeconds <= 0)
            return [];

        var now = saveTimestamp ?? Stopwatch.GetTimestamp();
        lock (_gate)
        {
            // Prune markers older than the maximum possible retention window.
            if (maxRetentionSeconds > 0)
            {
                _timestamps.RemoveAll(ts => Stopwatch.GetElapsedTime(ts, now).TotalSeconds > maxRetentionSeconds);
            }

            var markers = new List<double>();
            foreach (var ts in _timestamps)
            {
                var age = Stopwatch.GetElapsedTime(ts, now).TotalSeconds;
                if (age < -0.05 || age > clipDurationSeconds)
                    continue;
                var relative = Math.Round(Math.Clamp(clipDurationSeconds - Math.Max(0, age), 0, clipDurationSeconds), 2);
                if (markers.All(existing => Math.Abs(existing - relative) >= MinimumGapSeconds))
                    markers.Add(relative);
            }

            markers.Sort();
            return markers.ToArray();
        }
    }

    public double[] ExtractForSession(long sessionStartTimestamp, double clipDurationSeconds)
    {
        if (!double.IsFinite(clipDurationSeconds) || clipDurationSeconds <= 0)
            return [];

        lock (_gate)
        {
            var markers = new List<double>();
            foreach (var ts in _timestamps)
            {
                var elapsed = Stopwatch.GetElapsedTime(sessionStartTimestamp, ts).TotalSeconds;
                if (elapsed < 0 || elapsed > clipDurationSeconds + 0.25)
                    continue;
                var relative = Math.Round(Math.Clamp(elapsed, 0, clipDurationSeconds), 2);
                if (markers.All(existing => Math.Abs(existing - relative) >= MinimumGapSeconds))
                    markers.Add(relative);
            }

            markers.Sort();
            return markers.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
            _timestamps.Clear();
    }
}
