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

// The recorded scoreboard shows personal K/D/A. Ignore team totals, timers and
// ambiguous OCR. Establish a fresh baseline after cuts or prolonged gaps.
public sealed class RecordedKda
{
    private static readonly System.Text.RegularExpressions.Regex Score = new(
        @"(?<![0-9/])([0-9]{1,2})\s*/\s*[0-9]{1,2}\s*/\s*[0-9]{1,2}(?![0-9/])",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private int? _last, _candidate;
    private long _since, _seen;

    public int Observe(string text, long ms)
    {
        if (ms < _seen || ms - _seen > 2500) _last = _candidate = null;
        var matches = Score.Matches(text);
        if (matches.Count != 1)
        {
            _candidate = null;
            return 0;
        }
        _seen = ms;
        int kills = int.Parse(matches[0].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        if (_candidate != kills)
        {
            _candidate = kills;
            _since = ms;
            return 0;
        }
        if (ms - _since < 300) return 0;
        int delta = kills - (_last ?? kills);
        _last = kills;
        return delta is >= 1 and <= 5 ? delta : 0;
    }
}

public static class RecordedHud
{
    public const int Width = 640, Height = 360;

    public static bool CanScan(string game, string alias) =>
        game == "LoL" || (game is "CS2" or "VALORANT" && alias.Count(char.IsLetterOrDigit) >= 3);

    public static bool IsCsName(int r, int g, int b, bool gold) => gold
        ? r > 155 && g > 120 && b + 38 < r && b + 16 < g
        : b > 160 && g > 110 && r + 32 < b;

    public static double[] MergeMarkers(IEnumerable<double> saved, IEnumerable<double> found, double duration)
    {
        var result = saved.ToList();
        foreach (double time in found)
        {
            if (result.Count >= 100) break;
            if (time >= 0 && time < duration && result.All(x => Math.Abs(x - time) >= 0.25)) result.Add(time);
        }
        return [.. result.Order()];
    }
}
