using RollClip.Core;

namespace RollClip.Tests;

public sealed class LiquidGlassAndMotionTests
{
    [Fact]
    public void CircleMap_FollowsCircularLensProfileAndStaysBounded()
    {
        Assert.Equal(0.0, OpticalLensMath.CircleMap(0.0), precision: 6);
        Assert.Equal(0.0, OpticalLensMath.CircleMap(-0.5), precision: 6);
        Assert.True(OpticalLensMath.CircleMap(1.0) > 0.985 && OpticalLensMath.CircleMap(1.0) <= 1.0);
        Assert.Equal(OpticalLensMath.CircleMap(1.0), OpticalLensMath.CircleMap(1.5), precision: 6);

        var prev = -1.0;
        for (var i = 0; i <= 20; i++)
        {
            var x = i / 20.0;
            var y = OpticalLensMath.CircleMap(x);
            Assert.True(y >= prev, $"CircleMap must be monotonic at x={x}");
            prev = y;
        }
    }

    [Fact]
    public void CornerDispersionWeight_ZeroOnAxesAndPeaksAtCorners()
    {
        Assert.Equal(0.0, OpticalLensMath.CornerDispersionWeight(0, 20, 100, 40), precision: 6);
        Assert.Equal(0.0, OpticalLensMath.CornerDispersionWeight(50, 0, 100, 40), precision: 6);
        Assert.Equal(1.0, OpticalLensMath.CornerDispersionWeight(100, 40, 100, 40), precision: 6);
        Assert.Equal(-1.0, OpticalLensMath.CornerDispersionWeight(-100, 40, 100, 40), precision: 6);
        Assert.Equal(1.0, OpticalLensMath.CornerDispersionWeight(-100, -40, 100, 40), precision: 6);
    }

    [Fact]
    public void GlassProfileMetrics_LiteAndReduceTransparencyDisableShaderAndBlur()
    {
        var lite = GlassProfileMetrics.Resolve(GlassStyleProfile.Lite, reduceTransparency: false);
        Assert.False(lite.EnableOpticalPipeline);
        Assert.Equal(0.0, lite.BlurMultiplier);
        Assert.Equal(0.0, lite.RefractionMultiplier);
        Assert.Equal(0.0, lite.DispersionMultiplier);
        Assert.Equal(0.0, lite.DepthEffect);
        Assert.False(lite.SolidSurface);

        foreach (var profile in Enum.GetValues<GlassStyleProfile>())
        {
            var reduced = GlassProfileMetrics.Resolve(profile, reduceTransparency: true);
            Assert.False(reduced.EnableOpticalPipeline);
            Assert.True(reduced.SolidSurface);
            Assert.Equal(0.0, reduced.BlurMultiplier);
            Assert.Equal(0.0, reduced.RefractionMultiplier);
            Assert.Equal(0.0, reduced.DispersionMultiplier);
            Assert.Equal(0.0, reduced.DepthEffect);
            Assert.Equal((byte)0xFA, reduced.ScaleAlpha(0x6C, 0xFA));
        }
    }

    [Fact]
    public void GlassProfileMetrics_PresetsDifferentiateBlurRefractionAndDispersion()
    {
        var def = GlassProfileMetrics.Resolve(GlassStyleProfile.Default, false);
        var frosted = GlassProfileMetrics.Resolve(GlassStyleProfile.Frosted, false);
        var crystal = GlassProfileMetrics.Resolve(GlassStyleProfile.Crystal, false);

        Assert.True(def.EnableOpticalPipeline);
        Assert.True(frosted.EnableOpticalPipeline);
        Assert.True(crystal.EnableOpticalPipeline);

        Assert.True(frosted.BlurMultiplier > def.BlurMultiplier);
        Assert.True(frosted.BodyDimMultiplier > def.BodyDimMultiplier);
        Assert.True(crystal.BlurMultiplier < def.BlurMultiplier);
        Assert.True(crystal.RefractionMultiplier > def.RefractionMultiplier);
        Assert.True(crystal.DispersionMultiplier > def.DispersionMultiplier);
        Assert.True(crystal.DepthEffect > def.DepthEffect);
        Assert.True(crystal.RimMultiplier > def.RimMultiplier);
    }

