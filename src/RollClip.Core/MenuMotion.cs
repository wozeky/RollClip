namespace RollClip.Core;

/// <summary>Stagger both actions on one reversible spring. No delayed callbacks survive a close.</summary>
public readonly record struct MenuMotion(double ScaleX, double ScaleY, double OffsetY, double Opacity)
{
    public static MenuMotion Sample(double phase, bool trailing, double travel)
    {
        if (phase == 1) return new MenuMotion(1, 1, 0, 1);
        // The second drop breaks free only once the first has cleared the button.
        var progress = trailing ? (phase - 0.42) / 0.58 : phase;
        progress = Math.Clamp(progress, 0, 1.15);
        var visible = Math.Clamp(progress * 1.7, 0, 1);
        var stretch = Math.Sin(Math.Min(progress, 1) * Math.PI);
        return new MenuMotion(0.19 + 0.81 * progress, 0.86 + 0.14 * progress + 0.20 * stretch,
            travel * (progress - 1), visible * visible * (3 - 2 * visible));
    }
}
