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

// Track each visible opponent independently. A second kill shifting the first
// row downward must not restart the first row's confirmation timer.
public sealed class FeedTracker
{
    private readonly Dictionary<string, long> _pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _recent = new(StringComparer.Ordinal);
    private int? _baseline, _candidateCount;
    private bool _unknown;
    private long _last, _since;
    public long EventTime { get; private set; }

    public int Observe(IEnumerable<string> victims, long now)
    {
        if (now < _last || now - _last > 2500)
        {
            _baseline = _candidateCount = null;
            _unknown = false;
            _pending.Clear();
            _recent.Clear();
        }
        _last = now;
        var rows = victims.Take(6).ToArray();
        foreach (var key in _recent.Where(p => now - p.Value > 2500).Select(p => p.Key).ToArray())
            _recent.Remove(key);
        foreach (var key in _pending.Keys.Where(key => !rows.Contains(key)).ToArray()) _pending.Remove(key);

        if (_candidateCount != rows.Length)
        {
            _candidateCount = rows.Length;
            _since = now;
        }
        int? before = _baseline;
        bool stable = now - _since >= (before > rows.Length ? 650 : 300);
        bool incomplete = rows.Contains("");
        bool useCount = incomplete || _unknown;
        int hits = 0;
        EventTime = now;
        foreach (string name in rows.Where(x => x.Length > 0).Distinct())
        {
            if (_recent.ContainsKey(name))
            {
                _recent[name] = now;
                continue;
            }
            if (!_pending.TryGetValue(name, out var first))
            {
                _pending[name] = now;
                continue;
            }
            if (now - first < 300) continue;
            _pending.Remove(name);
            // A similar name alongside the original is a separate opponent.
            bool flicker = _recent.Keys.Any(old => !rows.Contains(old) && Similar(old, name));
            _recent[name] = now;
            if (before is null || useCount || flicker) continue;
            hits++;
            EventTime = Math.Min(EventTime, first);
        }
        if (stable)
        {
            if (useCount && before is int count && rows.Length > count)
            {
                hits = rows.Length - count;
                EventTime = _since;
            }
            _baseline = rows.Length;
            _unknown = incomplete;
        }
        return hits;
    }

    private static bool Similar(string a, string b)
    {
        if (Math.Min(a.Length, b.Length) < 5 || Math.Abs(a.Length - b.Length) > 1) return false;
        if (a.Length < b.Length) (a, b) = (b, a);
        int i = 0;
        while (i < b.Length && a[i] == b[i]) i++;
        return i == b.Length || a.AsSpan(i+1).SequenceEqual(b.AsSpan(a.Length == b.Length ? i+1 : i));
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
    public long EventTime => _since;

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
        // A transient digit drop (e.g. 12 -> 2 -> 12) must not
        // lower the baseline. A discontinuity starts a fresh baseline above.
        if (delta < 0 || delta > 5) return 0;
        _last = kills;
        return delta is >= 1 and <= 5 ? delta : 0;
    }
}

public static class RecordedHud
{
    public const int Width = 640, Height = 360;

    public static bool CanScan(string game, string alias) =>
        game == "LoL" || (game == "VALORANT" && string.IsNullOrWhiteSpace(alias)) || (game is "CS2" or "VALORANT" && alias.Count(char.IsLetterOrDigit) >= 3);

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

// The rolling recorder emits 188-byte MPEG-TS packets. Reuse a decoder only
// when a segment has one random-access video PES. Audio has its own flags.
public static class ReplayTransport
{
    public static bool HasSingleVideoStart(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length % 188 != 0) return false;
        int starts = 0;
        for (int i = 0; i < bytes.Length; i += 188)
        {
            var packet = bytes.Slice(i, 188);
            if (packet[0] != 0x47 || (packet[1] & 0x80) != 0) return false;
            if ((packet[1] & 0x40) == 0 || (packet[3] & 0x30) != 0x30 || packet[4] == 0 ||
                (packet[5] & 0x40) == 0) continue;
            int p = 5 + packet[4];
            if (p + 4 > 188) return false;
            if (packet[p] == 0 && packet[p+1] == 0 && packet[p+2] == 1 &&
                (packet[p+3] & 0xf0) == 0xe0 && ++starts > 1) return false;
        }
        return starts == 1;
    }
}

// Read some context on each side so a trim boundary doesn't become a fake
// baseline or prevent confirmation. Publish only events inside the selection.
public readonly record struct ScanWindow(double From, double Until, double Duration, bool Detailed)
{
    public int Fps => Detailed ? 4 : 2;
    public double Start => Math.Max(0, From - 2);
    public double Length => Math.Min(Duration, Until + 1) - Start;
    public double? Marker(long ms)
    {
        var at = Math.Round(Start + ms / 1000d, 3);
        return at >= From && at < Until && at < Duration ? at : null;
    }
}
