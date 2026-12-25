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
/// Tuned to Artefact's crystal-clear liquid glass look: crisp low blur, strong circular lens
/// refraction, luminous vibrancy, and clear visual separation across presets.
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
                BlurMultiplier: 2.4,
                RefractionMultiplier: 0.65,
                DispersionMultiplier: 0.45,
                DepthEffect: 0.25,
                RimMultiplier: 0.92,
                BodyDimMultiplier: 1.22,
                EnableOpticalPipeline: true,
                SolidSurface: false),
            GlassStyleProfile.Crystal => new GlassProfileMetrics(
                BlurMultiplier: 0.22,
                RefractionMultiplier: 1.95,
                DispersionMultiplier: 1.90,
                DepthEffect: 0.80,
                RimMultiplier: 1.40,
                BodyDimMultiplier: 0.36,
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
                BlurMultiplier: 0.48,
                RefractionMultiplier: 1.45,
                DispersionMultiplier: 1.35,
                DepthEffect: 0.55,
                RimMultiplier: 1.22,
                BodyDimMultiplier: 0.54,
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

/// <summary>
/// Resolved window-level live desktop Liquid Glass parameters for <c>XamlTemplates.FX.Wpf</c>,
/// paired with RollClip's smoked obsidian veil, subtle studio optical pattern, and perimeter rim
/// so the window stays crisp and legible over any live desktop or animated wallpaper.
/// </summary>
public readonly record struct DesktopGlassProfile(
    bool EnableLiveDesktopGlass,
    bool ReducedTransparency,
    double RefractionStrength,
    double LensDisplacement,
    double RefractionWidth,
    double BlurRadius,
    double ChromaticAberration,
    double Brightness,
    double EdgeHighlight,
    double Saturation,
    uint TintRgb,
    double TintStrength,
    double VeilOpacity,
    double PatternOpacity,
    double PerimeterRimOpacity,
    double FallbackLayerOpacity)
{
    public static DesktopGlassProfile Resolve(GlassStyleProfile profile, bool reduceTransparency)
    {
        if (reduceTransparency)
        {
            return new DesktopGlassProfile(
                EnableLiveDesktopGlass: false,
                ReducedTransparency: true,
                RefractionStrength: 0.0,
                LensDisplacement: 0.0,
                RefractionWidth: 0.0,
                BlurRadius: 0.0,
                ChromaticAberration: 0.0,
                Brightness: 0.55,
                EdgeHighlight: 0.0,
                Saturation: 0.90,
                TintRgb: 0x07080D,
                TintStrength: 1.0,
                VeilOpacity: 1.0,
                PatternOpacity: 0.14,
                PerimeterRimOpacity: 0.85,
                FallbackLayerOpacity: 1.0);
        }

        return profile switch
        {
            GlassStyleProfile.Frosted => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 0.72,
                LensDisplacement: 40.0,
                RefractionWidth: 0.22,
                BlurRadius: 0.82,
                ChromaticAberration: 0.42,
                Brightness: 0.60,
                EdgeHighlight: 0.16,
                Saturation: 0.86,
                TintRgb: 0x131824,
                TintStrength: 0.44,
                VeilOpacity: 0.60,
                PatternOpacity: 0.86,
                PerimeterRimOpacity: 0.74,
                FallbackLayerOpacity: 0.0),

            GlassStyleProfile.Crystal => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 1.78,
                LensDisplacement: 96.0,
                RefractionWidth: 0.36,
                BlurRadius: 0.05,
                ChromaticAberration: 2.25,
                Brightness: 0.80,
                EdgeHighlight: 0.38,
                Saturation: 1.28,
                TintRgb: 0x081122,
                TintStrength: 0.12,
                VeilOpacity: 0.26,
                PatternOpacity: 0.36,
                PerimeterRimOpacity: 1.00,
                FallbackLayerOpacity: 0.0),

            GlassStyleProfile.Lite => new DesktopGlassProfile(
                EnableLiveDesktopGlass: false,
                ReducedTransparency: false,
                RefractionStrength: 0.0,
                LensDisplacement: 0.0,
                RefractionWidth: 0.0,
                BlurRadius: 0.0,
                ChromaticAberration: 0.0,
                Brightness: 0.75,
                EdgeHighlight: 0.0,
                Saturation: 1.0,
                TintRgb: 0x080A10,
                TintStrength: 0.0,
                VeilOpacity: 0.86,
                PatternOpacity: 0.28,
                PerimeterRimOpacity: 0.72,
                FallbackLayerOpacity: 0.32),

            _ => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 1.28,
                LensDisplacement: 72.0,
                RefractionWidth: 0.28,
                BlurRadius: 0.22,
                ChromaticAberration: 1.30,
                Brightness: 0.68,
                EdgeHighlight: 0.24,
                Saturation: 1.12,
                TintRgb: 0x0B101C,
                TintStrength: 0.26,
                VeilOpacity: 0.44,
                PatternOpacity: 0.56,
                PerimeterRimOpacity: 0.88,
                FallbackLayerOpacity: 0.0)
        };
    }

    public static (uint FpsCap, bool BatterySaverMode) ResolveCaptureCadence(
        bool motionEnabled,
        bool isArmed,
        bool isWindowActive,
        bool isMotionDemo)
    {
        if (isMotionDemo)
            return (60u, false);
        if (isArmed)
            return (15u, true);
        if (!isWindowActive)
            return (15u, true);
        if (!motionEnabled)
            return (20u, true);
        return (60u, false);
    }
}

