namespace RollClip.Core;

/// <summary>
/// Runtime lifecycle mode for the <c>LiquidGlass.Wpf</c> (SkiaSharp SkSL) rendering engine.
/// Designed so gaming capture and background operation pay zero continuous render cost.
/// </summary>
public enum AppleGlassRenderMode
{
    /// <summary>Rendering stopped and cached Skia backdrop/tone memory trimmed (armed, recording, minimized, hidden, lite, or reduce-transparency).</summary>
    Stopped = 0,

    /// <summary>Window is visible but unfocused (e.g. behind a game or another app): keep last frame static at 0 Hz with no pointer/spring loops.</summary>
    FrozenStatic = 1,

    /// <summary>Window is active and idle (not recording): respond to pointer, drag, lens, and merge interactions on demand.</summary>
    Interactive = 2
}

/// <summary>
/// Material profile indices shared with the native D3D11/HLSL stage renderer (<c>Home.hlsl</c>).
/// </summary>
public enum StageGlassMaterial : uint
{
    /// <summary>Clear Liquid Glass for floating hero controls, top navigation, and action docks.</summary>
    Clear = 0,

    /// <summary>Regular Liquid Glass with richer satin diffusion and gentler refraction for sidebars, toolbars, and toasts.</summary>
    Regular = 1,

    /// <summary>Calm frosted content sheet with subtle edge-only bevel for scrollable forms and settings panes.</summary>
    FrostedSheet = 2,

    /// <summary>Stained-glass accent tint over Clear Liquid Glass optics (e.g. armed capture toggle).</summary>
    Accent = 3
}

/// <summary>
/// Resolved <c>LiquidGlass.Skia.GlassSurfaceOptions</c>-compatible material parameters
/// fitted to real iPhone iOS 26/27 measurements in <c>shayann07/liquidglass</c>.
/// </summary>
public readonly record struct AppleGlassMaterialParams(
    bool Dark,
    float TintAmount,
    float ReducedTransparency,
    float IncreasedContrast,
    float LightX,
    float LightY);

/// <summary>
/// Resolved slider lens thumb geometry and rubber-band end-of-track stretch, derived from
/// <c>shayann07/liquidglass</c> <c>KnobSpec</c> iPhone measurements.
/// </summary>
public readonly record struct SliderLensGeometry(
    double Width,
    double Height,
    double CenterX,
    double Magnification,
    double TrackNearShiftPx,
    double TrackFarStretchPx,
    double TrackThicknessRatio);

/// <summary>
/// Spring constants matching <c>LiquidGlass.Skia.FreeButton</c> iPhone-measured physics.
/// </summary>
public readonly record struct AppleFreeButtonSprings(
    SpringSpec BalloonDown,
    SpringSpec PressUp,
    SpringSpec PullFollow,
    SpringSpec FreeRelease,
    double PullReleaseDampingX,
    double GlowInSeconds,
    double FreeGlowSeconds);

/// <summary>
/// Central policy, optical parameter mapping, dynamic lighting, slider lens geometry,
/// and SDF smooth-min merge math for RollClip's Apple Liquid Glass engine.
/// </summary>
public static class AppleLiquidGlassSpec
{
    // Resting light direction measured on iOS 27 (straight overhead, y-up negative).
    public const float RestLightX = 0f;
    public const float RestLightY = -1f;

    // KnobSpec iPhone measurements (shayann07/liquidglass KnobSpec).
    public const double KnobRestWidth = 37.0;
    public const double KnobRestHeight = 24.0;
    public const double KnobHeldWidth = 57.7;
    public const double KnobHeldHeight = 38.3;
    public const double KnobGiveLogicalPx = 9.3;
    public const double SliderStretchNear = 0.36;
    public const double SliderStretchThin = 0.50;
    public const double SwitchTrackFadeSeconds = 0.42;

    // Variant indices aligned with RollClip.App.GlassVariant.
    public const int VariantSurface = 0;
    public const int VariantElevated = 1;
    public const int VariantRecessed = 2;
    public const int VariantRail = 3;
    public const int VariantAccent = 4;

