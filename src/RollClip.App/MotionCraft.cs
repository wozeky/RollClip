using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using RollClip.Core;

namespace RollClip.App;

/// <summary>
/// Frame-synced, velocity-preserving damped harmonic spring solver driven by
/// <see cref="CompositionTarget.Rendering"/>. Automatically unsubscribes when all springs settle.
/// </summary>
public sealed class SpringSolver
{
    private readonly record struct SpringKey(object Owner, string Key);

    private sealed class SpringKeyComparer : IEqualityComparer<SpringKey>
    {
        public static readonly SpringKeyComparer Instance = new();

        public bool Equals(SpringKey x, SpringKey y)
            => ReferenceEquals(x.Owner, y.Owner) && string.Equals(x.Key, y.Key, StringComparison.Ordinal);

        public int GetHashCode(SpringKey obj)
            => HashCode.Combine(
                System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj.Owner),
                StringComparer.Ordinal.GetHashCode(obj.Key));
    }

    private sealed class Channel
    {
        public required SpringKey Id { get; init; }
        public double Value;
        public double Velocity;
        public double Target;
        public SpringSpec Spec;
        public bool IsOpacity;
        public double MinClamp;
        public double MaxClamp;
        public required Action<double> OnUpdate;
        public Action? OnSettled;
    }

    public static SpringSolver Shared { get; } = new();

    private readonly Dictionary<SpringKey, Channel> _channels = new(SpringKeyComparer.Instance);
    private readonly List<Channel> _frameBuffer = [];
    private bool _subscribed;
    private long _lastFrameTimestamp;
    private TimeSpan _lastRenderingTime = TimeSpan.MinValue;

    public int ActiveCount => _channels.Count;
    public bool IsSubscribed => _subscribed;
    internal bool ManualClock { get; set; }

    public void Animate(
        object owner,
        string key,
        double currentValue,
        double targetValue,
        SpringSpec spec,
        Action<double> onUpdate,
        Action? onSettled = null,
        double? velocityKick = null,
        double minClamp = double.NegativeInfinity,
        double maxClamp = double.PositiveInfinity)
    {
        var clampedTarget = Math.Clamp(targetValue, minClamp, maxClamp);
        var id = new SpringKey(owner, key);

        if (!MotionCraft.CanAnimate)
        {
            Cancel(owner, key);
            onUpdate(clampedTarget);
            onSettled?.Invoke();
            return;
        }

        if (_channels.TryGetValue(id, out var existing))
        {
            // Preserve live Value and Velocity on mid-flight interruption.
            existing.Target = clampedTarget;
            existing.Spec = spec;
            existing.IsOpacity = false;
            existing.MinClamp = minClamp;
            existing.MaxClamp = maxClamp;
            existing.OnUpdate = onUpdate;
            existing.OnSettled = onSettled;
            if (velocityKick is { } kick)
                existing.Velocity += kick;
        }
        else
        {
            var clampedStart = Math.Clamp(currentValue, minClamp, maxClamp);
            var startVelocity = velocityKick ?? 0.0;
            if (Math.Abs(clampedStart - clampedTarget) <= spec.RestThreshold && Math.Abs(startVelocity) <= spec.RestThreshold)
            {
                onUpdate(clampedTarget);
                onSettled?.Invoke();
                return;
            }

            _channels[id] = new Channel
            {
                Id = id,
                Value = clampedStart,
                Velocity = startVelocity,
                Target = clampedTarget,
                Spec = spec,
                IsOpacity = false,
                MinClamp = minClamp,
                MaxClamp = maxClamp,
                OnUpdate = onUpdate,
                OnSettled = onSettled
            };
        }

        EnsureSubscribed();
    }

    /// <summary>
    /// Animates an opacity channel using a critically damped spring that never overshoots [0, 1].
    /// </summary>
    public void AnimateOpacity(
        object owner,
        string key,
        double currentOpacity,
        double targetOpacity,
        SpringSpec spec,
        Action<double> onUpdate,
        Action? onSettled = null)
    {
        var clampedTarget = Math.Clamp(targetOpacity, 0.0, 1.0);
        var clampedStart = Math.Clamp(currentOpacity, 0.0, 1.0);
        var safeSpec = spec.CriticallyDamped();
        var id = new SpringKey(owner, key);

        if (!MotionCraft.CanAnimate)
        {
            Cancel(owner, key);
            onUpdate(clampedTarget);
            onSettled?.Invoke();
            return;
        }

        if (_channels.TryGetValue(id, out var existing))
        {
            existing.Target = clampedTarget;
            existing.Spec = safeSpec;
            existing.IsOpacity = true;
            existing.MinClamp = 0.0;
            existing.MaxClamp = 1.0;
            existing.OnUpdate = onUpdate;
            existing.OnSettled = onSettled;
        }
        else
        {
            if (Math.Abs(clampedStart - clampedTarget) <= safeSpec.RestThreshold)
            {
                onUpdate(clampedTarget);
                onSettled?.Invoke();
                return;
            }

            _channels[id] = new Channel
            {
                Id = id,
                Value = clampedStart,
                Velocity = 0.0,
                Target = clampedTarget,
                Spec = safeSpec,
                IsOpacity = true,
                MinClamp = 0.0,
                MaxClamp = 1.0,
                OnUpdate = onUpdate,
                OnSettled = onSettled
            };
        }

        EnsureSubscribed();
    }

    public bool TryGetVelocity(object owner, string key, out double velocity)
    {
        if (_channels.TryGetValue(new SpringKey(owner, key), out var channel))
        {
            velocity = channel.Velocity;
            return true;
        }

        velocity = 0.0;
        return false;
    }

    public void Cancel(object owner, string key)
    {
        if (_channels.Remove(new SpringKey(owner, key)))
            UnsubscribeIfIdle();
    }

    public void CancelOwner(object owner)
    {
        if (_channels.Count == 0)
            return;

        List<SpringKey>? toRemove = null;
        foreach (var id in _channels.Keys)
        {
            if (!ReferenceEquals(id.Owner, owner))
                continue;
            toRemove ??= [];
            toRemove.Add(id);
        }

        if (toRemove is null)
            return;

        foreach (var id in toRemove)
            _channels.Remove(id);
        UnsubscribeIfIdle();
    }

    public void CancelAll(bool snapToTarget = false)
    {
        if (_channels.Count == 0)
        {
            UnsubscribeIfIdle();
            return;
        }

        var snapshot = snapToTarget ? _channels.Values.ToArray() : null;
        _channels.Clear();
        UnsubscribeIfIdle();

        if (snapshot is null)
            return;

        foreach (var channel in snapshot)
        {
            channel.OnUpdate(channel.Target);
            channel.OnSettled?.Invoke();
        }
    }

    private void EnsureSubscribed()
    {
        if (_subscribed)
            return;
        _lastFrameTimestamp = Stopwatch.GetTimestamp();
        _lastRenderingTime = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
        _subscribed = true;
    }

    private void UnsubscribeIfIdle()
    {
        if (!_subscribed || _channels.Count > 0)
            return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribed = false;
        _lastRenderingTime = TimeSpan.MinValue;
    }

    private void OnRendering(object? sender, EventArgs args)
    {
        if (ManualClock)
            return;

        if (_channels.Count == 0)
        {
            UnsubscribeIfIdle();
            return;
        }

        if (!MotionCraft.CanAnimate)
        {
            CancelAll(snapToTarget: true);
            return;
        }

        if (args is RenderingEventArgs renderingArgs)
        {
            if (renderingArgs.RenderingTime == _lastRenderingTime)
                return;
            _lastRenderingTime = renderingArgs.RenderingTime;
        }

        var now = Stopwatch.GetTimestamp();
        var dt = Math.Clamp(Stopwatch.GetElapsedTime(_lastFrameTimestamp, now).TotalSeconds, 1.0 / 240.0, SpringPhysics.MaxDeltaSeconds);
        _lastFrameTimestamp = now;

        StepChannels(dt);
    }

    internal void StepManual(double dtSeconds)
    {
        if (_channels.Count == 0)
        {
            UnsubscribeIfIdle();
            return;
        }

        if (!MotionCraft.CanAnimate)
        {
            CancelAll(snapToTarget: true);
            return;
        }

        var dt = Math.Clamp(dtSeconds, 1.0 / 240.0, SpringPhysics.MaxDeltaSeconds);
        StepChannels(dt);
    }

    private void StepChannels(double dt)
    {
        _frameBuffer.Clear();
        _frameBuffer.AddRange(_channels.Values);

        foreach (var channel in _frameBuffer)
        {
            if (!_channels.TryGetValue(channel.Id, out var active) || !ReferenceEquals(active, channel))
                continue;

            var step = channel.IsOpacity
                ? SpringPhysics.StepOpacity(channel.Value, channel.Velocity, channel.Target, channel.Spec, dt)
                : SpringPhysics.Step(channel.Value, channel.Velocity, channel.Target, channel.Spec, dt);

            var nextValue = Math.Clamp(step.Value, channel.MinClamp, channel.MaxClamp);
            var nextVelocity = nextValue != step.Value ? 0.0 : step.Velocity;
            channel.Value = nextValue;
            channel.Velocity = nextVelocity;

            if (step.Settled)
            {
                _channels.Remove(channel.Id);
                channel.OnUpdate(channel.Target);
                channel.OnSettled?.Invoke();
            }
            else
            {
                channel.OnUpdate(nextValue);
            }
        }

        _frameBuffer.Clear();
        UnsubscribeIfIdle();
    }
}

