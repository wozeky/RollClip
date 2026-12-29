using System.Globalization;

namespace RollClip.Core;

public static class ClipRange
{
    public static bool TryRead(string from, string to, double duration, out double start, out double end)
    {
        end = 0;
        if (!double.IsFinite(duration) || duration <= 0)
        {
            start = 0;
            return false;
        }
        if (!TrySeconds(from, out start) || !TrySeconds(to, out end) || start < 0 || end > duration + 0.001)
            return false;
        if (start == 0)
            start = 0;
        // The editor displays milliseconds, but the last frame can end between two ticks.
        end = Math.Min(end, duration);
        return end - start >= 0.25;
    }

    private static bool TrySeconds(string text, out double seconds)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            seconds = 0;
            return false;
        }
        return double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out seconds)
            && double.IsFinite(seconds);
    }
}