    [Fact]
    public void DesktopGlassProfile_DifferentiatesAllModesAndPreservesLegibility()
    {
        var def = DesktopGlassProfile.Resolve(GlassStyleProfile.Default, reduceTransparency: false);
        var frosted = DesktopGlassProfile.Resolve(GlassStyleProfile.Frosted, reduceTransparency: false);
        var crystal = DesktopGlassProfile.Resolve(GlassStyleProfile.Crystal, reduceTransparency: false);
        var lite = DesktopGlassProfile.Resolve(GlassStyleProfile.Lite, reduceTransparency: false);

        Assert.True(def.EnableLiveDesktopGlass);
        Assert.True(frosted.EnableLiveDesktopGlass);
        Assert.True(crystal.EnableLiveDesktopGlass);
        Assert.False(lite.EnableLiveDesktopGlass);
        Assert.False(lite.ReducedTransparency);

        // Clear Default & Crystal keep pattern transparent and pass vivid background colors through.
        Assert.InRange(def.VeilOpacity, 0.10, 0.16);
        Assert.InRange(def.Brightness, 0.92, 1.02);
        Assert.InRange(def.Saturation, 1.18, 1.30);
        Assert.Equal(0.0, def.PatternOpacity);

        // Frosted diffuses heavily with stronger veil and subtle satin texture; Crystal clarifies with deep prism.
        Assert.True(frosted.BlurRadius > def.BlurRadius);
        Assert.InRange(frosted.VeilOpacity, 0.34, 0.44);
        Assert.True(frosted.PatternOpacity > 0.0);
        Assert.True(frosted.TintStrength > def.TintStrength);
        Assert.True(frosted.ChromaticAberration < def.ChromaticAberration);

        Assert.InRange(crystal.BlurRadius, 0.02, 0.05);
        Assert.InRange(crystal.VeilOpacity, 0.05, 0.08);
        Assert.Equal(0.0, crystal.PatternOpacity);
        Assert.True(crystal.RefractionStrength > def.RefractionStrength);
        Assert.True(crystal.LensDisplacement > def.LensDisplacement);
        Assert.True(crystal.RefractionWidth > def.RefractionWidth);
        Assert.True(crystal.ChromaticAberration > def.ChromaticAberration);
        Assert.True(crystal.EdgeHighlight > def.EdgeHighlight);
        Assert.InRange(lite.VeilOpacity, 0.65, 0.88);
    }

    [Fact]
    public void DesktopGlassProfile_ReduceTransparencyOverridesEveryPresetWithSolidSurface()
    {
        foreach (var profile in Enum.GetValues<GlassStyleProfile>())
        {
            var reduced = DesktopGlassProfile.Resolve(profile, reduceTransparency: true);
            Assert.False(reduced.EnableLiveDesktopGlass);
            Assert.True(reduced.ReducedTransparency);
            Assert.Equal(0.0, reduced.RefractionStrength);
            Assert.Equal(0.0, reduced.BlurRadius);
            Assert.Equal(0.0, reduced.ChromaticAberration);
            Assert.Equal(0.0, reduced.PatternOpacity);
            Assert.Equal(1.0, reduced.VeilOpacity);
            Assert.Equal(1.0, reduced.FallbackLayerOpacity);
        }
    }

    [Fact]
    public void DesktopGlassProfile_CaptureCadenceThrottlesWhenRecordingInactiveOrLowMotion()
    {
        Assert.Equal((60u, false), DesktopGlassProfile.ResolveCaptureCadence(
            motionEnabled: true, isArmed: false, isWindowActive: true, isMotionDemo: false));
        Assert.Equal((60u, false), DesktopGlassProfile.ResolveCaptureCadence(
            motionEnabled: false, isArmed: true, isWindowActive: false, isMotionDemo: true));
        Assert.Equal((15u, true), DesktopGlassProfile.ResolveCaptureCadence(
            motionEnabled: true, isArmed: true, isWindowActive: true, isMotionDemo: false));
        Assert.Equal((15u, true), DesktopGlassProfile.ResolveCaptureCadence(
            motionEnabled: true, isArmed: false, isWindowActive: false, isMotionDemo: false));
        Assert.Equal((20u, true), DesktopGlassProfile.ResolveCaptureCadence(
            motionEnabled: false, isArmed: false, isWindowActive: true, isMotionDemo: false));
    }

