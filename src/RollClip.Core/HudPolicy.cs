using System.Globalization;

namespace RollClip.Core;

public enum HudCorner
{
    TopRight,
    TopLeft,
    BottomRight,
    BottomLeft
}

public readonly record struct HudRect(double Left, double Top, double Width, double Height);

public readonly record struct HudPoint(double Left, double Top);

public sealed record HudSettings(bool Enabled = false, HudCorner Corner = HudCorner.TopRight)
{
    public static HudSettings Default => new();
    public HudSettings Normalize() => this with { Corner = Enum.IsDefined(Corner) ? Corner : HudCorner.TopRight };
}

/// <summary>
/// Positioning and compact status formatting for RollClip's optional, capture-excluded mini HUD pill.
/// </summary>
public static class HudPlacement
{
    public const double DefaultMargin = 16;

    public static HudPoint Calculate(HudRect workArea, double pillWidth, double pillHeight, HudCorner corner, double margin = DefaultMargin)
    {
        var safeW = double.IsFinite(pillWidth) && pillWidth > 0 ? pillWidth : 180;
        var safeH = double.IsFinite(pillHeight) && pillHeight > 0 ? pillHeight : 34;
        var safeMargin = double.IsFinite(margin) ? Math.Clamp(margin, 0, 120) : DefaultMargin;
        var minX = workArea.Left;
        var minY = workArea.Top;
        var maxX = Math.Max(minX, workArea.Left + Math.Max(0, workArea.Width) - safeW);
        var maxY = Math.Max(minY, workArea.Top + Math.Max(0, workArea.Height) - safeH);

        var left = corner is HudCorner.TopLeft or HudCorner.BottomLeft
            ? workArea.Left + safeMargin
            : workArea.Left + workArea.Width - safeW - safeMargin;
        var top = corner is HudCorner.TopLeft or HudCorner.TopRight
            ? workArea.Top + safeMargin
            : workArea.Top + workArea.Height - safeH - safeMargin;

        return new HudPoint(Math.Clamp(left, minX, maxX), Math.Clamp(top, minY, maxY));
    }

    public static string FormatStatus(
        bool sessionRecording,
        TimeSpan? duration,
        ReplayBufferStorage storage,
        long ramBytesInUse,
        bool english)
    {
        if (sessionRecording)
        {
            var elapsed = duration ?? TimeSpan.Zero;
            var clock = elapsed.TotalHours >= 1
                ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
                : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            return english ? $"REC · {clock}" : $"KAYIT · {clock}";
        }

        var bufferPart = storage switch
        {
            ReplayBufferStorage.Ram when ramBytesInUse > 0 =>
                $"RAM {ReplayBufferPlanner.FormatBytes(ramBytesInUse, english)}",
            ReplayBufferStorage.Ram => "RAM",
            ReplayBufferStorage.DiskFallback => english ? "Disk (guard)" : "Disk (koruma)",
            _ => "Disk"
        };

        var secPart = duration is { } d
            ? FormattableString.Invariant($"{Math.Floor(d.TotalSeconds):0}") + (english ? "s" : "sn")
            : "—";

        return english ? $"LIVE · {bufferPart} · {secPart}" : $"HAZIR · {bufferPart} · {secPart}";
    }
}