    /// <summary>
    /// Resolves the active render mode for <c>LiquidGlass.Wpf</c>.
    /// Guarantees <see cref="AppleGlassRenderMode.Stopped"/> during active gaming capture,
    /// recording, minimized, or hidden states (except during explicit <paramref name="isMotionDemo"/>).
    /// </summary>
    public static AppleGlassRenderMode ResolveMode(
        GlassStyleProfile style,
        bool reduceTransparency,
        bool isVisible,
        bool isMinimized,
        bool isActive,
        bool isReplayArmed,
        bool isSessionRecording,
        bool isCaptureBusy,
        bool isMotionDemo)
    {
        if (style != GlassStyleProfile.AppleLiquidGlass || reduceTransparency || !isVisible || isMinimized)
            return AppleGlassRenderMode.Stopped;

        if (isMotionDemo)
            return AppleGlassRenderMode.Interactive;

        if (isReplayArmed || isSessionRecording || isCaptureBusy)
            return AppleGlassRenderMode.Stopped;

        if (!isActive)
            return AppleGlassRenderMode.FrozenStatic;

        return AppleGlassRenderMode.Interactive;
    }

    /// <summary>
    /// Resolves iPhone-measured <c>TintAmount</c> (0..100, where lower is clearer), accessibility
    /// flags, and resting overhead key light for a RollClip glass variant.
    /// </summary>
    public static AppleGlassMaterialParams ResolveSurfaceParams(
        int variantIndex,
        bool reduceTransparency,
        bool highContrast = false)
    {
        var tint = variantIndex switch
        {
            VariantElevated => 24f,
            VariantRecessed => 64f,
            VariantRail => 34f,
            VariantAccent => 34f,
            _ => 52f // Surface
        };

        return new AppleGlassMaterialParams(
            Dark: true,
            TintAmount: tint,
            ReducedTransparency: reduceTransparency ? 1f : 0f,
            IncreasedContrast: highContrast ? 1f : 0f,
            LightX: RestLightX,
            LightY: RestLightY);
    }

    /// <summary>
    /// Tilts the specular key light vector smoothly around Apple's measured overhead light
    /// <c>(0, -1)</c> in response to normalized pointer coordinates <c>[-1, 1]</c>, returning a
    /// unit-length vector suitable for <c>GlassSurfaceOptions.LightX/LightY</c>.
    /// </summary>
    public static (float LightX, float LightY) ComputeDynamicLightVector(
        double normalizedX,
        double normalizedY,
        double influence)
    {
        if (!double.IsFinite(normalizedX) || !double.IsFinite(normalizedY) || !double.IsFinite(influence))
            return (RestLightX, RestLightY);

        var t = Math.Clamp(influence, 0.0, 1.0);
        if (t <= 0.0001)
            return (RestLightX, RestLightY);

        var nx = Math.Clamp(normalizedX, -1.0, 1.0);
        var ny = Math.Clamp(normalizedY, -1.0, 1.0);

        // Bounded horizontal tilt (±0.52) and vertical tilt (-1.0..-0.68) so rims stay naturally top-lit.
        var targetX = nx * 0.52;
        var targetY = -0.84 + ny * 0.16;

        var rawX = RestLightX + (targetX - RestLightX) * t;
        var rawY = RestLightY + (targetY - RestLightY) * t;
        var len = double.Hypot(rawX, rawY);
        if (len <= 1e-6)
            return (RestLightX, RestLightY);

        return ((float)(rawX / len), (float)(rawY / len));
    }

