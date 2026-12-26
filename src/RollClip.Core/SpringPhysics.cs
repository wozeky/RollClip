namespace RollClip.Core;

/// <summary>Parameters for a damped harmonic spring oscillator.</summary>
public readonly record struct SpringSpec(
    double DampingRatio,
    double Stiffness,
    double RestThreshold = GlassMotion.RestThreshold,
    bool AllowOvershoot = true)
{
    /// <summary>Returns a critically damped (zero-overshoot) variant safe for opacity channels.</summary>
    public SpringSpec CriticallyDamped()
        => new(Math.Max(DampingRatio, 1.0), Stiffness, RestThreshold, AllowOvershoot: false);
}

/// <summary>Named spring presets aligned with Artefact's tactile liquid-glass motion language.</summary>
public static class GlassMotion
{
    public const double RestThreshold = 0.0005;
    public const int MinPressMillis = 90;

    // Bouncy, organic entrances
    public static SpringSpec Unfold { get; } = new(0.68, 420.0, RestThreshold);
    public static SpringSpec Morph { get; } = new(0.58, 420.0, RestThreshold);
    public static SpringSpec Pop { get; } = new(0.45, 500.0, RestThreshold);

    // Faster, critically damped (damping = 1.0) zero-bounce exits
    public static SpringSpec Fold { get; } = new(1.0, 900.0, RestThreshold, AllowOvershoot: false);
    public static SpringSpec Dismiss { get; } = new(1.0, 780.0, RestThreshold, AllowOvershoot: false);

    // Tactile press & release jelly physics
    public static SpringSpec PressIn { get; } = new(0.66, 620.0, RestThreshold);
    public static SpringSpec PressOut { get; } = new(0.50, 380.0, RestThreshold);
    public static SpringSpec Wobble { get; } = new(0.42, 420.0, RestThreshold);

    // Non-overshooting opacity & glow springs
    public static SpringSpec SettleOpacity { get; } = new(1.0, 560.0, RestThreshold, AllowOvershoot: false);
    public static SpringSpec GlowIn { get; } = new(1.0, 900.0, RestThreshold, AllowOvershoot: false);
    public static SpringSpec GlowOut { get; } = new(1.0, 380.0, RestThreshold, AllowOvershoot: false);

    // Pointer tilt & sliding capsule thumb
    public static SpringSpec TiltFollow { get; } = new(0.85, 320.0, RestThreshold);
    public static SpringSpec TiltReturn { get; } = new(0.62, 340.0, RestThreshold);
    public static SpringSpec ThumbSlide { get; } = new(0.52, 360.0, RestThreshold);
}

public readonly record struct SpringStepResult(double Value, double Velocity, bool Settled);

public readonly record struct LiquidPressTransformResult(
    double ScaleX,
    double ScaleY,
    double SkewX,
    double SkewY,
    double TranslateX,
    double TranslateY);

/// <summary>
/// Unconditionally stable analytical damped harmonic oscillator solver and tactile press/wobble math.
/// </summary>
public static class SpringPhysics
{
    public const double MaxDeltaSeconds = 0.05;

    public static SpringStepResult Step(
        double value,
        double velocity,
        double target,
        SpringSpec spec,
        double dtSeconds)
    {
        if (!double.IsFinite(value) || !double.IsFinite(velocity) || !double.IsFinite(target))
            return new SpringStepResult(double.IsFinite(target) ? target : 0.0, 0.0, Settled: true);

        var dt = Math.Clamp(dtSeconds, 0.0, MaxDeltaSeconds);
        var stiffness = Math.Max(spec.Stiffness, 1.0);
        var zeta = Math.Max(spec.DampingRatio, 0.05);
        var threshold = Math.Max(spec.RestThreshold, 1e-6);
        var omega = Math.Sqrt(stiffness);

        var x0 = value - target;
        var v0 = velocity;

        if (IsAtRest(x0, v0, threshold, omega))
            return new SpringStepResult(target, 0.0, Settled: true);

        if (dt <= 0.0)
            return new SpringStepResult(value, velocity, Settled: false);

        double x;
        double v;
        if (zeta < 1.0 - 1e-6)
        {
            var wd = omega * Math.Sqrt(1.0 - zeta * zeta);
            var decay = Math.Exp(-zeta * omega * dt);
            var cos = Math.Cos(wd * dt);
            var sin = Math.Sin(wd * dt);
            var c1 = x0;
            var c2 = (v0 + zeta * omega * x0) / wd;
            x = decay * (c1 * cos + c2 * sin);
            v = decay * ((c2 * wd - c1 * zeta * omega) * cos - (c1 * wd + c2 * zeta * omega) * sin);
        }
        else if (Math.Abs(zeta - 1.0) <= 1e-6)
        {
            var decay = Math.Exp(-omega * dt);
            var c1 = x0;
            var c2 = v0 + omega * x0;
            var next = c1 + c2 * dt;
            x = decay * next;
            v = decay * (c2 - omega * next);
        }
        else
        {
            var s = omega * Math.Sqrt(zeta * zeta - 1.0);
            var r1 = -zeta * omega + s;
            var r2 = -zeta * omega - s;
            var c1 = (v0 - r2 * x0) / (r1 - r2);
            var c2 = x0 - c1;
            var e1 = Math.Exp(r1 * dt);
            var e2 = Math.Exp(r2 * dt);
            x = c1 * e1 + c2 * e2;
            v = c1 * r1 * e1 + c2 * r2 * e2;
        }

        if (!spec.AllowOvershoot && x0 != 0.0 && Math.Sign(x) != Math.Sign(x0))
            return new SpringStepResult(target, 0.0, Settled: true);

        if (IsAtRest(x, v, threshold, omega))
            return new SpringStepResult(target, 0.0, Settled: true);

        return new SpringStepResult(target + x, v, Settled: false);
    }

