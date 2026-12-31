using System.Globalization;
using System.Text;

namespace RollClip.Core;

public readonly record struct TimeSegment(double Start, double End)
{
    public double Duration => End > Start ? End - Start : 0;
}

/// <summary>
/// Pure timeline interval algebra and FFmpeg filtergraph builder for multi-cut editing
/// (removing unwanted dead sections from the middle of a clip while keeping A/V sync).
/// </summary>
public static class ClipTimeline
{
    public const double MinimumSegmentSeconds = 0.05;
    public const double MinimumKeptTotalSeconds = 0.25;
    public const int MaxCuts = 16;

    public static IReadOnlyList<TimeSegment> NormalizeCuts(double rangeStart, double rangeEnd, IReadOnlyList<TimeSegment>? cuts)
    {
        if (cuts is null || cuts.Count == 0 || !double.IsFinite(rangeStart) || !double.IsFinite(rangeEnd) || rangeEnd <= rangeStart)
            return [];

        if (BloodEngine.IsActive)
        {
            var starts = new double[cuts.Count];
            var ends = new double[cuts.Count];
            for (var i = 0; i < cuts.Count; i++) { starts[i] = cuts[i].Start; ends[i] = cuts[i].End; }
            var outStarts = new double[cuts.Count];
            var outEnds = new double[cuts.Count];
            var n = BloodNative.rcb_timeline_normalize_cuts(
                rangeStart, rangeEnd,
                ref starts[0], (nuint)starts.Length, ref ends[0], (nuint)ends.Length,
                ref outStarts[0], (nuint)outStarts.Length, ref outEnds[0], (nuint)outEnds.Length);
            if (n >= 0 && n <= outStarts.Length)
            {
                var list = new List<TimeSegment>((int)n);
                for (var i = 0; i < n; i++) list.Add(new TimeSegment(outStarts[i], outEnds[i]));
                return list;
            }
        }

        // C# fallback
        var valid = new List<TimeSegment>(cuts.Count);
        foreach (var raw in cuts)
        {
            if (!double.IsFinite(raw.Start) || !double.IsFinite(raw.End))
                continue;
            var s = Math.Clamp(raw.Start, rangeStart, rangeEnd);
            var e = Math.Clamp(raw.End, rangeStart, rangeEnd);
            if (e - s >= MinimumSegmentSeconds)
                valid.Add(new TimeSegment(s, e));
        }

        if (valid.Count == 0)
            return [];

        valid.Sort((a, b) => a.Start.CompareTo(b.Start));
        var merged = new List<TimeSegment>(valid.Count) { valid[0] };
        for (var i = 1; i < valid.Count; i++)
        {
            var last = merged[^1];
            var next = valid[i];
            if (next.Start <= last.End + 0.01)
                merged[^1] = new TimeSegment(last.Start, Math.Max(last.End, next.End));
            else
                merged.Add(next);
        }

        return merged;
    }

    public static IReadOnlyList<TimeSegment> KeptSegments(double rangeStart, double rangeEnd, IReadOnlyList<TimeSegment>? cuts)
    {
        if (!double.IsFinite(rangeStart) || !double.IsFinite(rangeEnd) || rangeEnd <= rangeStart)
            return [];

        if (BloodEngine.IsActive)
        {
            var cLen = cuts?.Count ?? 0;
            var starts = cLen > 0 ? new double[cLen] : new double[1];
            var ends = cLen > 0 ? new double[cLen] : new double[1];
            for (var i = 0; i < cLen; i++) { starts[i] = cuts![i].Start; ends[i] = cuts[i].End; }
            var outStarts = new double[cLen + 1];
            var outEnds = new double[cLen + 1];
            var n = BloodNative.rcb_timeline_kept_segments(
                rangeStart, rangeEnd,
                ref starts[0], (nuint)cLen, ref ends[0], (nuint)cLen,
                ref outStarts[0], (nuint)outStarts.Length, ref outEnds[0], (nuint)outEnds.Length);
            if (n >= 0 && n <= outStarts.Length)
            {
                var list = new List<TimeSegment>((int)n);
                for (var i = 0; i < n; i++) list.Add(new TimeSegment(outStarts[i], outEnds[i]));
                return list;
            }
        }

        // C# fallback
        var normalized = NormalizeCuts(rangeStart, rangeEnd, cuts);
        if (normalized.Count == 0)
            return [new TimeSegment(rangeStart, rangeEnd)];

        var kept = new List<TimeSegment>(normalized.Count + 1);
        var cursor = rangeStart;
        foreach (var cut in normalized)
        {
            if (cut.Start - cursor >= MinimumSegmentSeconds)
                kept.Add(new TimeSegment(cursor, cut.Start));
            cursor = Math.Max(cursor, cut.End);
        }

        if (rangeEnd - cursor >= MinimumSegmentSeconds)
            kept.Add(new TimeSegment(cursor, rangeEnd));

        return kept;
    }

    public static double TotalDuration(IReadOnlyList<TimeSegment> segments)
    {
        double total = 0;
        for (var i = 0; i < segments.Count; i++)
            total += segments[i].Duration;
        return total;
    }