    /// <summary>
    /// Computes the magnifying glass slider thumb bubble dimensions, optical magnification,
    /// and rubber-band over-drag stretch proportional to iPhone measurements in <c>KnobSpec</c>.
    /// </summary>
    public static SliderLensGeometry ComputeSliderLensGeometry(
        double trackWidth,
        double thumbCenterX,
        double dragProgress,
        double overdragPx,
        double restWidth = 22.0,
        double restHeight = 14.0)
    {
        var safeTrack = Math.Max(double.IsFinite(trackWidth) ? trackWidth : 100.0, 1.0);
        var safeRestW = Math.Max(double.IsFinite(restWidth) ? restWidth : 22.0, 8.0);
        var safeRestH = Math.Max(double.IsFinite(restHeight) ? restHeight : 14.0, 8.0);
        var p = Math.Clamp(double.IsFinite(dragProgress) ? dragProgress : 0.0, 0.0, 1.0);

        // Held scale ratio derived from iPhone KnobSpec: 57.7 / 37.0 ≈ 1.5595, 38.3 / 24.0 ≈ 1.5958.
        const double heldWidthRatio = KnobHeldWidth / KnobRestWidth;
        const double heldHeightRatio = KnobHeldHeight / KnobRestHeight;

        var width = safeRestW * (1.0 + (heldWidthRatio - 1.0) * p);
        var height = safeRestH * (1.0 + (heldHeightRatio - 1.0) * p);
        var magnification = 1.0 + 0.42 * p;

        // Tanh-damped rubber-band give past track ends capped at KnobGiveLogicalPx.
        var safeOver = double.IsFinite(overdragPx) ? overdragPx : 0.0;
        var give = Math.Abs(safeOver) > 0.01
            ? Math.Sign(safeOver) * KnobGiveLogicalPx * Math.Tanh(Math.Abs(safeOver) / 59.0)
            : 0.0;

        var absGiveRatio = Math.Clamp(Math.Abs(give) / KnobGiveLogicalPx, 0.0, 1.0);
        var stretchNear = give * SliderStretchNear;
        var stretchFar = give;
        var thicknessRatio = 1.0 - (1.0 - SliderStretchThin) * absGiveRatio;

        // When dragging past the edge, elongate the bubble gently along the pull axis.
        if (absGiveRatio > 0.001)
        {
            width *= 1.0 + 0.10 * absGiveRatio;
            height *= 1.0 - 0.08 * absGiveRatio;
        }

        var rawCenter = double.IsFinite(thumbCenterX) ? thumbCenterX : 0.0;
        var centerX = Math.Clamp(rawCenter, 0.0, safeTrack) + give;

        return new SliderLensGeometry(
            Width: width,
            Height: height,
            CenterX: centerX,
            Magnification: magnification,
            TrackNearShiftPx: stretchNear,
            TrackFarStretchPx: stretchFar,
            TrackThicknessRatio: thicknessRatio);
    }

    /// <summary>
    /// Polynomial smooth minimum (Inigo Quilez / liquid glass SDF union) producing a C1-continuous
    /// liquid neck between two signed distances <paramref name="d1"/> and <paramref name="d2"/>.
    /// </summary>
    public static double SmoothMinSdf(double d1, double d2, double k)
    {
        if (!double.IsFinite(d1)) return double.IsFinite(d2) ? d2 : 0.0;
        if (!double.IsFinite(d2)) return d1;
        if (!double.IsFinite(k) || k <= 1e-6)
            return Math.Min(d1, d2);

        var h = Math.Clamp(0.5 + 0.5 * (d2 - d1) / k, 0.0, 1.0);
        return d2 * (1.0 - h) + d1 * h - k * h * (1.0 - h);
    }

    /// <summary>
    /// Computes normalized liquid neck fusion strength in <c>[0, 1]</c> from edge-to-edge gap,
    /// container merge spacing, and element formation/expansion factor.
    /// </summary>
    public static double ComputeMergeNeckStrength(double gapPx, double mergeSpacingPx, double formation = 1.0)
    {
        if (!double.IsFinite(gapPx) || !double.IsFinite(mergeSpacingPx) || !double.IsFinite(formation))
            return 0.0;
        if (mergeSpacingPx <= 0.0)
            return 0.0;

        var f = Math.Clamp(formation, 0.0, 1.0);
        if (f <= 0.0)
            return 0.0;

        var raw = 1.0 - Math.Clamp(gapPx / mergeSpacingPx, 0.0, 1.0);
        var smooth = raw * raw * (3.0 - 2.0 * raw);
        return smooth * f;
    }

    /// <summary>
    /// Spring constants matching <c>LiquidGlass.Skia.FreeButton</c> fitted to iOS 26 recordings.
    /// </summary>
    public static AppleFreeButtonSprings ComputeAppleFreeButtonSpec()
        => new(
            BalloonDown: new SpringSpec(0.62, 644.0, GlassMotion.RestThreshold),
            PressUp: new SpringSpec(0.72, 700.0, GlassMotion.RestThreshold),
            PullFollow: new SpringSpec(1.0, 2500.0, GlassMotion.RestThreshold, AllowOvershoot: false),
            FreeRelease: new SpringSpec(0.45, 264.0, GlassMotion.RestThreshold),
            PullReleaseDampingX: 0.30,
            GlowInSeconds: 0.09,
            FreeGlowSeconds: 0.35);

