using System.Text.Json;

namespace RollClip.Core;

public readonly record struct KillScore(string Player, int Total, double Clock);

// Read only a matched local player's score. No event history or player names are persisted.
public static class KillSignals
{
    private static JsonElement Get(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement obj, string key) =>
        Get(obj, key) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    private static int Number(JsonElement obj, string key) =>
        Get(obj, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt32(out var n) ? n : -1;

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
        return new KillScore(id + "/" + Text(map, "name"), kills, timestamp);
    }

    public static KillScore? League(JsonElement data)
    {
        var active = Get(data, "activePlayer");
        var riot = Text(active, "riotId");
        var legacy = string.IsNullOrWhiteSpace(riot);
        var key = legacy ? "summonerName" : "riotId";
        var id = Text(active, key);
        var list = Get(data, "allPlayers");
        var time = Get(Get(data, "gameData"), "gameTime");
        if (string.IsNullOrWhiteSpace(id) || list.ValueKind != JsonValueKind.Array ||
            time.ValueKind != JsonValueKind.Number || !time.TryGetDouble(out var clock) || !double.IsFinite(clock) || clock < 0)
            return null;
        KillScore? match = null;
        foreach (var row in list.EnumerateArray())
        {
            if (!string.Equals(id, Text(row, key), StringComparison.OrdinalIgnoreCase)) continue;
            var kills = Number(Get(row, "scores"), "kills");
            if (match is not null || kills < 0) return null;
            match = new KillScore(id, kills, clock);
        }
        return match;
    }

    // Require two consecutive readings. A persistent row is one event, not one per poll.
    public sealed class Feed
    {
        private int? _visible;
        private int _candidate = -1;
        public int Observe(int rows)
        {
            if (rows != _candidate) { _candidate = rows; return 0; }
            var before = _visible ?? rows;
            _visible = rows;
            return Math.Max(0, rows - before);
        }
    }

    public sealed class Counter
    {
        private KillScore? _previous;
        private long _seen;
        public int Observe(KillScore? next, long now)
        {
            var before = _previous;
            var gap = now - _seen;
            _previous = next;
            _seen = now;
            if (before is not { } a || next is not { } b || a.Player != b.Player ||
                b.Clock < a.Clock || gap is < 0 or > 6000) return 0;
            int delta = b.Total - a.Total;
            return delta is > 0 and <= 5 ? delta : 0;
        }
    }
}

public sealed record KillHighlight(int Count, double[] Ages)
{
    public double[] Markers(double duration) => Ages.Select(age => Math.Round(duration - age, 2))
        .Where(t => t >= 0 && t < duration).Distinct().Order().ToArray();
}

// All times are monotonic milliseconds. Leave room for the final FFmpeg segment.
public sealed class KillStreak
{
    private readonly List<long> _events = [];
    public int Count => _events.Count;
    public void Add(int kills, long now)
    {
        if (kills is < 1 or > 5) return;
        if (_events.Count > 0 && now - _events[^1] > 12000) _events.Clear();
        for (int i = 0; i < kills && _events.Count < 20; i++) _events.Add(now);
    }

    public KillHighlight? Take(long now, int minimum, bool ready)
    {
        if (_events.Count == 0) return null;
        if (now - _events[^1] > 12000) { _events.Clear(); return null; }
        if (!ready || now - _events[^1] < 3000 && now - _events[0] < 9000) return null;
        // Never report a kill that has not yet reached the completed video segments.
        int count = _events.TakeWhile(t => now - t >= 2000).Count();
        var ages = _events.Take(count).Select(t => (now - t) / 1000d).ToArray();
        _events.RemoveRange(0, count);
        return count >= Math.Clamp(minimum, 1, 3) ? new(count, ages) : null;
    }
}