    public static double? MapTimestamp(double originalTime, IReadOnlyList<TimeSegment> kept)
    {
        if (!double.IsFinite(originalTime))
            return null;

        if (BloodEngine.IsActive && kept.Count > 0)
        {
            var starts = new double[kept.Count];
            var ends = new double[kept.Count];
            for (var i = 0; i < kept.Count; i++) { starts[i] = kept[i].Start; ends[i] = kept[i].End; }
            double outTime = 0;
            return BloodNative.rcb_timeline_map_timestamp(
                originalTime,
                ref starts[0], (nuint)starts.Length, ref ends[0], (nuint)ends.Length,
                ref outTime, 1) == 1
                ? outTime
                : null;
        }

        double offset = 0;
        foreach (var segment in kept)
        {
            if (originalTime >= segment.Start - 0.001 && originalTime <= segment.End + 0.001)
            {
                var clamped = Math.Clamp(originalTime, segment.Start, segment.End);
                return Math.Round(offset + (clamped - segment.Start), 3);
            }
            offset += segment.Duration;
        }

        return null;
    }

    public static double[] MapBookmarks(IEnumerable<double> bookmarks, IReadOnlyList<TimeSegment> kept)
    {
        if (BloodEngine.IsActive && kept.Count > 0)
        {
            var bm = bookmarks as double[] ?? bookmarks.ToArray();
            if (bm.Length == 0) return [];
            var starts = new double[kept.Count];
            var ends = new double[kept.Count];
            for (var i = 0; i < kept.Count; i++) { starts[i] = kept[i].Start; ends[i] = kept[i].End; }
            var outMapped = new double[bm.Length];
            var n = BloodNative.rcb_timeline_map_bookmarks(
                ref bm[0], (nuint)bm.Length,
                ref starts[0], (nuint)starts.Length, ref ends[0], (nuint)ends.Length,
                ref outMapped[0], (nuint)outMapped.Length);
            if (n >= 0 && n <= outMapped.Length)
                return outMapped[..(int)n];
        }

        var mapped = new List<double>();
        foreach (var bookmark in bookmarks)
        {
            if (MapTimestamp(bookmark, kept) is { } shifted && mapped.All(existing => Math.Abs(existing - shifted) >= 0.02))
                mapped.Add(shifted);
        }
        mapped.Sort();
        return mapped.ToArray();
    }

    public static KillCue[] MapCues(IEnumerable<KillCue> cues, IReadOnlyList<TimeSegment> kept)
    {
        var mapped = new List<KillCue>();
        foreach (var cue in cues)
        {
            if (MapTimestamp(cue.Time, kept) is { } shifted)
                mapped.Add(cue with { Time = shifted });
        }
        return mapped.ToArray();
    }

    /// <summary>
    /// If the editor playhead enters a cut-out span during preview playback, returns the end of that cut so playback skips smoothly.
    /// </summary>
    public static double? NextPlaybackPosition(double currentSeconds, IReadOnlyList<TimeSegment> cuts)
    {
        foreach (var cut in cuts)
        {
            if (currentSeconds >= cut.Start && currentSeconds < cut.End - 0.04)
                return cut.End;
        }
        return null;
    }

    internal static string BuildMultiSegmentFilterGraph(
        IReadOnlyList<TimeSegment> kept,
        ExportMix mix,
        int scaleHeight,
        bool mixMicrophone,
        bool mute,
        bool hasAudio)
    {
        if (kept.Count == 0)
            throw new ArgumentException("At least one kept segment is required.", nameof(kept));

        var sb = new StringBuilder();
        var videoFilter = mix.VideoFilter(scaleHeight);
        var includeAudio = !mute && hasAudio;

        for (var i = 0; i < kept.Count; i++)
        {
            var seg = kept[i];
            var startArg = seg.Start.ToString("F3", CultureInfo.InvariantCulture);
            var endArg = seg.End.ToString("F3", CultureInfo.InvariantCulture);

            sb.Append(FormattableString.Invariant(
                $"[0:v:0]trim=start={startArg}:end={endArg},setpts=PTS-STARTPTS,{videoFilter}[v{i}];"));

            if (includeAudio)
            {
                if (mixMicrophone)
                {
                    var mainVol = (mix.MainPercent / 100.0).ToString("F2", CultureInfo.InvariantCulture);
                    var micVol = (mix.MicPercent / 100.0).ToString("F2", CultureInfo.InvariantCulture);
                    sb.Append(FormattableString.Invariant(
                        $"[0:a:0]atrim=start={startArg}:end={endArg},asetpts=PTS-STARTPTS,volume={mainVol}[am{i}];[0:a:1]atrim=start={startArg}:end={endArg},asetpts=PTS-STARTPTS,volume={micVol}[ac{i}];[am{i}][ac{i}]amix=inputs=2:duration=first:normalize=0,alimiter=limit=0.98:level=0:latency=1[a{i}];"));
                }
                else
                {
                    var mainVol = mix.MainPercent != 100
                        ? FormattableString.Invariant($",volume={mix.MainPercent / 100.0:F2}")
                        : "";
                    sb.Append(FormattableString.Invariant(
                        $"[0:a:0]atrim=start={startArg}:end={endArg},asetpts=PTS-STARTPTS{mainVol}[a{i}];"));
                }
            }
        }

        for (var i = 0; i < kept.Count; i++)
        {
            sb.Append(FormattableString.Invariant($"[v{i}]"));
            if (includeAudio)
                sb.Append(FormattableString.Invariant($"[a{i}]"));
        }

        sb.Append(includeAudio
            ? FormattableString.Invariant($"concat=n={kept.Count}:v=1:a=1[vout][aout]")
            : FormattableString.Invariant($"concat=n={kept.Count}:v=1:a=0[vout]"));
        return sb.ToString();
    }
}