    // Independent continuous-corner superellipse constants (Liquid Glass Engineering spec, not Apple constants).
    public const double ContinuousCornerExtent = 1.528;
    public const double ContinuousCornerExponent = 3.26;

    /// <summary>
    /// Computes the continuous-corner superellipse extent and exponent for a rectangle of
    /// size (<paramref name="width"/>, <paramref name="height"/>) and nominal corner radius.
    /// Smoothly blends exponent from <c>3.26</c> toward <c>2.0</c> as the shape approaches a capsule.
    /// </summary>
    public static (double Extent, double Exponent) ComputeSuperellipseParams(double width, double height, double radius)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || !double.IsFinite(radius))
            return (0.0, 2.0);

        var halfMin = Math.Max(0.0, Math.Min(width, height) * 0.5);
        if (halfMin <= 0.0)
            return (0.0, 2.0);

        if (radius < 0.0)
            return (halfMin, 2.0);

        var raw = ContinuousCornerExtent * radius;
        var extent = Math.Min(raw, halfMin);
        var ratio = Math.Clamp((raw / halfMin - 0.75) / 0.25, 0.0, 1.0);
        var smooth = ratio * ratio * (3.0 - 2.0 * ratio);
        var exponent = ContinuousCornerExponent + (2.0 - ContinuousCornerExponent) * smooth;
        return (extent, exponent);
    }

    /// <summary>
    /// Evaluates the signed distance (negative inside) and outward unit normal for a centered
    /// continuous-corner superellipse rectangle, mirroring <c>Home.hlsl</c>.
    /// </summary>
    public static (double Distance, double Nx, double Ny) EvaluateSuperellipseSdf(
        double px, double py, double width, double height, double radius)
    {
        if (!double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(width) || !double.IsFinite(height))
            return (0.0, 0.0, -1.0);

        var safeW = Math.Max(width, 0.001);
        var safeH = Math.Max(height, 0.001);
        var (e, n) = ComputeSuperellipseParams(safeW, safeH, radius);
        var sx = px < 0.0 ? -1.0 : 1.0;
        var sy = py < 0.0 ? -1.0 : 1.0;
        var qx = Math.Abs(px) - (safeW * 0.5 - e);
        var qy = Math.Abs(py) - (safeH * 0.5 - e);

        if (qx > 0.0 && qy > 0.0)
        {
            var k = Math.Max(qx, qy);
            var ux = qx / k;
            var uy = qy / k;
            var m = k * Math.Pow(Math.Pow(ux, n) + Math.Pow(uy, n), 1.0 / n);
            if (m < 1e-6)
            {
                const double invSqrt2 = 0.7071067811865476;
                return (-e, sx * invSqrt2, sy * invSqrt2);
            }
            var gx = Math.Pow(qx / m, n - 1.0);
            var gy = Math.Pow(qy / m, n - 1.0);
            var gl = double.Hypot(gx, gy);
            if (gl <= 1e-6)
                return (m - e, sx, 0.0);
            return ((m - e) / gl, sx * gx / gl, sy * gy / gl);
        }

        if (qx > qy)
            return (qx - e, sx, 0.0);

        return (qy - e, 0.0, sy);
    }

    /// <summary>
    /// Policy gate determining whether the native D3D11/HLSL stage glass renderer should run
    /// across Home, Library, and Settings. Guarantees zero overhead during capture, recording,
    /// high-contrast, reduced-transparency, minimized, or inactive states.
    /// </summary>
    public static bool ShouldEnableStageGlass(
        GlassStyleProfile style,
        bool reduceTransparency,
        bool highContrast,
        bool isLoaded,
        bool isVisible,
        bool isActive,
        bool isMinimized,
        bool isCaptureBusy,
        bool isReplayArmed,
        bool isSessionRecording,
        bool hasActiveCapture,
        bool homeVisible,
        bool libraryVisible,
        bool settingsVisible)
        => style == GlassStyleProfile.AppleLiquidGlass
            && !reduceTransparency
            && !highContrast
            && isLoaded
            && isVisible
            && isActive
            && !isMinimized
            && !isCaptureBusy
            && !isReplayArmed
            && !isSessionRecording
            && !hasActiveCapture
            && (homeVisible || libraryVisible || settingsVisible);
}