    [Fact]
    public void SpringPhysics_PreservesVelocityOnInterruptionAndSettlesAtRestThreshold()
    {
        const double dt = 1.0 / 60.0;
        var value = 0.0;
        var velocity = 0.0;

        // Drive toward 1.0 for 5 frames to build positive momentum.
        for (var i = 0; i < 5; i++)
        {
            var step = SpringPhysics.Step(value, velocity, 1.0, GlassMotion.Morph, dt);
            value = step.Value;
            velocity = step.Velocity;
            Assert.False(step.Settled);
        }

        Assert.True(velocity > 1.0, "Spring should have built positive velocity before interruption.");

        // Interrupt mid-flight and retarget back to 0.0 preserving live velocity.
        var interruptedStep = SpringPhysics.Step(value, velocity, 0.0, GlassMotion.Morph, dt);
        Assert.True(interruptedStep.Value > value - 0.05, "Velocity-preserving retarget should not snap discontinuously.");

        value = interruptedStep.Value;
        velocity = interruptedStep.Velocity;
        var settled = false;
        for (var i = 0; i < 240; i++)
        {
            var step = SpringPhysics.Step(value, velocity, 0.0, GlassMotion.Morph, dt);
            value = step.Value;
            velocity = step.Velocity;
            if (step.Settled)
            {
                settled = true;
                break;
            }
        }

        Assert.True(settled, "Spring must converge within rest threshold 0.0005.");
        Assert.Equal(0.0, value);
        Assert.Equal(0.0, velocity);
    }

    [Fact]
    public void SpringPhysics_AsymmetricPresets_BounceOnEntranceAndZeroOvershootOnExit()
    {
        const double dt = 1.0 / 120.0;
        Assert.True(GlassMotion.Unfold.DampingRatio < 1.0);
        Assert.True(GlassMotion.Morph.DampingRatio < 1.0);
        Assert.True(GlassMotion.Pop.DampingRatio < 1.0);
        Assert.Equal(1.0, GlassMotion.Fold.DampingRatio);
        Assert.Equal(1.0, GlassMotion.Dismiss.DampingRatio);
        Assert.True(GlassMotion.Fold.Stiffness > GlassMotion.Unfold.Stiffness);

        // Entrance with Morph overshoots target 1.0 slightly.
        var value = 0.0;
        var velocity = 0.0;
        var maxSeen = 0.0;
        for (var i = 0; i < 240; i++)
        {
            var step = SpringPhysics.Step(value, velocity, 1.0, GlassMotion.Morph, dt);
            value = step.Value;
            velocity = step.Velocity;
            maxSeen = Math.Max(maxSeen, value);
            if (step.Settled)
                break;
        }
        Assert.True(maxSeen > 1.02, "Morph entrance should exhibit organic spring overshoot.");

        // Exit with Fold/Dismiss must never overshoot below 0.0.
        value = 1.0;
        velocity = 0.0;
        var minSeen = 1.0;
        for (var i = 0; i < 240; i++)
        {
            var step = SpringPhysics.Step(value, velocity, 0.0, GlassMotion.Fold, dt);
            value = step.Value;
            velocity = step.Velocity;
            minSeen = Math.Min(minSeen, value);
            if (step.Settled)
                break;
        }
        Assert.True(minSeen >= 0.0, "Fold exit must be critically damped with zero bounce below target.");
        Assert.Equal(0.0, value);
    }

