namespace RollClip.Core;

/// <summary>Resolve a spring sample in DIPs. The capsule deforms while the glyphs retain their aspect ratio.</summary>
public readonly record struct NavigationLens(
    double ScaleX, double ScaleY, double Zoom, double Refraction, double Dispersion, double Shade, double Trail)
{
    // The front responds quickly. The rear uses ThumbSlide, retaining its own momentum on reversal.
    public static SpringSpec LeadingEdge { get; } = new(0.68, 840.0);

    public static NavigationLens Resolve(double swell, double velocity, GlassProfileMetrics profile,
        double lagInWidths = 0)
    {
        var speed = Math.Tanh(Math.Abs(velocity) / 430);
        var held = Math.Clamp((swell - 1) / 0.07, 0, 1);
        // Signed extension in thumb widths. Moving the center by half the extension
        // keeps the opposite edge in place, including during a change of direction.
        var trail = profile.EnableOpticalPipeline ? 0.30 * Math.Tanh(lagInWidths / 0.30) : 0;
        var strength = profile.EnableOpticalPipeline ? held * 0.72 + speed * 0.28 : 0;
        return new NavigationLens(
            Math.Clamp(swell + 0.05 * speed, 0.96, 1.15) + Math.Abs(trail),
            Math.Clamp(1 + (swell - 1) * 0.72 - 0.08 * speed - 0.18 * Math.Abs(trail), 0.90, 1.08),
            1 + 0.24 * strength,
            2.8 * profile.RefractionMultiplier * strength,
            0.55 * profile.DispersionMultiplier * strength,
            Math.Clamp((swell - 1) * 9 + speed * 0.27, 0, 1),
            trail);
    }
}
