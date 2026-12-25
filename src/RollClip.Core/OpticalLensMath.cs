namespace RollClip.Core;

/// <summary>Optical math helpers shared between the Liquid Glass HLSL lens shader and unit tests.</summary>
public static class OpticalLensMath
{
    /// <summary>
    /// Artefact circular lens bevel profile: <c>circleMap(x) = 1 - sqrt(max(1 - x*x, 0.0001))</c>.
    /// Maps normalized bevel progress <paramref name="x"/> in [0, 1] onto a quarter-circle curvature.
    /// </summary>
    public static double CircleMap(double x)
    {
        var clamped = Math.Clamp(x, 0.0, 1.0);
        return 1.0 - Math.Sqrt(Math.Max(1.0 - clamped * clamped, 0.0001));
    }

    /// <summary>
    /// Corner-weighted chromatic dispersion factor <c>(p.x * p.y) / (halfSize.x * halfSize.y)</c>,
    /// peaking at corners and vanishing along the cardinal axes.
    /// </summary>
    public static double CornerDispersionWeight(double px, double py, double halfWidth, double halfHeight)
    {
        var denom = Math.Max(halfWidth * halfHeight, 1.0);
        return Math.Clamp((px * py) / denom, -1.0, 1.0);
    }

    /// <summary>Sharp cubic angular specular falloff matching the lens Fresnel rim light.</summary>
    public static double SpecularFalloff(double ndl, double secondaryWeight = 0.72)
    {
        var top = Math.Clamp(ndl, 0.0, 1.0);
        var bot = Math.Clamp(-ndl, 0.0, 1.0);
        return (top * top * top) + (bot * bot * bot) * secondaryWeight;
    }
}
