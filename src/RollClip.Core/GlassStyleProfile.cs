namespace RollClip.Core;

public enum GlassStyleProfile
{
    Default = 0,
    Frosted = 1,
    Crystal = 2,
    Lite = 3
}

/// <summary>
/// Resolved optical and surface multipliers propagated from the central glass style and
/// accessibility settings to every <c>ChromeGlass</c> surface.
/// </summary>
public readonly record struct GlassProfileMetrics(
    double BlurMultiplier,
    double RefractionMultiplier,
    double DispersionMultiplier,
    double DepthEffect,
    double RimMultiplier,
    double BodyDimMultiplier,
    bool EnableOpticalPipeline,
    bool SolidSurface)
{
    public static GlassProfileMetrics Resolve(GlassStyleProfile profile, bool reduceTransparency)
    {
        if (reduceTransparency)
        {
            return new GlassProfileMetrics(
                BlurMultiplier: 0.0,
                RefractionMultiplier: 0.0,
                DispersionMultiplier: 0.0,
                DepthEffect: 0.0,
                RimMultiplier: 0.95,
                BodyDimMultiplier: 1.0,
                EnableOpticalPipeline: false,
                SolidSurface: true);
        }

        return profile switch
        {
            GlassStyleProfile.Frosted => new GlassProfileMetrics(
                BlurMultiplier: 2.0,
                RefractionMultiplier: 0.65,
                DispersionMultiplier: 0.55,
                DepthEffect: 0.22,
                RimMultiplier: 0.90,
                BodyDimMultiplier: 1.28,
                EnableOpticalPipeline: true,
                SolidSurface: false),
            GlassStyleProfile.Crystal => new GlassProfileMetrics(
                BlurMultiplier: 0.35,
                RefractionMultiplier: 1.45,
                DispersionMultiplier: 1.55,
                DepthEffect: 0.55,
                RimMultiplier: 1.25,
                BodyDimMultiplier: 0.72,
                EnableOpticalPipeline: true,
                SolidSurface: false),
            GlassStyleProfile.Lite => new GlassProfileMetrics(
                BlurMultiplier: 0.0,
                RefractionMultiplier: 0.0,
                DispersionMultiplier: 0.0,
                DepthEffect: 0.0,
                RimMultiplier: 0.85,
                BodyDimMultiplier: 1.32,
                EnableOpticalPipeline: false,
                SolidSurface: false),
            _ => new GlassProfileMetrics(
                BlurMultiplier: 1.0,
                RefractionMultiplier: 1.0,
                DispersionMultiplier: 1.0,
                DepthEffect: 0.32,
                RimMultiplier: 1.0,
                BodyDimMultiplier: 1.0,
                EnableOpticalPipeline: true,
                SolidSurface: false)
        };
    }

    public byte ScaleAlpha(byte baseAlpha, byte solidFallbackAlpha)
    {
        if (SolidSurface)
            return solidFallbackAlpha;
        return (byte)Math.Clamp((int)Math.Round(baseAlpha * BodyDimMultiplier), 0, 255);
    }

    public byte ScaleRimAlpha(byte baseAlpha)
        => (byte)Math.Clamp((int)Math.Round(baseAlpha * RimMultiplier), 0, 255);
}
