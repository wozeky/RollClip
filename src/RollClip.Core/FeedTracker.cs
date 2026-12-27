namespace RollClip.Core;

// C# adaptations of ROIConfig, _white_text_mask and _find_own_name_side from
// akiakihiro-dev/valorant-clipmaker (MIT, see docs/licenses/AutoKills.txt).
public static class FeedGeometry
{
    public static (int Width, int Height, int Top) Region(int width, int height)
    {
        // Use a centered HUD reference width for the proportions even on ultrawide displays.
        var reference = Math.Min(width, (int)Math.Round(height * 16d / 9));
        return ((int)(reference * 0.3121), (int)(height * 0.28), (int)(height * 0.07));
    }

    public static bool KillerSide(double center, int width) => width - center > 0.13 * width / 0.3121;

    public static bool IsLetter(int red, int green, int blue)
    {
        int value = Math.Max(red, Math.Max(green, blue));
        int minimum = Math.Min(red, Math.Min(green, blue));
        return value > 180 && (value - minimum) * 255 < 60 * value;
    }
}

// Online adaptation of detect_own_kill_windows. A row must persist for 300 ms.
// Track victims independently of row position, falling back to count when OCR is incomplete.
public sealed class FeedTracker
{
    private string[]? _confirmed;
    private string[]? _candidate;
    private long _since;
    private long _last;
    private readonly Dictionary<string, long> _recent = new(StringComparer.Ordinal);

    public int Observe(IEnumerable<string> victims, long now)
    {
        var rows = victims.Take(6).Order(StringComparer.Ordinal).ToArray();
        if (now < _last || now - _last > 2500)
        {
            _candidate = _confirmed = null;
            _recent.Clear();
        }
        _last = now;
        if (_candidate is null || !_candidate.SequenceEqual(rows))
        {
            _candidate = rows;
            _since = now;
            return 0;
        }
        var before = _confirmed;
        if (now - _since < (before?.Length > rows.Length ? 650 : 300)) return 0;
        foreach (var key in _recent.Where(p => now - p.Value > 2200).Select(p => p.Key).ToArray())
            _recent.Remove(key);
        int kills = 0;
        if (before is not null)
        {
            if (before.Contains("") || rows.Contains(""))
                kills = Math.Max(0, rows.Length - before.Length);
            else
                kills = rows.Distinct().Count(v => !_recent.ContainsKey(v) && !before.Contains(v));
        }
        foreach (var victim in rows)
            if (victim.Length > 0) _recent[victim] = now;
        _confirmed = rows;
        return kills;
    }
}
