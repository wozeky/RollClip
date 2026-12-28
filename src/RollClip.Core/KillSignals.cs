using System.Text.Json;

namespace RollClip.Core;

public readonly record struct KillScore(string Player, int Total, double Clock, int Round = -1, int RoundHeadshots = -1);

public readonly record struct KillPulse(long SampledAt, bool Connected, int Count = 0, int Headshots = 0, long[]? Moments = null);

// Read only a matched local player's score. No event history or player names are persisted.
public static class KillSignals
{
    private static JsonElement Get(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement obj, string key) =>
        Get(obj, key) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    private static int Number(JsonElement obj, string key) =>
        Get(obj, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var n) ? n : -1;

    // Live-map and local-player checks adapted from pygsi-cs2 (MIT, docs/licenses/AutoKills.txt).
    public static KillScore? CounterStrike(JsonElement data)
    {
        var provider = Get(data, "provider");
        var player = Get(data, "player");
        var map = Get(data, "map");
        var id = Text(provider, "steamid");
        var kills = Number(Get(player, "match_stats"), "kills");
        var timestamp = Number(provider, "timestamp");
        if (Number(provider, "appid") != 730 || string.IsNullOrWhiteSpace(id) || id == "0" ||
            id != Text(player, "steamid") || Text(player, "activity") != "playing" ||
            Text(map, "phase") != "live" || kills < 0 || timestamp < 0) return null;
        return new KillScore(id + "/" + Text(map, "name"), kills, timestamp,
            Number(map, "round"), Number(Get(player, "state"), "round_killhs"));
    }

    public static KillScore? League(JsonElement data)
    {
        var active = Get(data, "activePlayer");
        var riot = RiotId(active);
        var legacy = string.IsNullOrWhiteSpace(riot);
        var id = legacy ? Text(active, "summonerName") : riot;
        var list = Get(data, "allPlayers");
        var time = Get(Get(data, "gameData"), "gameTime");
        if (string.IsNullOrWhiteSpace(id) || list.ValueKind != JsonValueKind.Array ||
            time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out var clock) || !double.IsFinite(clock) || clock < 0)
            return null;
        KillScore? match = null;
        foreach (var row in list.EnumerateArray())
        {
            if (!string.Equals(id, legacy ? Text(row, "summonerName") : RiotId(row), StringComparison.OrdinalIgnoreCase)) continue;
            var kills = Number(Get(row, "scores"), "kills");
            if (match is not null || kills < 0) return null;
            match = new KillScore(id, kills, clock);
        }
        return match;
    }

    private static string? RiotId(JsonElement player)
    {
        if (Text(player, "riotId") is { Length: > 0 } id) return id;
        var name = Text(player, "riotIdGameName");
        var tag = Text(player, "riotIdTagLine");
        return string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(tag) ? null : $"{name}#{tag}";
    }

    // A score change is authoritative. Match history can refine its timing but cannot create a kill.
    public static long[]? LeagueMoments(JsonElement snapshot, KillScore score, int delta, long now)
    {
        var events = Get(Get(snapshot, "events"), "Events");
        if (delta is < 1 or > 5 || events.ValueKind != JsonValueKind.Array) return null;
        var moments = new List<long>(delta);
        var seen = new HashSet<int>();
        for (int i = events.GetArrayLength() - 1; i >= 0 && moments.Count < delta; i--)
        {
            var item = events[i];
            if (Get(item, "EventTime") is not { ValueKind: JsonValueKind.Number } time ||
                !time.TryGetDouble(out var when) || !double.IsFinite(when)) continue;
            double age = score.Clock - when;
            if (age > 5) break;
            var id = Number(item, "EventID");
            if (age < 0 || id < 0 || Text(item, "EventName") != "ChampionKill" ||
                !string.Equals(Text(item, "KillerName"), score.Player, StringComparison.OrdinalIgnoreCase) ||
                !seen.Add(id)) continue;
            moments.Add(now - (long)Math.Round(age * 1000));
        }
        return moments.Count == delta ? moments.Order().ToArray() : null;
    }

    public sealed class Counter
    {
        private KillScore? _previous;
        private long _seen;
        public int Headshots { get; private set; }

        // Port of pygsi-cs2 _is_new_map. Invalid/non-live states clear the baseline separately.
        private static bool NewMap(KillScore previous, KillScore current) =>
            previous.Player != current.Player ||
            (current.Round >= 0 && previous.Round >= 0 && current.Round < previous.Round);

        public int Observe(KillScore? next, long now)
        {
            Headshots = 0;
            var before = _previous;
            var gap = now - _seen;
            if (before is { } old && next is { } sample && old.Player == sample.Player && gap is >= 0 and <= 6000)
            {
                // Do not let a late packet lower the baseline and replay an old score.
                if (sample.Clock < old.Clock && (old.Round >= 0 || sample.Clock >= old.Clock - 6)) return 0;
                if (old.Clock == sample.Clock && old.Total > sample.Total) return 0;
            }
            _previous = next;
            _seen = now;
            if (before is not { } a || next is not { } b || NewMap(a, b) ||
                b.Clock < a.Clock || gap is < 0 or > 6000) return 0;
            int delta = b.Total - a.Total;
            if (delta is < 1 or > 5) return 0;
            if (a.Round == b.Round && a.Round >= 0 && a.RoundHeadshots >= 0 && b.RoundHeadshots >= 0)
                Headshots = Math.Clamp(b.RoundHeadshots - a.RoundHeadshots, 0, delta);
            return delta;
        }
    }
}