/// <summary>
/// Centralized, low-overhead WPF animation helpers implementing RollClip's
/// high-craft micro-interactions while respecting SmoothTransitions and OS motion settings.
/// </summary>
public static partial class MotionCraft
{
    private static readonly Color[] ConfettiPalette =
    [
        Color.FromRgb(0xFF, 0xFF, 0xFF),
        Color.FromRgb(0xB8, 0xE2, 0xFF),
        Color.FromRgb(0x7C, 0xC6, 0xFF),
        Color.FromRgb(0xF0, 0x44, 0x44),
        Color.FromRgb(0xA6, 0x9C, 0xF8),
        Color.FromRgb(0xD4, 0xD8, 0xE4)
    ];

    private static bool _smoothTransitionsEnabled = true;

    public static bool SmoothTransitionsEnabled
    {
        get => _smoothTransitionsEnabled;
        set
        {
            _smoothTransitionsEnabled = value;
            if (!value)
                Springs.CancelAll(snapToTarget: true);
        }
    }

    internal static bool Suspended { get; set; }

    // Only the isolated --motion-demo process opts into a scripted animation
    // recording on hosted Windows where client-area animations can be disabled.
    internal static bool RecordingDemo { get; set; }
    public static bool CanAnimate => !Suspended && _smoothTransitionsEnabled &&
        (RecordingDemo || SystemParameters.ClientAreaAnimation);