    [Fact]
    public void SpringPhysics_StepOpacity_NeverOvershootsEvenWithUnderdampedSpec()
    {
        const double dt = 1.0 / 120.0;
        var opacity = 0.0;
        var velocity = 12.0; // Deliberately aggressive velocity kick

        for (var i = 0; i < 240; i++)
        {
            var step = SpringPhysics.StepOpacity(opacity, velocity, 1.0, GlassMotion.Pop, dt);
            Assert.InRange(step.Value, 0.0, 1.0);
            Assert.True(step.Value >= opacity - 1e-9, "Opacity rising toward 1.0 must never bounce back.");
            opacity = step.Value;
            velocity = step.Velocity;
            if (step.Settled)
                break;
        }
        Assert.Equal(1.0, opacity);

        // Now fade out from 1.0 -> 0.0 and ensure zero bounce below 0.0.
        velocity = -12.0;
        for (var i = 0; i < 240; i++)
        {
            var step = SpringPhysics.StepOpacity(opacity, velocity, 0.0, GlassMotion.Pop, dt);
            Assert.InRange(step.Value, 0.0, 1.0);
            Assert.True(step.Value <= opacity + 1e-9, "Opacity fading toward 0.0 must never rebound.");
            opacity = step.Value;
            velocity = step.Velocity;
            if (step.Settled)
                break;
        }
        Assert.Equal(0.0, opacity);
    }

    [Fact]
    public void LiquidTransform_SwellsOnPressDampsDragWithTanhAndWobblesOutOfPhase()
    {
        Assert.Equal(90, GlassMotion.MinPressMillis);

        var pressed = SpringPhysics.ComputeLiquidTransform(120, 40, pressProgress: 1.0, dragOffsetX: 0, dragOffsetY: 0, wobble: 0);
        Assert.True(pressed.ScaleX > 1.0 && pressed.ScaleY > 1.0);

        var extremeDrag = SpringPhysics.ComputeLiquidTransform(120, 40, pressProgress: 1.0, dragOffsetX: 5000, dragOffsetY: -5000, wobble: 0);
        Assert.True(Math.Abs(extremeDrag.TranslateX) <= 40 * 0.20 + 1e-6);
        Assert.True(Math.Abs(extremeDrag.TranslateY) <= 40 * 0.20 + 1e-6);
        Assert.InRange(extremeDrag.ScaleX, 0.85, 1.15);
        Assert.InRange(extremeDrag.ScaleY, 0.85, 1.15);

        var wobble = SpringPhysics.ComputeLiquidTransform(120, 40, pressProgress: 0.0, dragOffsetX: 0, dragOffsetY: 0, wobble: 1.0);
        Assert.True(wobble.ScaleX > 1.0, "Positive wobble must expand ScaleX.");
        Assert.True(wobble.ScaleY < 1.0, "Positive wobble must compress ScaleY in opposite phase.");
    }

    [Theory]
    [InlineData(0, 0.03, 1.03)]
    [InlineData(1, 0.03, 1.07)]
    [InlineData(1, 0, 1.07)]
    public void ButtonSwellUsesOneScaleForPointerAndPress(double press, double hover, double expected)
    {
        var pose = SpringPhysics.ComputeLiquidTransform(80, 80, press, 0, 0, 0, tiltScale: hover);
        Assert.Equal(expected, pose.ScaleX, 6);
        Assert.Equal(expected, pose.ScaleY, 6);
    }

    [Fact]
    public void RepeatedDirectionChangesSettleAtLastSelection()
    {
        double position = 0, velocity = 0;
        foreach (var target in new[] { 1, 0, 1, 0, 1 })
        {
            for (var i = 0; i < 5; i++)
            {
                var step = SpringPhysics.Step(position, velocity, target, GlassMotion.ThumbSlide, 1d / 60);
                position = step.Value;
                velocity = step.Velocity;
            }
        }
        for (var i = 0; i < 120; i++)
        {
            var step = SpringPhysics.Step(position, velocity, 1, GlassMotion.ThumbSlide, 1d / 60);
            position = step.Value;
            velocity = step.Velocity;
        }
        Assert.Equal(1, position, 6);
        Assert.Equal(0, velocity, 6);
    }