    /// <summary>
    /// Steps an opacity spring while guaranteeing critical damping (no bounce) and strict [0, 1] bounds.
    /// </summary>
    public static SpringStepResult StepOpacity(
        double value,
        double velocity,
        double target,
        SpringSpec spec,
        double dtSeconds)
    {
        var clampedTarget = Math.Clamp(target, 0.0, 1.0);
        var clampedValue = Math.Clamp(value, 0.0, 1.0);
        var safeSpec = spec.CriticallyDamped();
        // Prevent residual velocity from pushing opacity past the target on mid-flight reversal.
        var initialDisplacement = clampedValue - clampedTarget;
        var safeVelocity = velocity;
        if (initialDisplacement != 0.0 && Math.Sign(safeVelocity) == Math.Sign(initialDisplacement))
            safeVelocity = 0.0;

        var step = Step(clampedValue, safeVelocity, clampedTarget, safeSpec, dtSeconds);
        var nextValue = Math.Clamp(step.Value, 0.0, 1.0);
        var minBound = Math.Min(clampedValue, clampedTarget);
        var maxBound = Math.Max(clampedValue, clampedTarget);
        if (nextValue < minBound || nextValue > maxBound)
            return new SpringStepResult(clampedTarget, 0.0, Settled: true);

        return new SpringStepResult(nextValue, step.Velocity, step.Settled);
    }

    /// <summary>
    /// Composes pointer tilt, press swell, tanh-damped drag lean/stretch, and opposite-phase
    /// release jelly wobble (+scaleX / -scaleY) into a single coherent transform.
    /// </summary>
    public static LiquidPressTransformResult ComputeLiquidTransform(
        double width,
        double height,
        double pressProgress,
        double dragOffsetX,
        double dragOffsetY,
        double wobble,
        double tiltSkewX = 0.0,
        double tiltSkewY = 0.0,
        double tiltOffsetX = 0.0,
        double tiltOffsetY = 0.0,
        double tiltScale = 0.0)
    {
        var w = Math.Max(width, 24.0);
        var h = Math.Max(height, 24.0);
        var minDim = Math.Min(w, h);
        var maxDim = Math.Max(w, h);

        // Press replaces hover rather than adding a second scale to it.
        var pressSwell = pressProgress * (Math.Min(6.0 / h, 0.07) - tiltScale);

        // tanh-damped drag translation and skew leaning toward the dragging pointer.
        var dragTx = minDim * 0.20 * Math.Tanh(0.28 * dragOffsetX / minDim);
        var dragTy = minDim * 0.20 * Math.Tanh(0.28 * dragOffsetY / minDim);
        var dragSkewX = -1.6 * Math.Tanh(dragOffsetY / 48.0);
        var dragSkewY = 1.6 * Math.Tanh(dragOffsetX / 48.0);

        // Directional stretch along the drag vector, damped by tanh.
        var dragLen = double.Hypot(dragOffsetX, dragOffsetY);
        var dragScaleX = 0.0;
        var dragScaleY = 0.0;
        if (dragLen > 0.25)
        {
            var angle = Math.Atan2(dragOffsetY, dragOffsetX);
            var stretchMag = Math.Min(4.0 / h, 0.045) * Math.Tanh((dragLen / maxDim) * 1.4);
            dragScaleX = stretchMag * Math.Abs(Math.Cos(angle)) * Math.Min(w / h, 1.0);
            dragScaleY = stretchMag * Math.Abs(Math.Sin(angle)) * Math.Min(h / w, 1.0);
        }

        // Single-oscillation release jelly wobble: X and Y move in opposite phase (+scaleX / -scaleY).
        var wobbleX = wobble * Math.Min(2.5 / w, 0.04);
        var wobbleY = wobble * Math.Min(2.5 / h, 0.04);

        var scaleX = Math.Clamp(1.0 + tiltScale + pressSwell + dragScaleX + wobbleX, 0.85, 1.15);
        var scaleY = Math.Clamp(1.0 + tiltScale + pressSwell + dragScaleY - wobbleY, 0.85, 1.15);

        return new LiquidPressTransformResult(
            ScaleX: scaleX,
            ScaleY: scaleY,
            SkewX: tiltSkewX + dragSkewX,
            SkewY: tiltSkewY + dragSkewY,
            TranslateX: tiltOffsetX + dragTx,
            TranslateY: tiltOffsetY + dragTy);
    }

    private static bool IsAtRest(double displacement, double velocity, double threshold, double omega)
        => Math.Abs(displacement) <= threshold && Math.Abs(velocity) <= threshold * Math.Max(omega * 0.5, 2.0);
}
