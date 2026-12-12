using System.Globalization;
using System.Text.Json;

namespace RollClip.Core;

public static class ReleaseFeed
{
    public static string? LatestNewerTag(JsonElement releases, Version installed, bool includePreviews)
    {
        ArgumentNullException.ThrowIfNull(installed);
        if (releases.ValueKind != JsonValueKind.Array)
            return null;

        var current = new ParsedVersion(new Version(installed.Major, installed.Minor, Math.Max(installed.Build, 0), 0), null, false);
        ParsedVersion? newest = null;
        string? selected = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.ValueKind != JsonValueKind.Object)
                continue;
            if (!TryGetBool(release, "draft", out var draft) || draft)
                continue;
            if (!TryGetBool(release, "prerelease", out var preview))
                continue;
            if (!release.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String)
                continue;

            var tag = tagProp.GetString();
            if (!TryParseTag(tag, preview, out var candidate))
                continue;
            if (candidate.IsPreview && !includePreviews)
                continue;
            if (candidate.CompareTo(current) <= 0)
                continue;
            if (newest is not null && candidate.CompareTo(newest) <= 0)
                continue;
            newest = candidate;
            selected = tag;
        }
        return selected;
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        value = false;
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return false;
        value = prop.GetBoolean();
        return true;
    }

    private static bool TryParseTag(string? tag, bool releasePrerelease, out ParsedVersion parsedVersion)
    {
        parsedVersion = default!;
        if (string.IsNullOrEmpty(tag) || tag.Length > 64 || !tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-'))
            return false;

        var trimmed = tag[0] is 'v' or 'V' ? tag[1..] : tag;
        if (trimmed.Length == 0 || !char.IsAsciiDigit(trimmed[0]))
            return false;

        var parts = trimmed.Split('-', 2);
        var core = parts[0];
        string? prerelease = null;
        if (parts.Length == 2)
        {
            prerelease = parts[1];
            if (prerelease.Length == 0 || prerelease.Split('.').Any(segment => segment.Length == 0))
                return false;
        }

        if (!Version.TryParse(core, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0)
            return false;

        parsedVersion = new ParsedVersion(
            new Version(parsed.Major, parsed.Minor, parsed.Build, 0),
            prerelease,
            releasePrerelease || prerelease is not null);
        return true;
    }

    private sealed record ParsedVersion(Version Core, string? Prerelease, bool IsPreview) : IComparable<ParsedVersion>
    {
        public int CompareTo(ParsedVersion? other)
        {
            if (other is null)
                return 1;
            var coreOrder = Core.CompareTo(other.Core);
            if (coreOrder != 0)
                return coreOrder;
            if (IsPreview != other.IsPreview)
                return IsPreview ? -1 : 1;
            if (Prerelease is null && other.Prerelease is null)
                return 0;
            if (Prerelease is null)
                return 1;
            if (other.Prerelease is null)
                return -1;

            var left = Prerelease.Split('.');
            var right = other.Prerelease.Split('.');
            var count = Math.Min(left.Length, right.Length);
            for (var i = 0; i < count; i++)
            {
                var leftNum = long.TryParse(left[i], NumberStyles.None, CultureInfo.InvariantCulture, out var l);
                var rightNum = long.TryParse(right[i], NumberStyles.None, CultureInfo.InvariantCulture, out var r);
                var order = (leftNum, rightNum) switch
                {
                    (true, true) => l.CompareTo(r),
                    (true, false) => -1,
                    (false, true) => 1,
                    _ => StringComparer.Ordinal.Compare(left[i], right[i])
                };
                if (order != 0)
                    return order;
            }
            return left.Length.CompareTo(right.Length);
        }
    }
}
