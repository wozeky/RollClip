namespace RollClip.Core;

/// <summary>Resolve a spring sample in DIPs. The capsule deforms while the glyphs retain their aspect ratio.</summary>
public readonly record struct NavigationLens(
    double ScaleX, double ScaleY, double Zoom, double Refraction, double Dispersion, double Shade)
{
    public static NavigationLens Resolve(double swell, double velocity, GlassProfileMetrics profile)
    {
        var speed = Math.Tanh(Math.Abs(velocity) / 430);
        var held = Math.Clamp((swell - 1) / 0.07, 0, 1);
        var strength = profile.EnableOpticalPipeline ? held * 0.65 + speed * 0.35 : 0;
        return new NavigationLens(
            Math.Clamp(swell + 0.09 * speed, 0.96, 1.15),
            Math.Clamp(1 + (swell - 1) * 0.72 - 0.08 * speed, 0.92, 1.08),
            1 + 0.15 * strength,
            2.8 * profile.RefractionMultiplier * strength,
            0.55 * profile.DispersionMultiplier * strength,
            Math.Clamp((swell - 1) * 9 + speed * 0.27, 0, 1));
    }
}