public sealed record KillHighlight(int Count, double[] Ages, int Headshots = 0, double? AceAge = null, bool Clutch = false, double[]? HeadshotAges = null)
{
    public string Label => Clutch ? "CLUTCH" : AceAge.HasValue ? "ACE" : Headshots > 0 ? $"{Count}K · {Headshots}HS" : $"{Count}K";
    public KillCue[] Cues(double duration)
    {
        double? ace = AceAge is double age ? Math.Round(duration - age, 2) : null;
        var times = Ages.Select(a => Math.Round(duration - a, 2)).ToList();
        if (ace.HasValue) times.Add(ace.Value);
        return times.Where(t => t >= 0 && t < duration).GroupBy(t => t).OrderBy(g => g.Key)
            .Select(g => new KillCue(g.Key, g.Count() - (g.Key == ace ? 1 : 0), g.Key == ace && !Clutch,
                g.Key == ace && Clutch, HeadshotAges?.Any(a => Math.Round(duration - a, 2) == g.Key) == true)).ToArray();
    }
    public double[] Markers(double duration) => Cues(duration).Select(c => c.Time).ToArray();
}

// Monotonic timestamps survive UI stalls. Never join two distant fights just because a save was busy.
public sealed class KillStreak
{
    private readonly List<(long Time, bool Headshot)> _events = [];
    public int Count => _events.Count;
    public void Add(int kills, long now) => Add(new KillPulse(now, true, kills));
    public void Add(KillPulse pulse)
    {
        if (pulse.Count is < 1 or > 5 || !pulse.Connected) return;
        for (int i = 0; i < pulse.Count && _events.Count < 20; i++)
        {
            long moment = pulse.Moments?.Length == pulse.Count ? pulse.Moments[i] : pulse.SampledAt;
            _events.Add((Math.Min(moment, pulse.SampledAt), i < pulse.Headshots));
        }
        _events.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    public KillHighlight? Take(long now, int minimum, bool ready, int bufferSeconds = 15, int gapSeconds = 3, long segmentAgeMs = 0)
    {
        if (_events.Count == 0 || !ready) return null;
        var gap = Math.Clamp(gapSeconds, 3, 7) * 1000L;
        var videoEnd = now - Math.Clamp(segmentAgeMs, 0L, 4000L);
        long oldest = videoEnd - Math.Min(12000L, Math.Max(0, bufferSeconds) * 1000L);
        _events.RemoveAll(item => item.Time < oldest);
        while (_events.Count > 0)
        {
            int count = 1;
            while (count < _events.Count && _events[count].Time - _events[count-1].Time <= gap &&
                   _events[count].Time - _events[0].Time < 9000) count++;
            if (now - _events[count-1].Time < gap && now - _events[0].Time < 9000) break;
            while (count > 0 && videoEnd - _events[count-1].Time < 2000) count--;
            if (count == 0) break;
            var batch = _events.GetRange(0, count);
            _events.RemoveRange(0, count);
            if (count >= Math.Clamp(minimum, 1, 3))
                return new(count, batch.Select(t => (videoEnd - t.Time) / 1000d).ToArray(), batch.Count(t => t.Headshot),
                    HeadshotAges: batch.Where(t => t.Headshot).Select(t => (videoEnd - t.Time) / 1000d).ToArray());
        }
        return null;
    }
}

public sealed record KillCue(double Time, int Kills, bool Ace = false, bool Clutch = false, bool Headshot = false);

// Only the game can adjudicate an ace (revives, team aces, etc.).
public sealed class AceTracker
{
    public const int RoundSeconds = 180;
    private readonly List<(long Time, bool Headshot)> _kills = [];
    private bool _clutch;
    private long? _roundStart;
    public void BuyPhase(long frame)
    {
        if (_banner.HasValue) return;
        _roundStart = frame;
        _kills.Clear();
    }

