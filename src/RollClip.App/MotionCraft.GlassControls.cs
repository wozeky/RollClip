using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using RollClip.Core;

namespace RollClip.App;

public static partial class MotionCraft
{
    // Keep direct button feedback (especially F8), skip continuous pointer effects during capture.
    internal static bool CaptureActive { get; set; }

    private static void ClearGlint(FrameworkElement element)
    {
        if (element is Button button && button.Template?.FindName("PointerGlint", button) is Border border)
            border.Background = null;
    }

    private static void MoveGlint(Button button, Point pointer)
    {
        if (button.Template?.FindName("PointerGlint", button) is not Border border)
            return;

        if (ChromeGlass.ReduceTransparency || ChromeGlass.ActiveStyleProfile == GlassStyleProfile.Lite)
        {
            border.Background = null;
            return;
        }
        if (border.Background is not RadialGradientBrush light)
        {
            light = new RadialGradientBrush(Color.FromArgb(72, 255, 255, 255), Colors.Transparent)
            {
                MappingMode = BrushMappingMode.Absolute,
                RadiusX = Math.Clamp(button.ActualWidth * 0.48, 48, 195),
                RadiusY = Math.Clamp(button.ActualHeight * 0.44, 34, 132)
            };
            border.Background = light;
        }
        light.Center = light.GradientOrigin = pointer;
    }

    internal static void PulseAction(Button button)
    {
        if (!CanAnimate || !ChromeGlass.ActiveMetrics.EnableOpticalPipeline ||
            button.Template?.FindName("PressWave", button) is not FrameworkElement wave)
            return;

        if (Window.GetWindow(button) is MainWindow window) window.PushDock(button);
        var scale = (ScaleTransform)EnsureTransformGroup(wave).Children[0];
        Springs.Cancel(wave, "Ripple");
        Springs.Animate(wave, "Ripple", 0, 1, GlassMotion.GlowOut, progress =>
        {
            scale.ScaleX = scale.ScaleY = 0.25 + progress * 0.74;
            wave.Opacity = 4 * progress * (1 - progress);
        }, minClamp: 0, maxClamp: 1);
    }

