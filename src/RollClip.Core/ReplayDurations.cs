namespace RollClip.Core;

public static class ReplayDurations
{
    public const int Default = 60;
    public const int DefaultAudioTrackBitrateBps = 160_000;

    public static IReadOnlyList<int> Options { get; } = Array.AsReadOnly<int>([15, 30, 60, 120, 180, 300, 600]);

    public static string FormatShortLabel(int seconds, bool english) => seconds switch
    {
        < 60 => english ? $"{seconds}s" : $"{seconds} sn",
        _ when seconds % 60 == 0 => english ? $"{seconds / 60}m" : $"{seconds / 60} dk",
        _ => english ? $"{seconds}s" : $"{seconds} sn"
    };

    /// <summary>
    /// Estimates MP4 size from actual video bitrate, active audio tracks, and duration.
    /// Returns null when video bitrate is unknown so the UI never fabricates numbers.
    /// </summary>
    public static double? EstimateMegabytes(int seconds, double? videoBitrateMbps, int activeAudioTracks)
    {
        if (seconds <= 0 || videoBitrateMbps is not { } videoMbps || !double.IsFinite(videoMbps) || videoMbps <= 0)
            return null;
        var audioMbps = Math.Max(0, activeAudioTracks) * (DefaultAudioTrackBitrateBps / 1_000_000d);
        return seconds * (videoMbps + audioMbps) / 8d;
    }

    public static string FormatEstimate(int seconds, double? videoBitrateMbps, int activeAudioTracks)
    {
        var mb = EstimateMegabytes(seconds, videoBitrateMbps, activeAudioTracks);
        if (mb is not { } value)
            return "—";
        return value >= 1000 ? $"≈{value / 1000:0.##} GB" : $"≈{value:0} MB";
    }
}