    [Fact]
    public void AppleLiquidGlass_ProfileMetricsAndDesktopProfile_PreserveExistingAndSupportReduceTransparency()
    {
        Assert.Equal(4, (int)GlassStyleProfile.AppleLiquidGlass);

        var metrics = GlassProfileMetrics.Resolve(GlassStyleProfile.AppleLiquidGlass, reduceTransparency: false);
        Assert.True(metrics.EnableOpticalPipeline);
        Assert.False(metrics.SolidSurface);
        Assert.InRange(metrics.BlurMultiplier, 0.25, 0.45);
        Assert.True(metrics.RefractionMultiplier > GlassProfileMetrics.Resolve(GlassStyleProfile.Default, false).RefractionMultiplier);
        Assert.True(metrics.RimMultiplier > GlassProfileMetrics.Resolve(GlassStyleProfile.Default, false).RimMultiplier);

        var desktop = DesktopGlassProfile.Resolve(GlassStyleProfile.AppleLiquidGlass, reduceTransparency: false);
        Assert.False(desktop.EnableLiveDesktopGlass);
        Assert.False(desktop.ReducedTransparency);
        Assert.Equal(0.0, desktop.PatternOpacity);
        Assert.Equal(1.0, desktop.FallbackLayerOpacity);
        Assert.InRange(desktop.VeilOpacity, 0.10, 0.18);
        Assert.InRange(desktop.PerimeterRimOpacity, 0.90, 1.0);

        var reducedDesktop = DesktopGlassProfile.Resolve(GlassStyleProfile.AppleLiquidGlass, reduceTransparency: true);
        Assert.False(reducedDesktop.EnableLiveDesktopGlass);
        Assert.True(reducedDesktop.ReducedTransparency);
        Assert.Equal(1.0, reducedDesktop.VeilOpacity);
    }

    [Fact]
    public void AppleGlassRenderPolicy_StopsDuringCaptureHiddenMinimizedOrOtherStyles_AndFreezesWhenUnfocused()
    {
        // Active AppleLiquidGlass -> Interactive
        Assert.Equal(AppleGlassRenderMode.Interactive, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, reduceTransparency: false,
            isVisible: true, isMinimized: false, isActive: true,
            isReplayArmed: false, isSessionRecording: false, isCaptureBusy: false, isMotionDemo: false));

