namespace RollClip.Core;

/// <summary>Two drops on one reversible spring, with no delayed callbacks to survive a close.</summary>
public readonly record struct MenuMotion(double ScaleX, double ScaleY, double OffsetY, double Opacity)
{
    public static SpringSpec Open { get; } = new(0.65, 32, RestThreshold: 0.005);
    public static SpringSpec Close { get; } = new(1, 140, RestThreshold: 0.004, AllowOvershoot: false);
    public const double NearCenter = 56;
    public const double FarCenter = NearCenter + 45;
    private const double Release = 0.55;

    public static MenuMotion Sample(double phase, bool trailing, double travel)
    {
        if (phase == 1) return new MenuMotion(1, 1, 0, 1);
        // Launch the far action first. The near action follows into the empty space,
        // so the two labels never pass through each other on reversal.
        var p = Math.Clamp(trailing ? (phase - Release) / (1 - Release) : phase, 0, 1.13);
        var stretch = Math.Sin(Math.PI * Math.Min(p, 1));
        var distance = p + (trailing ? 0.14 : 0.06) * stretch;
        var spread = Smooth((p - 0.16) / 0.84);
        var recoil = Math.Max(0, p - 1);
        return new MenuMotion(0.19 + 0.81 * spread + 0.52 * recoil,
            0.84 + 0.16 * p + 0.31 * stretch - 0.65 * recoil,
            travel * (distance - 1), Smooth((distance - 0.12) / 0.46));
    }

    // The anchor's lower arc is at 18 DIPs. Extend a few pixels inside each
    // contour so the two rims meet cleanly, then pinch off before spring recoil.
    public static MenuNeck Neck(double phase, MenuMotion far, MenuMotion near)
    {
        const double handoff = 0.68;
        var first = phase < handoff;
        var drop = first ? far : near;
        var center = (first ? FarCenter : NearCenter) + drop.OffsetY;
        var end = center - 19 * drop.ScaleY + 6;
        var tension = Smooth(first ? (phase - 0.36) / (handoff - 0.36) : (phase - 0.79) / 0.19);
        var presence = Smooth((end - 14) / 9) * (first ? 1 : Smooth((phase - handoff) / 0.085));
        var opacity = presence * (1 - Smooth((tension - 0.75) / 0.25));
        return opacity <= 0 ? default : new MenuNeck(end, 1 + 10 * (1 - tension), opacity);
    }

    private static double Smooth(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}

public readonly record struct MenuNeck(double End, double Waist, double Opacity);
