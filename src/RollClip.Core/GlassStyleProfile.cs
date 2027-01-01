namespace RollClip.Core;

public enum GlassStyleProfile
{
    Default = 0,
    Frosted = 1,
    Crystal = 2,
    Lite = 3,
    AppleLiquidGlass = 4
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
            GlassStyleProfile.AppleLiquidGlass => new GlassProfileMetrics(
                BlurMultiplier: 0.35,
                RefractionMultiplier: 1.55,
                DispersionMultiplier: 1.25,
                DepthEffect: 0.60,
                RimMultiplier: 1.30,
                BodyDimMultiplier: 0.46,
                EnableOpticalPipeline: true,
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
                Brightness: 0.60,
                EdgeHighlight: 0.0,
                Saturation: 0.92,
                TintRgb: 0x090C14,
                TintStrength: 1.0,
                VeilOpacity: 1.0,
                PatternOpacity: 0.0,
                PerimeterRimOpacity: 0.88,
                FallbackLayerOpacity: 1.0);
        }

        return profile switch
        {
            GlassStyleProfile.Frosted => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 0.78,
                LensDisplacement: 46.0,
                RefractionWidth: 0.24,
                BlurRadius: 0.86,
                ChromaticAberration: 0.45,
                Brightness: 0.84,
                EdgeHighlight: 0.22,
                Saturation: 0.94,
                TintRgb: 0x161D2C,
                TintStrength: 0.32,
                VeilOpacity: 0.38,
                PatternOpacity: 0.36,
                PerimeterRimOpacity: 0.86,
                FallbackLayerOpacity: 0.0),

            GlassStyleProfile.Crystal => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 1.92,
                LensDisplacement: 104.0,
                RefractionWidth: 0.38,
                BlurRadius: 0.03,
                ChromaticAberration: 2.40,
                Brightness: 1.02,
                EdgeHighlight: 0.44,
                Saturation: 1.32,
                TintRgb: 0xF4FAFF,
                TintStrength: 0.04,
                VeilOpacity: 0.06,
                PatternOpacity: 0.0,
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
                Brightness: 0.82,
                EdgeHighlight: 0.0,
                Saturation: 1.04,
                TintRgb: 0x0C101A,
                TintStrength: 0.0,
                VeilOpacity: 0.76,
                PatternOpacity: 0.0,
                PerimeterRimOpacity: 0.88,
                FallbackLayerOpacity: 0.34),

            GlassStyleProfile.AppleLiquidGlass => new DesktopGlassProfile(
                EnableLiveDesktopGlass: false,
                ReducedTransparency: false,
                RefractionStrength: 0.0,
                LensDisplacement: 0.0,
                RefractionWidth: 0.0,
                BlurRadius: 0.0,
                ChromaticAberration: 0.0,
                Brightness: 0.98,
                EdgeHighlight: 0.38,
                Saturation: 1.18,
                TintRgb: 0xEEF6FF,
                TintStrength: 0.0,
                VeilOpacity: 0.14,
                PatternOpacity: 0.0,
                PerimeterRimOpacity: 0.98,
                FallbackLayerOpacity: 1.0),

            _ => new DesktopGlassProfile(
                EnableLiveDesktopGlass: true,
                ReducedTransparency: false,
                RefractionStrength: 1.48,
                LensDisplacement: 82.0,
                RefractionWidth: 0.30,
                BlurRadius: 0.16,
                ChromaticAberration: 1.55,
                Brightness: 0.96,
                EdgeHighlight: 0.34,
                Saturation: 1.24,
                TintRgb: 0xEEF6FF,
                TintStrength: 0.08,
                VeilOpacity: 0.13,
                PatternOpacity: 0.0,
                PerimeterRimOpacity: 0.96,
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