    public static readonly DependencyProperty RecordingLightProperty =
        DependencyProperty.RegisterAttached("RecordingLight", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, RecordingLightChanged));

    public static bool GetRecordingLight(DependencyObject element) => (bool)element.GetValue(RecordingLightProperty);
    public static void SetRecordingLight(DependencyObject element, bool value) => element.SetValue(RecordingLightProperty, value);

    private static void RecordingLightChanged(DependencyObject d, DependencyPropertyChangedEventArgs args)
    {
        var light = (FrameworkElement)d;
        var target = (bool)args.NewValue ? 1d : 0d;
        var scale = (ScaleTransform)EnsureTransformGroup(light).Children[0];
        light.RenderTransformOrigin = new Point(0.5, 0.39);
        void Spread(double value)
        {
            light.Opacity = value;
            scale.ScaleX = scale.ScaleY = 0.18 + 0.82 * value;
        }

        if (!light.IsVisible || !ChromeGlass.ActiveMetrics.EnableOpticalPipeline)
        {
            Springs.Cancel(light, "Bloom");
            Spread(target);
            return;
        }
        Springs.AnimateOpacity(light, "Bloom", light.Opacity, target, GlassMotion.GlowOut, Spread);
    }

    internal static async Task DemoCardTiltAsync(ListBox library)
    {
        static Button? FindCard(DependencyObject root)
        {
            if (root is Button { IsVisible: true } b && GetEnableTilt(b) &&
                b.Template?.FindName("CardRoot", b) is Grid)
                return b;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindCard(VisualTreeHelper.GetChild(root, i)) is { } card)
                    return card;
            return null;
        }

        if (!CanAnimate || CaptureActive || FindCard(library) is not { } card)
            return;
        for (int i = 0; i <= 16; i++)
        {
            double t = i / 16d;
            FollowPointer(card, new Point(card.ActualWidth * (0.12 + 0.76 * t), card.ActualHeight * (0.3 + 0.24 * t)));
            await Task.Delay(34);
        }
        SettleTilt(card);
        await Task.Delay(220);
    }

    // Exercise the visual gesture without invoking the button's capture or sharing command.
    internal static async Task DemoPressAsync(Button button)
    {
        var center = new Point(button.ActualWidth / 2, button.ActualHeight / 2);
        BeginLiquidPress(button, center);
        await Task.Delay(180);
        ScheduleLiquidRelease(button, GetOrCreateState(button));
        await Task.Delay(210);
    }

    public static readonly DependencyProperty DropletScaleProperty =
        DependencyProperty.RegisterAttached("DropletScale", typeof(double), typeof(MotionCraft),
            new PropertyMetadata(1d, (d, e) => ScaleDroplet((FrameworkElement)d, (double)e.NewValue)));

    public static double GetDropletScale(DependencyObject element) => (double)element.GetValue(DropletScaleProperty);
    public static void SetDropletScale(DependencyObject element, double value) => element.SetValue(DropletScaleProperty, value);

    private static void ScaleDroplet(FrameworkElement body, double target)
    {
        var scale = (ScaleTransform)EnsureTransformGroup(body).Children[0];
        Springs.Animate(body, "Droplet", scale.ScaleX, target,
            target > 1 ? GlassMotion.PressIn : GlassMotion.PressOut, value =>
            {
                scale.ScaleX = value;
                scale.ScaleY = 1 + (value - 1) * 0.72;
            }, minClamp: 0.95, maxClamp: 1.30);
    }

    internal static FrameworkElement SetDemoSliderDrag(Slider slider, bool dragging)
    {
        slider.ApplyTemplate();
        if (slider.Template.FindName("SliderThumb", slider) is not Thumb thumb)
            throw new InvalidOperationException("Missing demo slider thumb.");
        thumb.ApplyTemplate();
        if (thumb.Template.FindName("Droplet", thumb) is not FrameworkElement body)
            throw new InvalidOperationException("Missing demo droplet.");
        if (thumb.Template.FindName("RailLens", thumb) is not ChromeGlass lens)
            throw new InvalidOperationException("Missing slider rail lens.");
        lens.ApplyTemplate();
        if (lens.BackdropTarget is null || !ReferenceEquals(lens.BackdropTarget, slider.Template.FindName("SliderRail", slider)))
            throw new InvalidOperationException($"Wrong slider rail. Parent={lens.TemplatedParent}, owner={thumb.TemplatedParent}, source={lens.BackdropTarget}.");
        ScaleDroplet(body, dragging ? 1.24 : GetDropletScale(body));
        return body;
    }

    public static readonly DependencyProperty SwitchOnProperty =
        DependencyProperty.RegisterAttached("SwitchOn", typeof(bool), typeof(MotionCraft),
            new PropertyMetadata(false, SwitchChanged));

    public static bool GetSwitchOn(DependencyObject element) => (bool)element.GetValue(SwitchOnProperty);
    public static void SetSwitchOn(DependencyObject element, bool value) => element.SetValue(SwitchOnProperty, value);

    private static void SwitchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var knob = (FrameworkElement)d;
        if (!knob.IsVisible || !CanAnimate || VisualTreeHelper.GetParent(knob) is not Border track)
        {
            Springs.CancelOwner(knob);
            knob.RenderTransform = Transform.Identity;
            return;
        }

        // Layout snaps to the new side. Offset it until the spring reaches that side.
        var travel = track.ActualWidth - track.BorderThickness.Left - track.BorderThickness.Right
            - knob.Margin.Left - knob.Margin.Right - knob.ActualWidth;
        if (travel <= 0)
            return;
        var group = EnsureTransformGroup(knob);
        var scale = (ScaleTransform)group.Children[0];
        var offset = (TranslateTransform)group.Children[3];
        var target = (bool)e.NewValue ? 1d : 0d;
        void Draw(double progress)
        {
            var pose = TactileMotion.SwitchPose(progress, target == 1, travel);
            offset.X = pose.Offset;
            scale.ScaleX = pose.ScaleX;
            scale.ScaleY = pose.ScaleY;
        }

        var current = (1 - target) + offset.X / travel;
        Draw(current);
        Springs.Animate(knob, "Switch", current, target, GlassMotion.ThumbSlide, Draw);
    }
}
