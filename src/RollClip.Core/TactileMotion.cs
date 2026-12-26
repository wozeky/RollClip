namespace RollClip.Core;

public static class TactileMotion
{
    // Offset is relative to the new layout side. Bounded overtravel lets the spring
    // rebound inside the track's three-pixel padding, even after rapid reversals.
    public static (double Offset, double ScaleX, double ScaleY) SwitchPose(
        double progress, bool enabled, double travel)
    {
        var position = Math.Clamp(progress, -0.08, 1.08);
        var stretch = 4 * position * (1 - position);
        return ((position - (enabled ? 1 : 0)) * travel,
            1 + stretch * 0.38, 1 - stretch * 0.16);
    }
}