    public static SpringSolver Springs => SpringSolver.Shared;

    private static TransformGroup EnsureTransformGroup(UIElement element)
    {
        if (element.RenderTransform is TransformGroup existing &&
            existing.Children.Count == 4 &&
            existing.Children[0] is ScaleTransform &&
            existing.Children[1] is SkewTransform &&
            existing.Children[2] is RotateTransform &&
            existing.Children[3] is TranslateTransform)
            return existing;

        var group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new SkewTransform(0, 0));
        group.Children.Add(new RotateTransform(0));
        group.Children.Add(new TranslateTransform(0, 0));
        element.RenderTransform = group;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        return group;
    }

    // #2 Number pop-in: crisp vertical slide + spring scale pop when numeric readouts change.
    public static void AnimateNumberPop(FrameworkElement target)
    {
        if (!CanAnimate || !target.IsVisible)
            return;

        var group = EnsureTransformGroup(target);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];

        Springs.Animate(target, "NumPopY", 8.0, 0.0, GlassMotion.Pop, v => translate.Y = v);
        Springs.Animate(target, "NumPopScale", 0.88, 1.0, GlassMotion.Pop, v => scale.ScaleX = scale.ScaleY = v);
        Springs.AnimateOpacity(target, "NumPopOpacity", 0.35, 1.0, GlassMotion.SettleOpacity, v => target.Opacity = v);
    }

    // #3 Text state swaps: smooth vertical cross-swap when status or button text transitions.
    public static void SwapText(TextBlock target, string nextText)
    {
        if (string.Equals(target.Text, nextText, StringComparison.Ordinal))
            return;

        target.Text = nextText;
        if (!CanAnimate || !target.IsVisible || string.IsNullOrEmpty(nextText))
            return;

        var group = EnsureTransformGroup(target);
        var translate = (TranslateTransform)group.Children[3];
        Springs.Animate(target, "SwapY", 7.0, 0.0, GlassMotion.Unfold, v => translate.Y = v);
        Springs.AnimateOpacity(target, "SwapOpacity", 0.2, 1.0, GlassMotion.SettleOpacity, v => target.Opacity = v);
    }

    // #6 Icon swap: spring scale + subtle rotation settle when an icon changes state.
    public static void AnimateIconSwap(FrameworkElement icon)
    {
        if (!CanAnimate || !icon.IsVisible)
            return;

        var group = EnsureTransformGroup(icon);
        var scale = (ScaleTransform)group.Children[0];
        var rotate = (RotateTransform)group.Children[2];

        Springs.Animate(icon, "IconScale", 0.72, 1.0, GlassMotion.Pop, v => scale.ScaleX = scale.ScaleY = v);
        Springs.Animate(icon, "IconRotate", -14.0, 0.0, GlassMotion.Pop, v => rotate.Angle = v);
    }

    // #7 Success check: animated stroke-draw checkmark with a subtle pop.
    public static void AnimateSuccessCheck(System.Windows.Shapes.Path checkPath)
    {
        if (!CanAnimate)
        {
            checkPath.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
            checkPath.StrokeDashOffset = 0;
            return;
        }

        checkPath.StrokeDashArray = [24, 24];
        checkPath.StrokeDashOffset = 24;
        if (Springs.ManualClock)
        {
            Springs.Animate(checkPath, "CheckDraw", 24.0, 0.0, GlassMotion.Unfold, v => checkPath.StrokeDashOffset = v);
            var g = EnsureTransformGroup(checkPath);
            var sc = (ScaleTransform)g.Children[0];
            Springs.Animate(checkPath, "CheckPop", 0.75, 1.0, GlassMotion.Pop, v => sc.ScaleX = sc.ScaleY = v);
            return;
        }

        var draw = new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        checkPath.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);

        var group = EnsureTransformGroup(checkPath);
        var scale = (ScaleTransform)group.Children[0];
        Springs.Animate(checkPath, "CheckPop", 0.75, 1.0, GlassMotion.Pop, v => scale.ScaleX = scale.ScaleY = v);
    }

    // #10 Error state shake: damped horizontal spring shake on invalid input or error.
    public static void ShakeError(FrameworkElement target)
    {
        if (!CanAnimate || !target.IsVisible)
            return;

        var group = EnsureTransformGroup(target);
        var translate = (TranslateTransform)group.Children[3];
        var shake = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-8, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(55))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(7, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(115))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(3, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(240))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(-1.5, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300))));
        shake.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360))));
        translate.BeginAnimation(TranslateTransform.XProperty, shake);
    }

    // #12 Skeleton loader and reveal: cross-fades skeleton out while revealing the loaded thumbnail.
    public static void RevealLoadedImage(Image image, FrameworkElement? skeleton)
    {
        if (!CanAnimate || !image.IsVisible)
        {
            Springs.CancelOwner(image);
            image.BeginAnimation(UIElement.OpacityProperty, null);
            image.Opacity = 1;
            if (skeleton is not null)
            {
                Springs.CancelOwner(skeleton);
                skeleton.Visibility = Visibility.Collapsed;
            }
            return;
        }

        var group = EnsureTransformGroup(image);
        var scale = (ScaleTransform)group.Children[0];
        Springs.AnimateOpacity(image, "RevealOpacity", 0.0, 1.0, GlassMotion.SettleOpacity, v => image.Opacity = v);
        Springs.Animate(image, "RevealScale", 1.03, 1.0, GlassMotion.Unfold, v => scale.ScaleX = scale.ScaleY = v);

        if (skeleton is not null)
        {
            Springs.AnimateOpacity(skeleton, "SkeletonFade", skeleton.Opacity, 0.0, GlassMotion.Dismiss,
                v => skeleton.Opacity = v,
                onSettled: () => skeleton.Visibility = Visibility.Collapsed);
        }
    }

    // #13 Text reveal: smooth upward entrance for section and view headings.
    public static void AnimateTextReveal(FrameworkElement heading)
    {
        if (!CanAnimate || !heading.IsVisible)
            return;

        var group = EnsureTransformGroup(heading);
        var translate = (TranslateTransform)group.Children[3];
        Springs.Animate(heading, "RevealY", 12.0, 0.0, GlassMotion.Unfold, v => translate.Y = v);
        Springs.AnimateOpacity(heading, "RevealOpacity", 0.0, 1.0, GlassMotion.SettleOpacity, v => heading.Opacity = v);
    }

    // #17 Toast & overlay open/close: velocity-preserving GlassMotion.Morph entrance and critically damped Fold exit.
    public static void AnimateToastOpen(FrameworkElement toast)
    {
        var group = EnsureTransformGroup(toast);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];

        if (!CanAnimate)
        {
            Springs.CancelOwner(toast);
            translate.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            toast.Opacity = 1;
            return;
        }

        // Start from offset/scaled rest if not currently mid-flight; otherwise preserve velocity.
        var startY = Springs.TryGetVelocity(toast, "ToastY", out _) ? translate.Y : 16.0;
        var startScale = Springs.TryGetVelocity(toast, "ToastScale", out _) ? scale.ScaleX : 0.93;
        var startOpacity = Springs.TryGetVelocity(toast, "ToastOpacity", out _) ? toast.Opacity : 0.0;

        Springs.Animate(toast, "ToastY", startY, 0.0, GlassMotion.Morph, v => translate.Y = v);
        Springs.Animate(toast, "ToastScale", startScale, 1.0, GlassMotion.Morph,
            v => scale.ScaleX = scale.ScaleY = v, minClamp: 0.85, maxClamp: 1.06);
        Springs.AnimateOpacity(toast, "ToastOpacity", startOpacity, 1.0, GlassMotion.SettleOpacity,
            v => toast.Opacity = v);
    }

    public static void AnimateToastClose(FrameworkElement toast, Action onComplete)
    {
        var group = EnsureTransformGroup(toast);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];

        if (!CanAnimate || !toast.IsVisible)
        {
            Springs.CancelOwner(toast);
            translate.Y = 0;
            scale.ScaleX = 1;
            scale.ScaleY = 1;
            toast.Opacity = 1;
            onComplete();
            return;
        }

        Springs.Animate(toast, "ToastY", translate.Y, 10.0, GlassMotion.Fold, v => translate.Y = v);
        Springs.Animate(toast, "ToastScale", scale.ScaleX, 0.95, GlassMotion.Fold,
            v => scale.ScaleX = scale.ScaleY = v, minClamp: 0.85, maxClamp: 1.06);
        Springs.AnimateOpacity(toast, "ToastOpacity", toast.Opacity, 0.0, GlassMotion.Dismiss,
            v => toast.Opacity = v,
            onSettled: () =>
            {
                translate.Y = 0;
                scale.ScaleX = 1;
                scale.ScaleY = 1;
                toast.Opacity = 1;
                onComplete();
            });
    }

    // #18 Like button: elastic bounce + radial ring pulse + micro-sparks on favorite toggle.
    public static void PlayLikeBurst(FrameworkElement anchor, Canvas? overlay)
    {
        if (!CanAnimate || !anchor.IsVisible)
            return;

        var group = EnsureTransformGroup(anchor);
        var scale = (ScaleTransform)group.Children[0];
        Springs.Animate(anchor, "LikePop", 0.82, 1.0, GlassMotion.Pop,
            v => scale.ScaleX = scale.ScaleY = v, velocityKick: 3.4, minClamp: 0.72, maxClamp: 1.26);

        if (overlay is null || !overlay.IsLoaded)
            return;

        Point origin;
        try
        {
            origin = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2), overlay);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        var ring = new Ellipse
        {
            Width = 22,
            Height = 22,
            Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
            StrokeThickness = 1.6,
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(0.5, 0.5)
        };
        Canvas.SetLeft(ring, origin.X - 11);
        Canvas.SetTop(ring, origin.Y - 11);
        overlay.Children.Add(ring);

        var ringDuration = TimeSpan.FromMilliseconds(380);
        var ringEase = new CubicEase { EasingMode = EasingMode.EaseOut };
        var ringScale = (ScaleTransform)ring.RenderTransform;
        ringScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.5, 2.3, ringDuration) { EasingFunction = ringEase });
        ringScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.5, 2.3, ringDuration) { EasingFunction = ringEase });
        var ringFade = new DoubleAnimation(0.95, 0, ringDuration) { EasingFunction = ringEase };
        ringFade.Completed += (_, _) => overlay.Children.Remove(ring);
        ring.BeginAnimation(UIElement.OpacityProperty, ringFade);

        for (var i = 0; i < 6; i++)
        {
            var angle = i * (Math.PI * 2.0 / 6.0) - Math.PI / 2.0;
            SpawnParticle(overlay, origin, Math.Cos(angle) * 26, Math.Sin(angle) * 26,
                Color.FromRgb(0xFF, 0xFF, 0xFF), 3.5, 3.5, 340, 0);
        }
    }

    // #4 Confetti burst: restrained obsidian/ice/crimson celebratory particle burst.
    public static void LaunchConfetti(FrameworkElement anchor, Canvas? overlay)
    {
        if (!CanAnimate || overlay is null || !anchor.IsVisible || !overlay.IsLoaded)
            return;

        Point origin;
        try
        {
            origin = anchor.TranslatePoint(new Point(anchor.ActualWidth / 2, anchor.ActualHeight / 2), overlay);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        const int count = 20;
        for (var i = 0; i < count; i++)
        {
            var angle = (-Math.PI * 0.88) + (Math.PI * 0.76) * (i / (double)(count - 1))
                        + ((i % 3) - 1) * 0.08;
            var speed = 58 + (i % 5) * 19;
            var dx = Math.Cos(angle) * speed;
            var dy = Math.Sin(angle) * speed - 18;
            var color = ConfettiPalette[i % ConfettiPalette.Length];
            var width = i % 2 == 0 ? 5.5 : 4.0;
            var height = i % 3 == 0 ? 3.2 : 5.5;
            SpawnParticle(overlay, origin, dx, dy, color, width, height, 620 + (i % 4) * 75, 42);
        }
    }

    private static void SpawnParticle(Canvas overlay, Point origin, double dx, double dy, Color color,
        double width, double height, int durationMs, double gravityY)
    {
        var shard = new Rectangle
        {
            Width = width,
            Height = height,
            RadiusX = 1.5,
            RadiusY = 1.5,
            Fill = new SolidColorBrush(color),
            IsHitTestVisible = false,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new TransformGroup
            {
                Children = { new RotateTransform(0), new TranslateTransform(0, 0) }
            }
        };
        Canvas.SetLeft(shard, origin.X - width / 2);
        Canvas.SetTop(shard, origin.Y - height / 2);
        overlay.Children.Add(shard);

        var group = (TransformGroup)shard.RenderTransform;
        var rotate = (RotateTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[1];
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        translate.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, dx, duration) { EasingFunction = ease });

        var yAnim = new DoubleAnimationUsingKeyFrames();
        yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(dy, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.48)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(dy + gravityY, KeyTime.FromTimeSpan(duration),
            new QuadraticEase { EasingMode = EasingMode.EaseIn }));
        translate.BeginAnimation(TranslateTransform.YProperty, yAnim);

        rotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(0, dx >= 0 ? 220 : -220, duration));

        var fade = new DoubleAnimationUsingKeyFrames();
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.95, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(durationMs * 0.55))));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(duration)));
        fade.Completed += (_, _) => overlay.Children.Remove(shard);
        shard.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