    public static bool IsBuyPhase(string title) => Key(title) is "BUYPHASE" or "SATINALMAEVRESİ" or "SATINALMAEVRESI";
    private static string Key(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c))).ToUpperInvariant();
    public static bool IsClutch(string title) => Key(title) == "CLUTCH";
    private long? _banner, _last;

    public static bool Matches(string title, string player, string alias, bool clutch = false)
    {
        var name = Key(alias.Split('#')[0]);
        return name.Length >= 3 && (clutch ? IsClutch(title) : Key(title) is "ACE" or "BELA" or "BELÂ") &&
               Key(player.Split('#')[0]) == name;
    }

    public void Observe(long frame, int kills, long eventTime, bool personalAce, bool clutch = false, int headshots = 0)
    {
        _kills.RemoveAll(t => t.Time < frame - RoundSeconds * 1000L);
        if (_banner is long pending && (eventTime > pending || frame - pending > 2500)) return;
        for (int i = 0; i < Math.Clamp(kills, 0, 5); i++)
            if (eventTime >= (_roundStart ?? long.MinValue)) _kills.Add((Math.Min(frame, eventTime), i < headshots));
        if (personalAce && (_last is null || frame - _last >= 15000))
        {
            _banner = _last = frame;
            _clutch = clutch;
        }
    }

    public int Window(long end, int buffered)
    {
        if (_banner is not long banner) return 0;
        // Use the beginning of the round if the feed was incomplete.
        long first = _kills.Where(t => t.Time <= banner).Select(t => t.Time).DefaultIfEmpty(banner).Min();
        long start = first - 5000;
        if (_roundStart is long buy)
            start = _kills.Count < (_clutch ? 1 : 5) ? buy : Math.Max(buy, start);
        else if (_kills.Count < (_clutch ? 1 : 5))
            start = Math.Min(start, banner - 30000);
        return Math.Clamp((int)Math.Ceiling((end - start) / 1000d), 0, Math.Clamp(buffered, 0, RoundSeconds));
    }

    public KillHighlight? Take(long end, int seconds, bool ready, bool dynamicLength = false)
    {
        if (!ready || _banner is not long banner || end - banner < (dynamicLength ? 5000 : 2000)) return null;
        _banner = null;
        long start = end - Math.Clamp(seconds, 0, RoundSeconds) * 1000L;
        if (banner < start) return null;
        var captured = _kills.Where(t => t.Time >= start && t.Time <= banner).ToArray();
        var ages = captured.Select(t => (end - t.Time) / 1000d).ToArray();
        var shots = captured.Where(t => t.Headshot).Select(t => (end - t.Time) / 1000d).ToArray();
        _kills.Clear();
        _roundStart = null;
        return new(ages.Length, ages, shots.Length, (end - banner) / 1000d, _clutch, shots);
    }
}
