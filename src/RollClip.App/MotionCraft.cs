using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace RollClip.App;

/// <summary>
/// Centralized, low-overhead WPF animation helpers implementing RollClip's
/// 20 high-craft micro-interactions while respecting SmoothTransitions and OS motion settings.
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

    public static bool SmoothTransitionsEnabled { get; set; } = true;

    public static bool CanAnimate => SmoothTransitionsEnabled && SystemParameters.ClientAreaAnimation;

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

    // #2 Number pop-in: crisp vertical slide + scale pop when numeric readouts change.
    public static void AnimateNumberPop(FrameworkElement target)
    {
        if (!CanAnimate || !target.IsVisible)
            return;

        var group = EnsureTransformGroup(target);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];
        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 };

        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(8, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.86, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.86, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        target.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.35, 1.0, TimeSpan.FromMilliseconds(170)) { FillBehavior = FillBehavior.Stop });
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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(200);

        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(7, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        target.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.2, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    // #6 Icon swap: spring scale + subtle rotation settle when an icon changes state.
    public static void AnimateIconSwap(FrameworkElement icon)
    {
        if (!CanAnimate || !icon.IsVisible)
            return;

        var group = EnsureTransformGroup(icon);
        var scale = (ScaleTransform)group.Children[0];
        var rotate = (RotateTransform)group.Children[2];
        var duration = TimeSpan.FromMilliseconds(230);
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.68, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.68, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        rotate.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(-14, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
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
        var draw = new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        checkPath.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);

        var group = EnsureTransformGroup(checkPath);
        var scale = (ScaleTransform)group.Children[0];
        var pop = new DoubleAnimation(0.75, 1.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 },
            FillBehavior = FillBehavior.Stop
        };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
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
            image.BeginAnimation(UIElement.OpacityProperty, null);
            image.Opacity = 1;
            if (skeleton is not null)
                skeleton.Visibility = Visibility.Collapsed;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(260);
        image.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = ease, FillBehavior = FillBehavior.HoldEnd });

        var group = EnsureTransformGroup(image);
        var scale = (ScaleTransform)group.Children[0];
        var settle = new DoubleAnimation(1.03, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);

        if (skeleton is not null)
        {
            var fadeOut = new DoubleAnimation(skeleton.Opacity, 0, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = ease,
                FillBehavior = FillBehavior.Stop
            };
            fadeOut.Completed += (_, _) => skeleton.Visibility = Visibility.Collapsed;
            skeleton.BeginAnimation(UIElement.OpacityProperty, fadeOut);
        }
    }

    // #13 Text reveal: smooth upward entrance for section and view headings.
    public static void AnimateTextReveal(FrameworkElement heading)
    {
        if (!CanAnimate || !heading.IsVisible)
            return;

        var group = EnsureTransformGroup(heading);
        var translate = (TranslateTransform)group.Children[3];
        var duration = TimeSpan.FromMilliseconds(280);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        heading.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.0, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    // #17 Toast open/close: spring entrance and smooth collapse for the floating status toast.
    public static void AnimateToastOpen(FrameworkElement toast)
    {
        if (!CanAnimate)
            return;

        var group = EnsureTransformGroup(toast);
        var scale = (ScaleTransform)group.Children[0];
        var translate = (TranslateTransform)group.Children[3];
        var duration = TimeSpan.FromMilliseconds(240);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        translate.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(16, 0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0.94, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty,
            new DoubleAnimation(0.94, 1.0, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
        toast.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
    }

    // #18 Like button: elastic bounce + radial ring pulse + micro-sparks on favorite toggle.
    public static void PlayLikeBurst(FrameworkElement anchor, Canvas? overlay)
    {
        if (!CanAnimate || !anchor.IsVisible)
            return;

        var group = EnsureTransformGroup(anchor);
        var scale = (ScaleTransform)group.Children[0];
        var bounce = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(0.80, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(65))));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1.22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(175)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        bounce.KeyFrames.Add(new EasingDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(310)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, bounce);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, bounce);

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