        // Unfocused behind a game/window -> FrozenStatic (0 Hz)
        Assert.Equal(AppleGlassRenderMode.FrozenStatic, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, reduceTransparency: false,
            isVisible: true, isMinimized: false, isActive: false,
            isReplayArmed: false, isSessionRecording: false, isCaptureBusy: false, isMotionDemo: false));

        // Armed, session recording, or capture busy -> Stopped (memory trimmed)
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, true, false, true, true, false, false, false));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, true, false, true, false, true, false, false));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, true, false, true, false, false, true, false));

        // Hidden, minimized, reduced transparency, or non-Apple style -> Stopped
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, false, false, true, false, false, false, false));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, true, true, true, false, false, false, false));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, true, true, false, true, false, false, false, false));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.Default, false, true, false, true, false, false, false, false));

        // Motion demo stays Interactive while visible & not minimized
        Assert.Equal(AppleGlassRenderMode.Interactive, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, false, true, false, false, true, false, false, true));
        Assert.Equal(AppleGlassRenderMode.Stopped, AppleLiquidGlassSpec.ResolveMode(
            GlassStyleProfile.AppleLiquidGlass, true, true, false, true, false, false, false, true));
    }

    [Fact]
    public void AppleLiquidGlassSpec_SurfaceParams_DifferentiateVariantsAndAccessibility()
    {
        var elevated = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantElevated, false);
        var surface = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantSurface, false);
        var recessed = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantRecessed, false);
        var rail = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantRail, false);
        var accent = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantAccent, false);

        Assert.True(elevated.Dark && surface.Dark && recessed.Dark);
        Assert.True(elevated.TintAmount < surface.TintAmount);
        Assert.True(surface.TintAmount < recessed.TintAmount);
        Assert.Equal(rail.TintAmount, accent.TintAmount);
        Assert.Equal(0f, elevated.LightX);
        Assert.Equal(-1f, elevated.LightY);
        Assert.Equal(0f, elevated.ReducedTransparency);
        Assert.Equal(0f, elevated.IncreasedContrast);

        var accessible = AppleLiquidGlassSpec.ResolveSurfaceParams(AppleLiquidGlassSpec.VariantSurface, reduceTransparency: true, highContrast: true);
        Assert.Equal(1f, accessible.ReducedTransparency);
        Assert.Equal(1f, accessible.IncreasedContrast);
    }

    [Fact]
    public void AppleLiquidGlassSpec_DynamicLightVector_ReturnsUnitVectorAndRespectsRestAndInfluence()
    {
        var rest = AppleLiquidGlassSpec.ComputeDynamicLightVector(1.0, 0.5, 0.0);
        Assert.Equal(0f, rest.LightX);
        Assert.Equal(-1f, rest.LightY);

        var nan = AppleLiquidGlassSpec.ComputeDynamicLightVector(double.NaN, 0.0, 1.0);
        Assert.Equal(0f, nan.LightX);
        Assert.Equal(-1f, nan.LightY);

        var left = AppleLiquidGlassSpec.ComputeDynamicLightVector(-1.0, 0.0, 1.0);
        var right = AppleLiquidGlassSpec.ComputeDynamicLightVector(1.0, 0.0, 1.0);
        Assert.True(left.LightX < 0f && right.LightX > 0f);
        Assert.Equal(-left.LightX, right.LightX, 5);
        Assert.True(left.LightY < -0.6f && right.LightY < -0.6f);
        Assert.Equal(1.0, Math.Sqrt(left.LightX * left.LightX + left.LightY * left.LightY), 5);
        Assert.Equal(1.0, Math.Sqrt(right.LightX * right.LightX + right.LightY * right.LightY), 5);

        // Extreme coordinates clamp cleanly.
        var clamped = AppleLiquidGlassSpec.ComputeDynamicLightVector(50.0, 50.0, 5.0);
        var maxExpected = AppleLiquidGlassSpec.ComputeDynamicLightVector(1.0, 1.0, 1.0);
        Assert.Equal(maxExpected.LightX, clamped.LightX, 5);
        Assert.Equal(maxExpected.LightY, clamped.LightY, 5);
    }

    [Fact]
    public void AppleLiquidGlassSpec_SliderLensGeometry_ScalesOnDragAndStretchesOnOverdrag()
    {
        var rest = AppleLiquidGlassSpec.ComputeSliderLensGeometry(200, 100, dragProgress: 0.0, overdragPx: 0.0);
        Assert.Equal(22.0, rest.Width, 4);
        Assert.Equal(14.0, rest.Height, 4);
        Assert.Equal(100.0, rest.CenterX, 4);
        Assert.Equal(1.0, rest.Magnification, 4);
        Assert.Equal(1.0, rest.TrackThicknessRatio, 4);
        Assert.Equal(0.0, rest.TrackFarStretchPx, 4);

        var held = AppleLiquidGlassSpec.ComputeSliderLensGeometry(200, 100, dragProgress: 1.0, overdragPx: 0.0);
        Assert.True(held.Width > rest.Width * 1.5);
        Assert.True(held.Height > rest.Height * 1.5);
        Assert.True(held.Magnification > 1.35 && held.Magnification <= 1.5);

        var overRight = AppleLiquidGlassSpec.ComputeSliderLensGeometry(200, 200, dragProgress: 1.0, overdragPx: 120.0);
        Assert.True(overRight.CenterX > 200.0 && overRight.CenterX <= 200.0 + AppleLiquidGlassSpec.KnobGiveLogicalPx + 0.01);
        Assert.True(overRight.TrackFarStretchPx > 0.0);
        Assert.True(overRight.TrackNearShiftPx > 0.0 && overRight.TrackNearShiftPx < overRight.TrackFarStretchPx);
        Assert.InRange(overRight.TrackThicknessRatio, AppleLiquidGlassSpec.SliderStretchThin - 0.001, 1.0);
        Assert.True(overRight.Width > held.Width);

        var overLeft = AppleLiquidGlassSpec.ComputeSliderLensGeometry(200, 0, dragProgress: 1.0, overdragPx: -120.0);
        Assert.True(overLeft.CenterX < 0.0 && overLeft.CenterX >= -AppleLiquidGlassSpec.KnobGiveLogicalPx - 0.01);
        Assert.True(overLeft.TrackFarStretchPx < 0.0);
    }

    [Fact]
    public void AppleLiquidGlassSpec_SmoothMinSdfAndMergeNeckStrength_AreContinuousAndBounded()
    {
        // Zero smoothing falls back to exact hard min.
        Assert.Equal(3.0, AppleLiquidGlassSpec.SmoothMinSdf(3.0, 5.0, 0.0), 6);
        Assert.Equal(3.0, AppleLiquidGlassSpec.SmoothMinSdf(5.0, 3.0, -2.0), 6);

        // Positive smoothing strictly rounds the union corner below min(d1, d2).
        var hard = Math.Min(2.0, 2.0);
        var smooth = AppleLiquidGlassSpec.SmoothMinSdf(2.0, 2.0, 12.0);
        Assert.True(smooth < hard);
        Assert.Equal(2.0 - 12.0 * 0.25, smooth, 6);

        // Symmetry and NaN safety.
        Assert.Equal(AppleLiquidGlassSpec.SmoothMinSdf(1.5, 4.0, 8.0), AppleLiquidGlassSpec.SmoothMinSdf(4.0, 1.5, 8.0), 6);
        Assert.Equal(4.0, AppleLiquidGlassSpec.SmoothMinSdf(double.NaN, 4.0, 8.0), 6);

        // Merge neck strength transitions smoothly 1 -> 0 across spacing.
        Assert.Equal(1.0, AppleLiquidGlassSpec.ComputeMergeNeckStrength(0.0, 24.0, 1.0), 6);
        Assert.Equal(0.5, AppleLiquidGlassSpec.ComputeMergeNeckStrength(12.0, 24.0, 1.0), 6);
        Assert.Equal(0.0, AppleLiquidGlassSpec.ComputeMergeNeckStrength(24.0, 24.0, 1.0), 6);
        Assert.Equal(0.0, AppleLiquidGlassSpec.ComputeMergeNeckStrength(40.0, 24.0, 1.0), 6);
        Assert.Equal(0.0, AppleLiquidGlassSpec.ComputeMergeNeckStrength(0.0, 24.0, 0.0), 6);
        Assert.Equal(0.0, AppleLiquidGlassSpec.ComputeMergeNeckStrength(0.0, 0.0, 1.0), 6);
    }

    [Fact]
    public void AppleLiquidGlassSpec_FreeButtonSprings_MatchMeasuredParameters()
    {
        var springs = AppleLiquidGlassSpec.ComputeAppleFreeButtonSpec();
        Assert.Equal(0.62, springs.BalloonDown.DampingRatio, 6);
        Assert.Equal(644.0, springs.BalloonDown.Stiffness, 6);
        Assert.Equal(0.72, springs.PressUp.DampingRatio, 6);
        Assert.Equal(700.0, springs.PressUp.Stiffness, 6);
        Assert.Equal(1.0, springs.PullFollow.DampingRatio, 6);
        Assert.Equal(2500.0, springs.PullFollow.Stiffness, 6);
        Assert.False(springs.PullFollow.AllowOvershoot);
        Assert.Equal(0.45, springs.FreeRelease.DampingRatio, 6);
        Assert.Equal(264.0, springs.FreeRelease.Stiffness, 6);
        Assert.Equal(0.30, springs.PullReleaseDampingX, 6);
    }

    [Fact]
    public void AppleLiquidGlassSpec_SuperellipseParams_MatchContinuousCornerAndCapsuleLimits()
    {
        var rounded = AppleLiquidGlassSpec.ComputeSuperellipseParams(240, 80, 18);
        Assert.Equal(1.528 * 18.0, rounded.Extent, 4);
        Assert.Equal(3.26, rounded.Exponent, 4);

        var capsule = AppleLiquidGlassSpec.ComputeSuperellipseParams(240, 48, 24);
        Assert.Equal(24.0, capsule.Extent, 4);
        Assert.Equal(2.0, capsule.Exponent, 4);

        var oversized = AppleLiquidGlassSpec.ComputeSuperellipseParams(100, 40, 100);
        Assert.Equal(20.0, oversized.Extent, 4);
        Assert.Equal(2.0, oversized.Exponent, 4);

        var zero = AppleLiquidGlassSpec.ComputeSuperellipseParams(0, 0, 12);
        Assert.Equal(0.0, zero.Extent, 6);
        Assert.True(double.IsFinite(zero.Exponent));

        var nan = AppleLiquidGlassSpec.ComputeSuperellipseParams(double.NaN, -5, double.NaN);
        Assert.Equal(0.0, nan.Extent, 6);
        Assert.True(double.IsFinite(nan.Exponent));
    }

    [Fact]
    public void AppleLiquidGlassSpec_EvaluateSuperellipseSdf_IsSymmetricWithUnitNormals()
    {
        var center = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(0, 0, 200, 80, 18);
        Assert.True(center.Distance < -30.0);
        Assert.Equal(1.0, Math.Sqrt(center.Nx * center.Nx + center.Ny * center.Ny), 5);

        var rightEdge = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(100, 0, 200, 80, 18);
        Assert.Equal(0.0, rightEdge.Distance, 4);
        Assert.Equal(1.0, rightEdge.Nx, 4);
        Assert.Equal(0.0, rightEdge.Ny, 4);

        var topEdge = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(0, -40, 200, 80, 18);
        Assert.Equal(0.0, topEdge.Distance, 4);
        Assert.Equal(0.0, topEdge.Nx, 4);
        Assert.Equal(-1.0, topEdge.Ny, 4);

        var q1 = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(88, 30, 200, 80, 18);
        var q2 = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(-88, 30, 200, 80, 18);
        var q3 = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(-88, -30, 200, 80, 18);
        var q4 = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(88, -30, 200, 80, 18);
        Assert.Equal(q1.Distance, q2.Distance, 6);
        Assert.Equal(q1.Distance, q3.Distance, 6);
        Assert.Equal(q1.Distance, q4.Distance, 6);
        Assert.Equal(1.0, Math.Sqrt(q1.Nx * q1.Nx + q1.Ny * q1.Ny), 5);
        Assert.Equal(q1.Nx, -q2.Nx, 5);
        Assert.Equal(q1.Ny, -q4.Ny, 5);

        var outside = AppleLiquidGlassSpec.EvaluateSuperellipseSdf(120, 60, 200, 80, 18);
        Assert.True(outside.Distance > 0.0);
        Assert.Equal(1.0, Math.Sqrt(outside.Nx * outside.Nx + outside.Ny * outside.Ny), 5);
    }

    [Fact]
    public void AppleLiquidGlassSpec_ShouldEnableStageGlass_CoversAllThreeViewsAndSafetyGates()
    {
        Assert.Equal(0u, (uint)StageGlassMaterial.Clear);
        Assert.Equal(1u, (uint)StageGlassMaterial.Regular);
        Assert.Equal(2u, (uint)StageGlassMaterial.FrostedSheet);
        Assert.Equal(3u, (uint)StageGlassMaterial.Accent);

        // Enabled on Home, Library, and Settings when AppleLiquidGlass is active and idle.
        Assert.True(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, false, false, true, false, false));
        Assert.True(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, false, false, false, true, false));
        Assert.True(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, false, false, false, false, true));

        // Disabled when no primary panel is visible.
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, false, false, false, false, false));

        // Disabled for non-Apple style, reduce transparency, high contrast, minimized, hidden, or inactive.
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.Default, false, false, true, true, true, false, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, true, false, true, true, true, false, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, true, true, true, true, false, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, false, true, true, false, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, false, true, false, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, false, false, false, false, false, false, true, false, false));

        // Disabled during armed, session recording, capture busy, capture active, or cleanup.
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, true, false, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, true, false, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, true, false, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, true, false, true, false, false));
        Assert.False(AppleLiquidGlassSpec.ShouldEnableStageGlass(
            GlassStyleProfile.AppleLiquidGlass, false, false, true, true, true, false, false, false, false, true, true, false, false));
    }
}
